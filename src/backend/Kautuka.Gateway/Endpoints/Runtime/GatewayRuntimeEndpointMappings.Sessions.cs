using System.Text.Json;

using Kautuka.Gateway.Domain.Sessions;
using Kautuka.Gateway.Domain.Stores;

namespace Kautuka.Gateway.Endpoints.Runtime;

internal sealed record GatewaySessionContextUsage(int? EstimatedTokens, int? WindowTokens, int? ThresholdPercent, bool AutoSuspended);

internal static partial class GatewayRuntimeEndpointMappings
{
    internal static void MapGatewayRuntimeSessionEndpoints(WebApplication app)
    {
        app.MapPost("/api/sessions", async (JsonElement body, ISessionLifecycleService sessionLifecycleService, IGatewayCatalogStore catalog, IGatewayAuthGuard auth, HttpContext context, CancellationToken cancellationToken) =>
        {
            if (!auth.TryAuthorize(context, out GatewayUser? user) || user is null)
            {
                return Results.Unauthorized();
            }

            string targetType = body.GetStringProperty("targetType", "agent");
            string targetId = body.GetStringProperty("targetId", "");
            if (string.Equals(targetType, "agent", StringComparison.OrdinalIgnoreCase))
            {
                if (!catalog.TryGetAgent(targetId, out GatewayAgent? agent) || !GatewayOwnershipAccess.CanAccessAgent(user, agent))
                {
                    return Results.Json(new GatewayErrorResponse("Forbidden."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status403Forbidden);
                }
            }

            string? source = body.GetStringProperty("source", "").Trim() is var parsedSource && string.IsNullOrWhiteSpace(parsedSource) ? null : parsedSource;
            GatewaySession session = await sessionLifecycleService.CreateSessionAsync(targetType, targetId, user.Id, cancellationToken, source).ConfigureAwait(false);
            return Results.Json(session, KautukaJsonContext.Default.GatewaySession);
        });

        app.MapGet("/api/sessions/recent", (int? limit, IGatewaySessionStore sessions, IGatewayCatalogStore catalog, IGatewayAuthGuard auth, HttpContext context) =>
        {
            if (!auth.TryAuthorize(context, out GatewayUser? user) || user is null)
            {
                return Results.Unauthorized();
            }

            int boundedLimit = Math.Clamp(limit ?? 20, 1, 200);
            GatewaySession[] visibleSessions = [.. sessions.ListRecentSessions(user.Id, boundedLimit)
                .Where(session => !string.Equals(session.TargetType, "agent", StringComparison.Ordinal)
                    || (catalog.TryGetAgent(session.TargetId, out GatewayAgent? agent)
                        && GatewayOwnershipAccess.CanAccessAgent(user, agent)))];
            return Results.Json(new GatewaySessionsResponse(visibleSessions), KautukaJsonContext.Default.GatewaySessionsResponse);
        });

        app.MapGet("/api/sessions/agents/{agentId}", (string agentId, IGatewaySessionStore sessions, IGatewayCatalogStore catalog, IGatewayAuthGuard auth, HttpContext context) =>
        {
            if (!auth.TryAuthorize(context, out GatewayUser? user) || user is null)
            {
                return Results.Unauthorized();
            }

            if (!catalog.TryGetAgent(agentId, out GatewayAgent? agent) || !GatewayOwnershipAccess.CanAccessAgent(user, agent))
            {
                return Results.Json(new GatewayErrorResponse("Forbidden."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status403Forbidden);
            }

            return Results.Json(
                new GatewaySessionsResponse([.. sessions.ListSessions("agent", agentId, user.Id)]),
                KautukaJsonContext.Default.GatewaySessionsResponse);
        });

        app.MapGet("/api/sessions/{sessionId}", (string sessionId, IGatewaySessionStore sessions, IGatewayAuthGuard auth, HttpContext context) =>
        {
            if (!auth.TryAuthorize(context, out GatewayUser? user) || user is null)
            {
                return Results.Unauthorized();
            }

            if (!sessions.TryGetSession(sessionId, out GatewaySession? session) || session is null)
            {
                return Results.Json(new GatewayErrorResponse("Session not found"), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status404NotFound);
            }

            return GatewayOwnershipAccess.CanAccessSession(user, session)
                ? Results.Json(session, KautukaJsonContext.Default.GatewaySession)
                : Results.Json(new GatewayErrorResponse("Forbidden."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status403Forbidden);
        });

        app.MapGet("/api/sessions/{sessionId}/context-usage", (string sessionId, IGatewaySessionStore sessions, IPlatformConfigurationProvider config, MafSessionStore mafSessions, ISessionCompactionService compaction, IGatewayAuthGuard auth, HttpContext context) =>
        {
            if (!auth.TryAuthorize(context, out GatewayUser? user) || user is null)
                return Results.Unauthorized();

            if (!sessions.TryGetSession(sessionId, out GatewaySession? session) || session is null)
                return Results.Json(new GatewayErrorResponse("Session not found"), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status404NotFound);

            if (!GatewayOwnershipAccess.CanAccessSession(user, session))
                return Results.Json(new GatewayErrorResponse("Forbidden."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status403Forbidden);

            PlatformConfiguration configuration = config.GetCurrent();
            var (estimated, suspended) = mafSessions.ReadContext(session, configuration.Memory);
            bool paused = suspended || compaction.HasInMemoryPause(session.Id);
            GatewaySessionContextUsage usage = SessionContextLimits.TryResolve(configuration, session.TargetType, session.TargetId, out var limits)
                ? new(estimated, limits.WindowTokens, limits.ThresholdPercent, paused)
                : new(estimated, null, null, paused);
            context.Response.Headers.CacheControl = "no-store";
            return Results.Json(usage, KautukaJsonContext.Default.GatewaySessionContextUsage);
        });

        app.MapDelete("/api/sessions/{sessionId}", (string sessionId, IGatewaySessionStore sessions, IGatewayAuthGuard auth, HttpContext context) =>
        {
            if (!auth.TryAuthorize(context, out GatewayUser? user) || user is null)
            {
                return Results.Unauthorized();
            }

            if (!sessions.TryGetSession(sessionId, out GatewaySession? session) || session is null)
            {
                return Results.Json(new GatewayErrorResponse("Session not found"), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status404NotFound);
            }

            if (!GatewayOwnershipAccess.CanAccessSession(user, session))
            {
                return Results.Json(new GatewayErrorResponse("Forbidden."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status403Forbidden);
            }

            bool removed = sessions.DeleteSession(sessionId);
            return removed
                ? Results.Json(new GatewayBooleanSuccessResponse(true), KautukaJsonContext.Default.GatewayBooleanSuccessResponse)
                : Results.Json(new GatewayErrorResponse("Session not found"), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status404NotFound);
        });

        app.MapPost("/api/sessions/{sessionId}/compact", async (string sessionId, IGatewaySessionStore sessions, ISessionCompactionService compactionService, IGatewayAuthGuard auth, HttpContext context, CancellationToken cancellationToken) =>
        {
            if (!auth.TryAuthorize(context, out GatewayUser? user) || user is null)
            {
                return Results.Unauthorized();
            }

            if (!sessions.TryGetSession(sessionId, out GatewaySession? session) || session is null)
            {
                return Results.Json(new GatewayErrorResponse("Session not found"), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status404NotFound);
            }

            if (!GatewayOwnershipAccess.CanAccessSession(user, session))
            {
                return Results.Json(new GatewayErrorResponse("Forbidden."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status403Forbidden);
            }

            SessionCompactionResult result = await compactionService.CompactManualAsync(sessionId, cancellationToken).ConfigureAwait(false);
            return result.Status switch
            {
                CompactionStatus.Applied or CompactionStatus.Unchanged => Results.Json(result.Session, KautukaJsonContext.Default.GatewaySession),
                _ => Results.Json(new GatewayErrorResponse(result.Message), KautukaJsonContext.Default.GatewayErrorResponse,
                    statusCode: result.Status switch
                    {
                        CompactionStatus.Missing => StatusCodes.Status404NotFound,
                        CompactionStatus.Busy => StatusCodes.Status409Conflict,
                        _ => StatusCodes.Status503ServiceUnavailable,
                    }),
            };
        });
    }
}
