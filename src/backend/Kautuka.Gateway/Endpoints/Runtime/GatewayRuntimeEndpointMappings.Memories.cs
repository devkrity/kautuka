using System.Text.Json;

using Kautuka.Gateway.Domain.Stores;

namespace Kautuka.Gateway.Endpoints.Runtime;

internal static partial class GatewayRuntimeEndpointMappings
{
    internal static void MapGatewayRuntimeMemoryEndpoints(WebApplication app)
    {
        app.MapGet("/api/memories/personal", (MemoryManagementService memory, IGatewayAuthGuard auth, HttpContext context) =>
        {
            if (!auth.TryAuthorize(context, out var user) || user is null) return Results.Unauthorized();
            return Results.Json(memory.ListPersonal(user.Id), KautukaJsonContext.Default.GatewayMemoryFactArray);
        });

        app.MapPost("/api/memories/agents/{agentId}/facts/{factId}/personal", (string agentId, string factId, string updatedAt,
            IGatewayCatalogStore catalog, MemoryManagementService memory, IGatewayAuthGuard auth, HttpContext context) =>
        {
            if (!auth.TryAuthorize(context, out var user) || user is null) return Results.Unauthorized();
            if (!catalog.TryGetAgent(agentId, out var agent) || !GatewayOwnershipAccess.CanAccessAgent(user, agent))
                return Results.NotFound();
            return memory.SavePersonalMemory(agentId, user.Id, factId, updatedAt) switch
            {
                true => Results.NoContent(),
                false => Results.Conflict(),
                _ => Results.NotFound()
            };
        });

        app.MapPut("/api/memories/personal/{factId}", async (string factId, MemoryManagementService memory, IGatewayAuthGuard auth, HttpContext context) =>
        {
            if (!auth.TryAuthorize(context, out var user) || user is null) return Results.Unauthorized();
            var body = await context.Request.ReadFromJsonAsync(KautukaJsonContext.Default.JsonElement, context.RequestAborted).ConfigureAwait(false);
            if (body.ValueKind != JsonValueKind.Object) return Results.BadRequest();
            string title = body.GetStringProperty("title", "").Trim();
            string content = body.GetStringProperty("content", "").Trim();
            string category = body.GetStringProperty("category", "general").Trim();
            string expected = body.GetStringProperty("updatedAt", "");
            if (content.Length == 0 || expected.Length == 0) return Results.BadRequest();
            return memory.UpdatePersonal(user.Id, factId, title, content, category, expected)
                ? Results.NoContent() : Results.Conflict();
        });

        app.MapDelete("/api/memories/personal/{factId}", (string factId, MemoryManagementService memory, IGatewayAuthGuard auth, HttpContext context) =>
        {
            if (!auth.TryAuthorize(context, out var user) || user is null) return Results.Unauthorized();
            return memory.DeletePersonal(user.Id, factId) ? Results.NoContent() : Results.NotFound();
        });

        app.MapGet("/api/memories/agents/{agentId}", (string agentId, IGatewaySessionStore sessions, IGatewayCatalogStore catalog, IGatewayAuthGuard auth, HttpContext context) =>
        {
            if (!auth.TryAuthorize(context, out GatewayUser? user) || user is null)
            {
                return Results.Unauthorized();
            }

            if (!catalog.TryGetAgent(agentId, out GatewayAgent? agent) || !GatewayOwnershipAccess.CanAccessAgent(user, agent))
            {
                return Results.Json(new GatewayErrorResponse("Forbidden."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status403Forbidden);
            }

            return Results.Json(sessions.GetMemories("agent", agentId, user.Id), KautukaJsonContext.Default.GatewayMemoriesResponse);
        });

        const string preferences = "/api/memories/agents/{agentId}/preferences";
        app.MapGet(preferences, (string agentId, IGatewayCatalogStore catalog, MemoryManagementService memory, IGatewayAuthGuard auth, HttpContext context) =>
        {
            if (!auth.TryAuthorize(context, out var user) || user is null) return Results.Unauthorized();
            if (!catalog.TryGetAgent(agentId, out var agent) || !GatewayOwnershipAccess.CanAccessAgent(user, agent))
                return Results.NotFound();
            var value = memory.GetPreferences(user.Id, agentId);
            context.Response.Headers.ETag = value.ETag;
            context.Response.Headers.CacheControl = "private, no-store";
            return Results.Json(value, KautukaJsonContext.Default.HelperMemoryPreferences);
        });

        app.MapPut(preferences, async (string agentId, IGatewayCatalogStore catalog, MemoryManagementService memory, IGatewayAuthGuard auth, HttpContext context) =>
        {
            if (!auth.TryAuthorize(context, out var user) || user is null) return Results.Unauthorized();
            if (!catalog.TryGetAgent(agentId, out var agent) || !GatewayOwnershipAccess.CanAccessAgent(user, agent))
                return Results.NotFound();
            HelperMemoryPreferences? value;
            try
            {
                value = await context.Request.ReadFromJsonAsync(KautukaJsonContext.Default.HelperMemoryPreferences,
                    context.RequestAborted).ConfigureAwait(false);
            }
            catch (JsonException) { return Results.BadRequest(); }
            if (value is null) return Results.BadRequest();
            string? expected = context.Request.Headers.IfMatch.FirstOrDefault();
            if (!memory.SavePreferences(user.Id, agentId, value, expected))
                return Results.StatusCode(StatusCodes.Status412PreconditionFailed);
            return Results.NoContent();
        });

        app.MapPut("/api/sessions/{sessionId}/history-sharing", (string sessionId, bool shared, IGatewaySessionStore sessions,
            IGatewayCatalogStore catalog, MemoryManagementService memory,
            IGatewayAuthGuard auth, HttpContext context) =>
        {
            if (!auth.TryAuthorize(context, out GatewayUser? user) || user is null) return Results.Unauthorized();
            if (!sessions.TryGetSession(sessionId, out var session) || session is null || session.OwnerUserId != user.Id
                || session.TargetType != "agent" || session.Originator != "chat" || session.ArchivedAt is not null
                || !catalog.TryGetAgent(session.TargetId, out var agent) || !GatewayOwnershipAccess.CanAccessAgent(user, agent))
                return Results.NotFound();
            return memory.SetHistorySharing(session, shared)
                ? Results.NoContent() : Results.NotFound();
        });

        app.MapDelete("/api/memories/{factId}", (string factId, IGatewaySessionStore sessions, IGatewayAuthGuard auth, HttpContext context) =>
        {
            if (!auth.TryAuthorize(context, out GatewayUser? user) || user is null)
            {
                return Results.Unauthorized();
            }

            bool factExists = false;
            foreach (GatewaySession session in sessions.ListRecentSessions(user.Id, 200))
            {
                GatewayMemoriesResponse candidate = sessions.GetMemories(session.TargetType, session.TargetId, user.Id);
                if (candidate.Facts.Any(item => string.Equals(item.Id, factId, StringComparison.Ordinal)))
                {
                    factExists = true;
                    break;
                }
            }

            if (!factExists)
            {
                return Results.Json(new GatewayErrorResponse("Memory fact not found"), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status404NotFound);
            }

            bool removed = sessions.DeleteMemoryFact(factId);
            return removed
                ? Results.Json(new GatewayBooleanSuccessResponse(true), KautukaJsonContext.Default.GatewayBooleanSuccessResponse)
                : Results.Json(new GatewayErrorResponse("Memory fact not found"), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status404NotFound);
        });

        app.MapMethods("/api/memories/{factId}", ["PATCH"], async (string factId, HttpContext context, IGatewaySessionStore sessions, IGatewayAuthGuard auth) =>
        {
            if (!auth.TryAuthorize(context, out GatewayUser? user) || user is null)
            {
                return Results.Unauthorized();
            }

            JsonElement body = await context.Request.ReadFromJsonAsync(KautukaJsonContext.Default.JsonElement, context.RequestAborted).ConfigureAwait(false);
            string title = body.GetStringProperty("title", "").Trim();
            string content = body.GetStringProperty("content", "").Trim();
            string category = body.GetStringProperty("category", "general").Trim();

            if (string.IsNullOrWhiteSpace(content))
            {
                return Results.Json(new GatewayErrorResponse("content is required"), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status400BadRequest);
            }

            bool factExists = false;
            foreach (GatewaySession session in sessions.ListRecentSessions(user.Id, 200))
            {
                GatewayMemoriesResponse candidate = sessions.GetMemories(session.TargetType, session.TargetId, user.Id);
                if (candidate.Facts.Any(item => string.Equals(item.Id, factId, StringComparison.Ordinal)))
                {
                    factExists = true;
                    break;
                }
            }

            if (!factExists)
            {
                return Results.Json(new GatewayErrorResponse("Memory fact not found"), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status404NotFound);
            }

            bool updated = sessions.UpdateMemoryFact(factId, title, content, category);
            return updated
                ? Results.Json(new GatewayBooleanSuccessResponse(true), KautukaJsonContext.Default.GatewayBooleanSuccessResponse)
                : Results.Json(new GatewayErrorResponse("Memory fact not found"), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status404NotFound);
        });
    }
}
