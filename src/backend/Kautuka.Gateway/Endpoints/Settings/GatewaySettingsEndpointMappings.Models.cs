using System.Text.Json;

using Kautuka.Gateway.Domain.Stores;

namespace Kautuka.Gateway.Endpoints.Settings;

internal static partial class GatewaySettingsEndpointMappings
{
    private static void MapModelSettingsEndpoints(WebApplication app)
    {
        app.MapGet("/api/settings/models", (IGatewayCatalogStore catalog, IGatewayAuthGuard auth, HttpContext context) =>
        {
            if (!auth.TryAuthorize(context, out _))
            {
                return Results.Unauthorized();
            }

            return Results.Json(
                new GatewayModelsResponse([..
                    catalog.ListModels().Select(model => new GatewayModelListItem(
                        model.Id,
                        model.ProviderId,
                        model.ModelName,
                        model.Settings,
                        model.Capabilities,
                        model.CreatedAt))]),
                KautukaJsonContext.Default.GatewayModelsResponse);
        });

        app.MapPost("/api/settings/models/reasoning", async Task<IResult> (JsonElement body, IGatewayAuthGuard auth, HttpContext context) =>
        {
            if (!auth.TryAuthorize(context, out GatewayUser? user) || user is null) return Results.Unauthorized();
            var config = context.RequestServices.GetRequiredService<IPlatformConfigurationProvider>().GetCurrent();
            string id = body.GetStringProperty("modelId", "");
            var saved = config.Models.FirstOrDefault(m => m.Id == id);
            if (saved is null && auth.RequireAdmin(context, out _) is { } denied) return denied;
            string providerId = saved?.ProviderId ?? body.GetStringProperty("providerId", "");
            string name = saved?.ModelName ?? body.GetStringProperty("modelName", "").Trim();
            var provider = config.Providers.FirstOrDefault(p => p.Id == providerId);
            if (provider is null || name.Length is 0 or > 512) return Results.BadRequest();
            var controls = ReasoningControls.Known(provider.Type, name);
            if (provider.Type == "ollama")
            {
                using var scope = Kautuka.NetworkAccess.Client.NetworkAccessContext.BeginScope(
                    userId: user.Id, agentId: "gateway", purpose: "ai-discovery", service: "ai-model");
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                try
                {
                    var factory = context.RequestServices.GetRequiredService<KautukaAiClientFactory>();
                    var (info, _) = await factory.IntrospectModelAsync(provider, name, timeout.Token).ConfigureAwait(false);
                    controls = new(info.ReasoningLevels ?? [], info.DefaultReasoning);
                }
                catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
                {
                    return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
                }
            }
            var levels = JsonSerializer.SerializeToNode(controls.Levels, KautukaJsonContext.Default.StringArray);
            return Results.Json(new System.Text.Json.Nodes.JsonObject
            {
                ["levels"] = levels,
                ["default"] = controls.Default,
            }, KautukaJsonContext.Default.JsonObject);
        });

        app.MapPost("/api/settings/models/discover", async (JsonElement body, IModelProbeService modelProbeService, IGatewayAuthGuard auth, HttpContext context) =>
        {
            IResult? unauthorized = auth.RequireAdmin(context, out GatewayUser? adminUser);
            if (unauthorized is not null || adminUser is null)
            {
                return unauthorized ?? Results.Unauthorized();
            }

            using IDisposable nacScope = Kautuka.NetworkAccess.Client.NetworkAccessContext.BeginScope(
                userId: adminUser.Id,
                agentId: "gateway",
                purpose: "ai-discovery",
                service: "ai-model");
            return Results.Json(
                new GatewayDiscoveredModelsResponse([..
                    (await modelProbeService.DiscoverModelsAsync(body.GetStringProperty("providerId", "")).ConfigureAwait(false))
                        .Select(model => new GatewayDiscoveredModelItem(
                            model.Id,
                            model.DisplayName,
                            model.Description,
                            model.SupportsChat,
                            model.SupportsEmbeddings,
                            model.CapabilityTags))]),
                KautukaJsonContext.Default.GatewayDiscoveredModelsResponse);
        })
        .Produces<GatewayDiscoveredModelsResponse>(StatusCodes.Status200OK);

        app.MapPost("/api/settings/models/probe-candidate", async (JsonElement body, IModelProbeService probeService, IGatewayAuthGuard auth, HttpContext context) =>
        {
            IResult? unauthorized = auth.RequireAdmin(context, out GatewayUser? adminUser);
            if (unauthorized is not null || adminUser is null)
            {
                return unauthorized ?? Results.Unauthorized();
            }

            using IDisposable nacScope = Kautuka.NetworkAccess.Client.NetworkAccessContext.BeginScope(
                userId: adminUser.Id,
                agentId: "gateway",
                purpose: "ai-probe",
                service: "ai-model");
            GatewayModelCapabilities capabilities = await probeService.ProbeModelCandidateAsync(
                body.GetStringProperty("providerId", string.Empty),
                body.GetStringProperty("modelName", string.Empty)).ConfigureAwait(false);
            string? warningMessage = capabilities.AgentConversations is false
                ? "This model may not work for agent conversations"
                : null;

            return Results.Json(
                new GatewayModelCandidateProbeResponse(capabilities, warningMessage),
                KautukaJsonContext.Default.GatewayModelCandidateProbeResponse);
        })
        .Produces<GatewayModelCandidateProbeResponse>(StatusCodes.Status200OK);

        app.MapPost("/api/settings/models/save", (JsonElement body, IGatewayCatalogStore catalog, IGatewayAuthGuard auth, HttpContext context) =>
        {
            IResult? unauthorized = auth.RequireAdmin(context, out _);
            if (unauthorized is not null)
            {
                return unauthorized;
            }

            if (body.GetObjectProperty("settings")["reasoning"] is { } raw &&
                (raw is not System.Text.Json.Nodes.JsonValue value || !value.TryGetValue<string>(out var level)
                 || !catalog.TryGetProvider(body.GetStringProperty("providerId", ""), out var provider) || provider is null
                 || !ReasoningControls.Accepts(provider.Type, body.GetStringProperty("modelName", ""), level)))
                return Results.BadRequest(new GatewayErrorResponse("Unsupported reasoning setting."));
            GatewayModel model = catalog.SaveModel(body);
            return Results.Json(
                new GatewayModelResponse(new GatewayModelListItem(
                    model.Id,
                    model.ProviderId,
                    model.ModelName,
                    model.Settings,
                    model.Capabilities,
                    model.CreatedAt)),
                KautukaJsonContext.Default.GatewayModelResponse);
        });

        app.MapPost("/api/settings/models/{modelId}/probe", async (string modelId, IModelProbeService probeService, IGatewayAuthGuard auth, HttpContext context) =>
        {
            IResult? unauthorized = auth.RequireAdmin(context, out GatewayUser? adminUser);
            if (unauthorized is not null || adminUser is null)
            {
                return unauthorized ?? Results.Unauthorized();
            }

            using IDisposable nacScope = Kautuka.NetworkAccess.Client.NetworkAccessContext.BeginScope(
                userId: adminUser.Id,
                agentId: "gateway",
                purpose: "ai-probe",
                service: "ai-model");
            GatewayModelCapabilities? capabilities = await probeService.ProbeModelAsync(modelId).ConfigureAwait(false);
            return capabilities is null
                ? Results.Json(new GatewayErrorResponse("Model not found"), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status404NotFound)
                : Results.Json(
                    new GatewayModelCapabilitiesResponse(capabilities),
                    KautukaJsonContext.Default.GatewayModelCapabilitiesResponse);
        });

        app.MapDelete("/api/settings/models/{modelId}", (string modelId, IGatewayCatalogStore catalog, IGatewayAuthGuard auth, HttpContext context) =>
        {
            IResult? unauthorized = auth.RequireAdmin(context, out _);
            if (unauthorized is not null)
            {
                return unauthorized;
            }

            return catalog.DeleteModel(modelId)
                ? Results.Json(new GatewayBooleanSuccessResponse(true), KautukaJsonContext.Default.GatewayBooleanSuccessResponse)
                : Results.Json(new GatewayErrorResponse("Model not found"), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status404NotFound);
        });
    }
}
