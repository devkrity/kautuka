using System.Globalization;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Stores;

namespace Kautuka.Gateway.Endpoints.Settings;

internal static partial class GatewaySettingsEndpointMappings
{
    private static void MapHelperSetupEndpoints(WebApplication app)
    {
        app.MapGet("/api/settings/helper-setup", IResult (IGatewaySettingsStore settings, IGatewayAuthGuard auth, HttpContext context) =>
            auth.RequireAdmin(context, out _) ?? Results.Json(SetupPayload(settings), KautukaJsonContext.Default.JsonObject));
        app.MapPut("/api/settings/helper-setup", IResult (JsonObject body, IGatewaySettingsStore settings, IGatewayAuthGuard auth, HttpContext context) =>
        {
            IResult? denied = auth.RequireAdmin(context, out _);
            if (denied is not null) return denied;
            try
            {
                settings.WriteSettingJson(HelperSetupTemplates.SettingKey, HelperSetupTemplates.ValidatePayload(body));
                return Results.Json(SetupPayload(settings), KautukaJsonContext.Default.JsonObject);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FormatException)
            {
                return Results.Json(new GatewayErrorResponse(ex.Message), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: 400);
            }
        });
        app.MapGet("/api/settings/regional-choices", IResult (IGatewayAuthGuard auth, HttpContext context, TimeProvider clock) =>
            auth.TryAuthorize(context, out _) ? Results.Json(RegionalSettings.Choices(clock.GetUtcNow(), context.Request.Query["timeZone"].ToString()), KautukaJsonContext.Default.JsonObject) : Results.Unauthorized());
        app.MapGet("/api/autopilot/default-time-zone", IResult (IGatewaySettingsStore settings, IPlatformConfigurationProvider configuration, IGatewayAuthGuard auth, HttpContext context) =>
            auth.TryAuthorize(context, out GatewayUser? user) && user is not null
                ? Results.Json(new JsonObject { ["timeZone"] = RegionalSettings.Zone(RegionalSettings.EffectiveZone(settings, user.Id, configuration.GetCurrent().System.TimeZone))?.Id ?? "UTC" }, KautukaJsonContext.Default.JsonObject)
                : Results.Unauthorized());
        app.MapGet("/api/auth/me/time-zone", IResult (IGatewaySettingsStore settings, IGatewayAuthGuard auth, HttpContext context) =>
            auth.TryAuthorize(context, out GatewayUser? user) && user is not null
                ? Results.Json(new JsonObject { ["timeZone"] = settings.ReadSettingJson(RegionalSettings.PersonalKey(user.Id)) ?? "" }, KautukaJsonContext.Default.JsonObject)
                : Results.Unauthorized());
        app.MapPut("/api/auth/me/time-zone", IResult (JsonObject body, IGatewaySettingsStore settings, IGatewayAuthGuard auth, HttpContext context) =>
        {
            if (!auth.TryAuthorize(context, out GatewayUser? user) || user is null) return Results.Unauthorized();
            if (body["timeZone"] is not JsonValue value || !value.TryGetValue(out string? candidate)) return Results.Json(new GatewayErrorResponse("Choose a supported time zone from the list."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: 400);
            TimeZoneInfo? zone = RegionalSettings.Zone(candidate);
            if (!string.IsNullOrWhiteSpace(candidate) && zone is null)
                return Results.Json(new GatewayErrorResponse("Choose a supported time zone from the list."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: 400);
            settings.WriteSettingJson(RegionalSettings.PersonalKey(user.Id), zone?.Id ?? "");
            return Results.Json(new JsonObject { ["timeZone"] = zone?.Id ?? "" }, KautukaJsonContext.Default.JsonObject);
        });
        app.MapGet("/api/settings/memory/notes", IResult (IGatewaySettingsStore settings, IPlatformConfigurationProvider config, IGatewayAuthGuard auth, HttpContext context) =>
            auth.RequireAdmin(context, out _) ?? Results.Json(NotePayload(config.GetCurrent().Memory), KautukaJsonContext.Default.JsonObject));
        app.MapPut("/api/settings/memory/notes", IResult (JsonObject body, IGatewaySettingsStore settings, IGatewayAuthGuard auth, HttpContext context) =>
        {
            IResult? denied = auth.RequireAdmin(context, out _);
            if (denied is not null) return denied;
            if (body["noteLength"] is not JsonValue lengthValue || !lengthValue.TryGetValue(out int length) || length < 1
                || body["noteCategories"] is not JsonValue categoriesValue || !categoriesValue.TryGetValue(out string? categories)
                || string.IsNullOrWhiteSpace(categories))
                return Results.Json(new GatewayErrorResponse("Enter a positive note length and at least one category."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: 400);
            settings.WriteSettingJson("memory.note_length", length.ToString(CultureInfo.InvariantCulture));
            settings.WriteSettingJson("memory.note_categories", categories);
            return Results.Json(body, KautukaJsonContext.Default.JsonObject);
        });
    }

    private static JsonObject SetupPayload(IGatewaySettingsStore settings) => HelperSetupTemplates.Payload(settings);

    private static JsonObject NotePayload(MemorySettings settings) => new()
    {
        ["noteLength"] = settings.NoteLength,
        ["noteCategories"] = settings.NoteCategories,
        ["defaults"] = new JsonObject { ["maxInjectedFacts"] = new MemorySettings().MaxInjectedFacts, ["injectionTokenBudget"] = new MemorySettings().InjectionTokenBudget, ["noteLength"] = new MemorySettings().NoteLength, ["noteCategories"] = new MemorySettings().NoteCategories },
    };
}
