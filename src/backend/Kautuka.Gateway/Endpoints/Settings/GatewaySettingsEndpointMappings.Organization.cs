using System.Text.Json;

using Kautuka.Gateway.Domain.Stores;

namespace Kautuka.Gateway.Endpoints.Settings;

internal static partial class GatewaySettingsEndpointMappings
{
    private static void MapOrganizationEndpoints(WebApplication app)
    {
        MapOrganizationDocuments(app);
        const string knowledge = "/api/settings/organization/knowledge";
        app.MapGet(knowledge, (MemoryManagementService memory, IGatewayAuthGuard auth, HttpContext context) =>
        {
            var denied = auth.RequireAdmin(context, out _);
            if (denied is not null) return denied;
            context.Response.Headers.CacheControl = "private, no-store";
            return Results.Json(memory.ListNotes(), KautukaJsonContext.Default.OrganizationNoteArray);
        });
        app.MapPost(knowledge, (MemoryManagementService memory, IGatewayAuthGuard auth, HttpContext context) =>
            PublishOrganizationNote(null, memory, auth, context));
        app.MapPut(knowledge + "/{id}", (string id, MemoryManagementService memory, IGatewayAuthGuard auth, HttpContext context) =>
            PublishOrganizationNote(id, memory, auth, context));
        app.MapDelete(knowledge + "/{id}", (string id, int revision, MemoryManagementService memory, IGatewayAuthGuard auth, HttpContext context) =>
        {
            var denied = auth.RequireAdmin(context, out _);
            if (denied is not null) return denied;
            return memory.DeleteNote(id, revision) ? Results.NoContent() : Results.Conflict();
        });

        app.MapGet("/api/settings/organization", (IGatewaySettingsStore settings, IGatewayAuthGuard auth, HttpContext context) =>
        {
            if (!auth.TryAuthorize(context, out _))
            {
                return Results.Unauthorized();
            }

            return Results.Json(settings.GetOrganizationPayload(), KautukaJsonContext.Default.GatewayOrganizationSettingsResponse);
        });

        app.MapPut("/api/settings/organization", (JsonElement body, IGatewaySettingsStore settings, IGatewayAuthGuard auth, HttpContext context) =>
        {
            IResult? unauthorized = auth.RequireAdmin(context, out _);
            if (unauthorized is not null)
            {
                return unauthorized;
            }

            try { settings.SaveOrganization(body); }
            catch (InvalidOperationException ex) { return Results.Json(new GatewayErrorResponse(ex.Message), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: 400); }
            return Results.Json(settings.GetOrganizationPayload(), KautukaJsonContext.Default.GatewayOrganizationSettingsResponse);
        });
    }

    private static async Task<IResult> PublishOrganizationNote(string? id, MemoryManagementService memory, IGatewayAuthGuard auth, HttpContext context)
    {
        var denied = auth.RequireAdmin(context, out var admin);
        if (denied is not null) return denied;
        if (!context.Request.HasJsonContentType()) return Results.BadRequest();
        OrganizationNoteDraft? draft;
        try
        {
            draft = await context.Request.ReadFromJsonAsync(KautukaJsonContext.Default.OrganizationNoteDraft,
                context.RequestAborted).ConfigureAwait(false);
        }
        catch (JsonException) { return Results.BadRequest(); }
        var title = draft?.Title?.Trim();
        var content = draft?.Content?.Trim();
        if (title is not { Length: > 0 and <= 120 } || content is not { Length: > 0 and <= 2000 }
            || title.Contains('\0', StringComparison.Ordinal) || content.Contains('\0', StringComparison.Ordinal) || (id is not null && draft?.Revision is not > 0))
            return Results.BadRequest();
        var saved = memory.PublishNote(admin!.Id, id, title, content, draft?.Revision);
        return saved is null ? Results.Conflict() : Results.Json(saved, KautukaJsonContext.Default.OrganizationNote);
    }
}
