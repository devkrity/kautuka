using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Channels;
using Kautuka.Gateway.Domain.Sessions;
using Kautuka.Gateway.Domain.Stores;

using Microsoft.AspNetCore.Mvc;

namespace Kautuka.Gateway.Endpoints.Runtime;

internal static class NaradSessionMappings
{
    internal const string DefaultAgentAlias = "default";
    internal const string DefaultOrganizationId = "kautuka-default";

    internal static GatewayAgent? ResolveAgent(
        IGatewayCatalogStore catalog,
        GatewayUser user,
        string? requestedAgent)
    {
        IReadOnlyList<GatewayAgent> visibleAgents = [.. catalog.ListAgents()
            .Where(agent => agent.Enabled && GatewayOwnershipAccess.CanAccessAgent(user, agent))
            .OrderBy(agent => agent.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(agent => agent.Id, StringComparer.Ordinal)];

        if (!string.IsNullOrWhiteSpace(requestedAgent))
        {
            if (string.Equals(requestedAgent, DefaultAgentAlias, StringComparison.OrdinalIgnoreCase))
            {
                return visibleAgents.Count > 0 ? visibleAgents[0] : null;
            }

            GatewayAgent? matchedById = visibleAgents.FirstOrDefault(agent =>
                string.Equals(agent.Id, requestedAgent, StringComparison.Ordinal));
            if (matchedById is not null)
            {
                return matchedById;
            }

            return visibleAgents.FirstOrDefault(agent =>
                string.Equals(agent.Name, requestedAgent, StringComparison.OrdinalIgnoreCase));
        }

        return visibleAgents.Count > 0 ? visibleAgents[0] : null;
    }

    internal static JsonObject ToSessionRecord(GatewaySession session)
        => ToSessionRecord(SessionDirectoryEntry.FromSession(session));

    private static JsonObject ToSessionRecord(SessionDirectoryEntry session)
    {
        return new JsonObject
        {
            ["id"] = session.Id,
            ["agentId"] = session.TargetId,
            ["name"] = string.IsNullOrWhiteSpace(session.Title) ? null : session.Title,
            ["archived"] = !string.IsNullOrWhiteSpace(session.ArchivedAt),
            ["createdAt"] = session.CreatedAt,
            ["updatedAt"] = session.UpdatedAt,
            ["organizationId"] = DefaultOrganizationId,
            ["createdById"] = session.OwnerUserId,
            ["lastRunAt"] = session.LastRunAt,
            ["messageCount"] = session.MessageCount,
        };
    }

    internal static void MapDirectory(WebApplication app)
    {
        app.MapGet("/api/narad/v1/sessions", ListDirectory);
        app.MapGet("/api/narad/v1/sessions/{sessionId}", GetMetadata);
        app.MapPost("/api/narad/v1/sessions", CreateAsync);
    }

    private static IResult ListDirectory(
        string? agentId, int? limit, string? cursor, bool? includeArchived,
        IGatewayAuthGuard auth, HttpContext context, IGatewayCatalogStore catalog,
        IGatewaySessionStore sessions, IAgentDefinitionStore definitions)
    {
        if (!auth.TryAuthorize(context, out GatewayUser? user) || user is null) return Results.Unauthorized();
        bool hasCursor = TryParseCursor(cursor is { Length: <= 2048 } ? cursor : null, out string beforeUpdatedAt, out string beforeId);
        if (limit is < 1 or > 200 || (cursor is not null && !hasCursor))
            return NaradIntentResponses.Rejected("Invalid page size or session cursor.");

        GatewayAgent[] visible = [.. catalog.ListAgents().Where(agent =>
            (agentId is null || agent.Id == agentId) && GatewayOwnershipAccess.CanAccessAgent(user, agent))];
        if (agentId is not null && visible.Length == 0) return Results.StatusCode(StatusCodes.Status403Forbidden);

        var enabled = visible.Where(agent => agent.Enabled).Select(agent => agent.Id).ToHashSet(StringComparer.Ordinal);
        int boundedLimit = limit ?? 50;
        List<SessionDirectoryEntry> pageSessions = visible.SelectMany(agent =>
            sessions.ListSessionDirectory(agent.Id, user.Id, includeArchived ?? false,
                hasCursor ? beforeUpdatedAt : null, hasCursor ? beforeId : null, boundedLimit + 1))
            .OrderByDescending(session => session.UpdatedAt, StringComparer.Ordinal)
            .ThenByDescending(session => session.Id, StringComparer.Ordinal)
            .Take(boundedLimit + 1).ToList();
        bool hasMore = pageSessions.Count > boundedLimit;
        if (hasMore)
        {
            pageSessions.RemoveAt(pageSessions.Count - 1);
        }

        var roots = pageSessions.Where(s => enabled.Contains(s.TargetId))
            .GroupBy(s => s.TargetId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => definitions.ListActiveNaradRoots(
                definitions.GetStorageLocatorKey(group.Key), [.. group.Select(s => s.Id)]), StringComparer.Ordinal);
        var mirrors = pageSessions.Select(s => s.TargetId).Distinct(StringComparer.Ordinal)
            .ToDictionary(id => id, id => OwnerMirrors(context.RequestServices.GetService<IChannelAttachmentRegistry>(), user.Id, id), StringComparer.Ordinal);
        JsonObject[] records = [.. pageSessions.Select(s => DirectoryRecord(s, enabled.Contains(s.TargetId),
            roots.GetValueOrDefault(s.TargetId)?.GetValueOrDefault(s.Id), mirrors[s.TargetId]))];
        string? nextCursor = hasMore && pageSessions.Count > 0
            ? EncodeCursor(pageSessions[^1].UpdatedAt, pageSessions[^1].Id)
            : null;

        context.Response.Headers.CacheControl = "no-store";
        return Results.Json(new NaradSessionListResponse(records, nextCursor), KautukaJsonContext.Default.NaradSessionListResponse);
    }

    private static IResult GetMetadata(string sessionId, IGatewayAuthGuard auth, HttpContext context,
        IGatewaySessionStore sessions, IGatewayCatalogStore catalog, IAgentDefinitionStore definitions)
    {
        if (!auth.TryAuthorize(context, out GatewayUser? user) || user is null) return Results.Unauthorized();
        if (!sessions.TryGetSession(sessionId, out GatewaySession? session) || session is null) return Results.NotFound();
        if (session.TargetType != "agent" || !GatewayOwnershipAccess.CanAccessSession(user, session)
            || !catalog.TryGetAgent(session.TargetId, out GatewayAgent? agent) || agent is null || !GatewayOwnershipAccess.CanAccessAgent(user, agent))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        context.Response.Headers.CacheControl = "no-store";
        return Results.Json(DirectoryRecord(session, agent.Enabled, definitions, context), KautukaJsonContext.Default.JsonObject);
    }

    private static async Task<IResult> CreateAsync(JsonElement body, IGatewayAuthGuard auth, HttpContext context,
        IGatewayCatalogStore catalog, [FromServices] ISessionLifecycleService lifecycle, IAgentDefinitionStore definitions,
        CancellationToken cancellationToken)
    {
        if (!auth.TryAuthorize(context, out GatewayUser? user) || user is null) return Results.Unauthorized();
        if (body.ValueKind != JsonValueKind.Object || body.TryGetStringProperty("agentId") is not string agentId
            || body.TryGetStringProperty("requestId") is not string requestId || string.IsNullOrWhiteSpace(requestId)
            || requestId.Length > 128)
            return NaradIntentResponses.Rejected("An agent and a request identifier are required.");
        if (!catalog.TryGetAgent(agentId, out GatewayAgent? agent) || agent is null || !GatewayOwnershipAccess.CanAccessAgent(user, agent))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (!agent.Enabled) return NaradIntentResponses.Conflict("This helper is unavailable.");

        try
        {
            GatewaySession created = await lifecycle.CreateSessionAsync("agent", agent.Id, user.Id, cancellationToken,
                "chat", requestId).ConfigureAwait(false);
            context.Response.Headers.CacheControl = "no-store";
            return Results.Json(DirectoryRecord(created, true, definitions, context), KautukaJsonContext.Default.JsonObject);
        }
        catch (SessionRequestConflictException)
        {
            return NaradIntentResponses.Conflict("This request identifier belongs to a different session request.");
        }
    }

    private static JsonObject DirectoryRecord(GatewaySession session, bool enabled, IAgentDefinitionStore definitions, HttpContext context)
    {
        string? active = null;
        if (enabled)
        {
            string storage = definitions.GetStorageLocatorKey(session.TargetId);
            active = definitions.ListNaradRootRunIdsForSession(storage, session.Id)
                .LastOrDefault(id => !definitions.IsNaradRootRunAdmissionClosed(storage, id));
        }

        return DirectoryRecord(SessionDirectoryEntry.FromSession(session), enabled, active,
            OwnerMirrors(context.RequestServices.GetService<IChannelAttachmentRegistry>(), session.OwnerUserId, session.TargetId));
    }

    internal static string[]? OwnerMirrors(IChannelAttachmentRegistry? registry, string? owner, string agentId)
    {
        if (string.IsNullOrWhiteSpace(owner) || registry is null)
            return null;
        return [.. ChannelOutboundDestinations.OwnerMirrors(registry, owner, agentId)
            .Select(destination => destination.Registration.ChannelType.ToUpperInvariant() switch
            {
                "TELEGRAM" => "Telegram",
                "SLACK" => "Slack",
                _ => "another linked channel",
            }).Distinct(StringComparer.Ordinal)];
    }

    private static JsonObject DirectoryRecord(SessionDirectoryEntry session, bool enabled, string? active, string[]? mirrors)
    {
        JsonObject record = ToSessionRecord(session);
        if (mirrors is not null)
            record["kautukaMirrors"] = JsonSerializer.SerializeToNode(mirrors, KautukaJsonContext.Default.StringArray);
        record["activeRootRunId"] = active;
        record["resumable"] = enabled && string.IsNullOrWhiteSpace(session.ArchivedAt);
        record["availability"] = enabled ? "available" : "unavailable";
        return record;
    }

    internal static IResult? ValidateSessionAccess(
        string sessionId,
        GatewayAgent agent,
        GatewayUser user,
        IGatewaySessionStore sessions,
        out GatewaySession? session,
        bool adminFallback = false)
    {
        session = null;
        if (!sessions.TryGetSession(sessionId, out GatewaySession? resolvedSession) || resolvedSession is null)
        {
            return Results.Json(new GatewayErrorResponse("Session not found"), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status404NotFound);
        }

        if (!string.Equals(resolvedSession.TargetType, "agent", StringComparison.Ordinal)
            || !string.Equals(resolvedSession.TargetId, agent.Id, StringComparison.Ordinal)
            || !GatewayOwnershipAccess.CanAccessSession(user, resolvedSession, adminFallback))
        {
            return Results.Json(new GatewayErrorResponse("Forbidden."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status403Forbidden);
        }

        session = resolvedSession;
        return null;
    }

    internal static bool TrySetStreamAccessFailure(
        HttpContext context,
        string sessionId,
        GatewayAgent agent,
        GatewayUser user,
        IGatewaySessionStore sessions,
        out GatewaySession? session,
        bool adminFallback = false)
    {
        session = null;
        if (!sessions.TryGetSession(sessionId, out GatewaySession? resolvedSession) || resolvedSession is null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return true;
        }

        if (!string.Equals(resolvedSession.TargetType, "agent", StringComparison.Ordinal)
            || !string.Equals(resolvedSession.TargetId, agent.Id, StringComparison.Ordinal)
            || !GatewayOwnershipAccess.CanAccessSession(user, resolvedSession, adminFallback))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return true;
        }

        session = resolvedSession;
        return false;
    }

    internal static IResult? ValidateCapabilitiesSessionAccess(
        string sessionId,
        GatewayAgent agent,
        GatewayUser user,
        IGatewaySessionStore sessions)
    {
        if (!sessions.TryGetSession(sessionId, out GatewaySession? resolvedSession) || resolvedSession is null)
        {
            return Results.Json(new GatewayErrorResponse("Session not found"), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status404NotFound);
        }

        if (!string.Equals(resolvedSession.TargetType, "agent", StringComparison.Ordinal)
            || !string.Equals(resolvedSession.TargetId, agent.Id, StringComparison.Ordinal)
            || !GatewayOwnershipAccess.CanAccessSession(user, resolvedSession))
        {
            return Results.Json(new GatewayErrorResponse("Forbidden."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status403Forbidden);
        }

        return null;
    }

    internal static bool TryResolveAgentId(JsonElement body, string? queryAgentId, out string? agentId)
    {
        if (!string.IsNullOrWhiteSpace(queryAgentId))
        {
            agentId = queryAgentId;
            return true;
        }

        if (body.ValueKind is JsonValueKind.Object
            && body.TryGetProperty("agentId", out JsonElement agentIdElement)
            && agentIdElement.ValueKind is JsonValueKind.String)
        {
            agentId = agentIdElement.GetString();
            return !string.IsNullOrWhiteSpace(agentId);
        }

        agentId = null;
        return false;
    }

    private static string EncodeCursor(string updatedAt, string id)
        => Convert.ToBase64String(Encoding.UTF8.GetBytes($"{updatedAt}|{id}"));

    private static bool TryParseCursor(string? cursor, out string updatedAt, out string id)
    {
        updatedAt = string.Empty;
        id = string.Empty;
        if (string.IsNullOrWhiteSpace(cursor))
        {
            return false;
        }

        try
        {
            string decoded = Encoding.UTF8.GetString(Convert.FromBase64String(cursor));
            int separatorIndex = decoded.LastIndexOf('|');
            if (separatorIndex <= 0 || separatorIndex >= decoded.Length - 1)
            {
                return false;
            }

            updatedAt = decoded[..separatorIndex];
            id = decoded[(separatorIndex + 1)..];
            return !string.IsNullOrWhiteSpace(updatedAt) && !string.IsNullOrWhiteSpace(id);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

internal sealed record NaradSessionListResponse(IReadOnlyList<JsonObject> Sessions, string? NextCursor);

internal sealed record NaradIntentResponse(
    string Status,
    string? Detail = null,
    long? CurrentRevision = null,
    long? CurrentSessionSequence = null);

internal static class NaradIntentResponses
{
    public static IResult Accepted(long? currentRevision = null, long? currentSessionSequence = null, string? detail = null)
        => Results.Json(
            new NaradIntentResponse(
                "accepted", detail,
                CurrentRevision: currentRevision,
                CurrentSessionSequence: currentSessionSequence),
            KautukaJsonContext.Default.NaradIntentResponse);

    public static IResult Rejected(string detail, int statusCode = StatusCodes.Status400BadRequest)
        => Results.Json(new NaradIntentResponse("rejected", detail), KautukaJsonContext.Default.NaradIntentResponse, statusCode: statusCode);

    public static IResult Conflict(string detail)
        => Results.Json(new NaradIntentResponse("conflict", detail), KautukaJsonContext.Default.NaradIntentResponse, statusCode: StatusCodes.Status409Conflict);
}
