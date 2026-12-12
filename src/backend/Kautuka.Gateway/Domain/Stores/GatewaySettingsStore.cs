using Kautuka.Gateway.Domain.Connectors;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

using Grpc.Core;

using MemorySearchModel = Kautuka.Gateway.Domain.Memory.MemorySearchModel;
using MemoryClaimEvidence = Kautuka.Gateway.Domain.Memory.MemoryClaimEvidence;
using OrganizationDocumentIndex = Kautuka.Gateway.Domain.Memory.OrganizationDocumentIndex;
using Kautuka.Gateway.Domain.Runtime;
using Kautuka.Gateway.Infrastructure.Updates;
using Kautuka.UpdateService.Protos;

using Microsoft.Data.Sqlite;

namespace Kautuka.Gateway.Domain.Stores;

internal sealed class GatewaySettingsStore : IGatewaySettingsStore
{
    private const string personaDefinitionsKey = "agent.persona.definitions";
    private readonly GatewayState state;
    private readonly OrganizationDocumentIndex? documentIndex;
    private readonly KautukaLogLevelSwitch logLevelSwitch;
    private readonly IWorkspaceDesiredStatePublisher desiredStatePublisher;
    private readonly IUpdateServiceGrpcService updateServiceGrpcService;
    private readonly IConfiguration configuration;
    private readonly IPlatformConfigurationProvider configurationProvider;
    private readonly Kautuka.Gateway.Infrastructure.AI.IProviderTypeCatalog providerTypeCatalog;

    public GatewaySettingsStore(GatewayState state, KautukaLogLevelSwitch logLevelSwitch, IWorkspaceDesiredStatePublisher desiredStatePublisher, IUpdateServiceGrpcService updateServiceGrpcService, IConfiguration configuration, IPlatformConfigurationProvider configurationProvider)
        : this(
            state,
            logLevelSwitch,
            desiredStatePublisher,
            updateServiceGrpcService,
            configuration,
            configurationProvider,
            new Kautuka.Gateway.Infrastructure.AI.SeededProviderTypeCatalog())
    {
    }

    public GatewaySettingsStore(GatewayState state, KautukaLogLevelSwitch logLevelSwitch, IWorkspaceDesiredStatePublisher desiredStatePublisher, IUpdateServiceGrpcService updateServiceGrpcService, IConfiguration configuration, IPlatformConfigurationProvider configurationProvider, Kautuka.Gateway.Infrastructure.AI.IProviderTypeCatalog providerTypeCatalog, OrganizationDocumentIndex? documentIndex = null)
    {
        this.documentIndex = documentIndex;
        this.state = state;
        this.logLevelSwitch = logLevelSwitch;
        this.desiredStatePublisher = desiredStatePublisher;
        this.updateServiceGrpcService = updateServiceGrpcService;
        this.configuration = configuration;
        this.configurationProvider = configurationProvider;
        this.providerTypeCatalog = providerTypeCatalog;
    }

    public void Save(JsonElement body)
        => SaveAsync(body).GetAwaiter().GetResult();

    public async Task SaveAsync(JsonElement body, CancellationToken cancellationToken = default)
    {
        string logLevel = state.SystemSettings.LogLevel;
        string releaseChannel = state.SystemSettings.ReleaseChannel;
        string locale = state.SystemSettings.Locale;
        string timeZone = state.SystemSettings.TimeZone;
        bool captureMessageContent = state.SystemSettings.CaptureMessageContent;
        string? sandboxImage = state.SystemSettings.SandboxImage;
        int sandboxCpus = state.SystemSettings.SandboxDefaultCpus;
        string? sandboxMemory = state.SystemSettings.SandboxDefaultMemory;
        int sandboxTimeout = state.SystemSettings.SandboxDefaultTimeout;
        IReadOnlyDictionary<string, string> sandboxEnvironment = configurationProvider.GetCurrent().Kautuka.Sandbox.ContainerEnvironment;
        bool sandboxEnvironmentChanged = false;
        bool documentIngestionEnabled = state.SystemSettings.DocumentIngestionEnabled;
        string documentIngestionInternalParserConnectorId = state.SystemSettings.DocumentIngestionInternalParserConnectorId;
        string documentIngestionInternalParserToolName = state.SystemSettings.DocumentIngestionInternalParserToolName;
        int documentIngestionParserTimeoutSeconds = state.SystemSettings.DocumentIngestionParserTimeoutSeconds;
        string documentIngestionParseRequiredExtensions = state.SystemSettings.DocumentIngestionParseRequiredExtensions;
        bool documentIngestionPdfImageFallbackEnabled = state.SystemSettings.DocumentIngestionPdfImageFallbackEnabled;
        bool documentIngestionVisionRouteAllowed = state.SystemSettings.DocumentIngestionVisionRouteAllowed;
        int modelTimeoutSeconds = state.SystemSettings.ModelTimeoutSeconds;
        int maxRunDurationSeconds = state.SystemSettings.MaxRunDurationSeconds;
        int hitlExpirySeconds = state.SystemSettings.HitlExpirySeconds;
        string hitlExpiryAction = state.SystemSettings.HitlExpiryAction;
        bool allowMultipleToolCalls = state.SystemSettings.AllowMultipleToolCalls;
        bool allowConcurrentInvocation = state.SystemSettings.AllowConcurrentInvocation;
        int maxParallelTools = state.SystemSettings.MaxParallelTools;
        int malformedToolCallRetries = state.SystemSettings.MalformedToolCallRetries;

        if (body.TryGetProperty("system", out JsonElement system) && system.ValueKind == JsonValueKind.Object)
        {
            logLevel = system.GetStringProperty("logLevel", logLevel).ToUpperInvariant();
            if (system.TryGetProperty("updates", out JsonElement updates) && updates.ValueKind == JsonValueKind.Object)
            {
                releaseChannel = NormalizeReleaseChannel(
                    updates.GetStringProperty("releaseChannel", releaseChannel),
                    releaseChannel);
            }

            if (system.TryGetProperty("observability", out JsonElement observability) && observability.ValueKind == JsonValueKind.Object)
            {
                captureMessageContent = observability.GetBoolProperty("captureMessageContent", captureMessageContent);
            }

            if (system.TryGetProperty("runtimeGrounding", out JsonElement runtimeGrounding)
                && runtimeGrounding.ValueKind == JsonValueKind.Object)
            {
                string requestedLocale = runtimeGrounding.GetStringProperty("locale", locale);
                if (requestedLocale != locale) locale = ValidateLocale(requestedLocale);
                string requestedZone = runtimeGrounding.GetStringProperty("timeZone", timeZone);
                if (requestedZone != timeZone) timeZone = ValidateTimeZone(requestedZone);
            }

            if (system.TryGetProperty("runtimeLimits", out JsonElement runtimeLimits)
                && runtimeLimits.ValueKind == JsonValueKind.Object)
            {
                modelTimeoutSeconds = Math.Max(1, runtimeLimits.GetIntProperty("modelTimeoutSeconds", modelTimeoutSeconds));
                maxRunDurationSeconds = Math.Max(0, runtimeLimits.GetIntProperty("maxRunDurationSeconds", maxRunDurationSeconds));
                hitlExpirySeconds = Math.Max(0, runtimeLimits.GetIntProperty("hitlExpirySeconds", hitlExpirySeconds));
                hitlExpiryAction = NormalizeHitlExpiryAction(
                    runtimeLimits.GetStringProperty("hitlExpiryAction", hitlExpiryAction));
                allowMultipleToolCalls = runtimeLimits.GetBoolProperty(
                    "allowMultipleToolCalls", allowMultipleToolCalls);
                allowConcurrentInvocation = runtimeLimits.GetBoolProperty(
                    "allowConcurrentInvocation", allowConcurrentInvocation);
                maxParallelTools = RuntimeSettingKeys.ClampMaxParallelTools(
                    runtimeLimits.GetIntProperty("maxParallelTools", maxParallelTools));
                malformedToolCallRetries = RuntimeSettingKeys.ClampMalformedToolCallRetries(
                    runtimeLimits.GetIntProperty("malformedToolCallRetries", malformedToolCallRetries));
            }
        }

        if (body.TryGetProperty("kautuka", out JsonElement kautuka) && kautuka.ValueKind == JsonValueKind.Object)
        {
            if (kautuka.TryGetProperty("sandbox", out JsonElement sandbox) && sandbox.ValueKind == JsonValueKind.Object)
            {
                sandboxImage = sandbox.GetNullableStringProperty("image") ?? sandboxImage;
                sandboxCpus = sandbox.GetIntProperty("defaultCpus", sandboxCpus);
                sandboxMemory = sandbox.GetNullableStringProperty("defaultMemory") ?? sandboxMemory;
                sandboxTimeout = sandbox.GetIntProperty("defaultTimeout", sandboxTimeout);
                if (sandbox.TryGetProperty("containerEnvironment", out JsonElement environment))
                {
                    if (environment.ValueKind != JsonValueKind.Object)
                        throw new ArgumentException("Sandbox settings need names and text values. " + ConnectorEnvironmentKeyPolicy.SandboxSettingsLocation + " Use NAME=value entries in Sandbox environment settings.");
                    var validated = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (JsonProperty entry in environment.EnumerateObject())
                    {
                        string? value = entry.Value.ValueKind == JsonValueKind.String ? entry.Value.GetString() : null;
                        string? error = ConnectorEnvironmentKeyPolicy.SandboxSettingError(entry.Name, value);
                        bool unchanged = (entry.Value.ValueKind is JsonValueKind.String or JsonValueKind.Null)
                            && sandboxEnvironment.TryGetValue(entry.Name, out string? existingValue)
                            && string.Equals(existingValue, value, StringComparison.Ordinal);
                        if (error is not null && !unchanged) throw new ArgumentException(error);
                        validated[entry.Name] = value!;
                    }
                    sandboxEnvironmentChanged = validated.Count != sandboxEnvironment.Count
                        || validated.Any(entry => !sandboxEnvironment.TryGetValue(entry.Key, out string? previous)
                            || !string.Equals(previous, entry.Value, StringComparison.Ordinal));
                    sandboxEnvironment = validated;
                }
            }

            if (kautuka.TryGetProperty("documentIngestion", out JsonElement documentIngestion)
                && documentIngestion.ValueKind == JsonValueKind.Object)
            {
                documentIngestionEnabled = documentIngestion.GetBoolProperty("enabled", documentIngestionEnabled);
                documentIngestionInternalParserConnectorId = documentIngestion.GetStringProperty("internalParserConnectorId", documentIngestionInternalParserConnectorId);
                documentIngestionInternalParserToolName = documentIngestion.GetStringProperty("internalParserToolName", documentIngestionInternalParserToolName);
                documentIngestionParserTimeoutSeconds = Math.Max(1, documentIngestion.GetIntProperty("parserTimeoutSeconds", documentIngestionParserTimeoutSeconds));
                documentIngestionParseRequiredExtensions = documentIngestion.GetStringProperty("parseRequiredExtensions", documentIngestionParseRequiredExtensions);
                documentIngestionPdfImageFallbackEnabled = documentIngestion.GetBoolProperty("pdfImageFallbackEnabled", documentIngestionPdfImageFallbackEnabled);
                documentIngestionVisionRouteAllowed = documentIngestion.GetBoolProperty("visionRouteAllowed", documentIngestionVisionRouteAllowed);
            }
        }

        bool updatePolicyChanged = !string.Equals(releaseChannel, state.SystemSettings.ReleaseChannel, StringComparison.Ordinal);
        if (body.TryGetProperty("system", out JsonElement suppliedSystem)
            && suppliedSystem.ValueKind == JsonValueKind.Object
            && suppliedSystem.TryGetProperty("updates", out JsonElement suppliedUpdates)
            && suppliedUpdates.ValueKind == JsonValueKind.Object
            && suppliedUpdates.TryGetProperty("releaseChannel", out _))
        {
            string effectiveChannel = await GetEffectiveReleaseChannelAsync(cancellationToken).ConfigureAwait(false);
            updatePolicyChanged |= !string.Equals(releaseChannel, effectiveChannel, StringComparison.Ordinal);
        }
        if (updatePolicyChanged)
        {
            UpdateStatusResponse policyResponse = await updateServiceGrpcService.SetUpdatePolicyAsync(
                new UpdatePolicyRequest { ReleaseChannel = releaseChannel },
                cancellationToken).ConfigureAwait(false);

            if (!policyResponse.Ok)
            {
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(policyResponse.LastError)
                    ? policyResponse.Message
                    : policyResponse.LastError);
            }
        }

        var newSettings = new GatewaySystemSettings
        {
            AuthenticationBrokerOrigin = state.SystemSettings.AuthenticationBrokerOrigin,
            AuthenticationBrokerGoogleClientId = state.SystemSettings.AuthenticationBrokerGoogleClientId,
            AuthenticationBrokerMicrosoftClientId = state.SystemSettings.AuthenticationBrokerMicrosoftClientId,
            LogLevel = logLevel,
            ReleaseChannel = releaseChannel,
            Locale = locale,
            TimeZone = timeZone,
            CaptureMessageContent = captureMessageContent,
            WorkspaceBaseRoot = WorkspaceHostRootPolicy.ResolveWorkspaceBaseRoot(configuration, configuredBaseRoot: null),
            SandboxImage = sandboxImage,
            SandboxDefaultCpus = sandboxCpus,
            SandboxDefaultMemory = sandboxMemory,
            SandboxDefaultTimeout = sandboxTimeout,
            DocumentIngestionEnabled = documentIngestionEnabled,
            DocumentIngestionInternalParserConnectorId = documentIngestionInternalParserConnectorId,
            DocumentIngestionInternalParserToolName = documentIngestionInternalParserToolName,
            DocumentIngestionParserTimeoutSeconds = documentIngestionParserTimeoutSeconds,
            DocumentIngestionParseRequiredExtensions = documentIngestionParseRequiredExtensions,
            DocumentIngestionPdfImageFallbackEnabled = documentIngestionPdfImageFallbackEnabled,
            DocumentIngestionVisionRouteAllowed = documentIngestionVisionRouteAllowed,
            ModelTimeoutSeconds = modelTimeoutSeconds,
            MaxRunDurationSeconds = maxRunDurationSeconds,
            HitlExpirySeconds = hitlExpirySeconds,
            HitlExpiryAction = hitlExpiryAction,
            AllowMultipleToolCalls = allowMultipleToolCalls,
            AllowConcurrentInvocation = allowConcurrentInvocation,
            MaxParallelTools = maxParallelTools,
            MalformedToolCallRetries = malformedToolCallRetries,
        };

        state.PersistRawSettingsAuthoritatively(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["system.log_level"] = logLevel,
            ["system.locale"] = locale,
            ["system.time_zone"] = timeZone,
            ["updates.release_channel"] = releaseChannel,
            ["system.observability.capture_message_content"] = captureMessageContent ? "true" : "false",
            ["infra.sandbox.image"] = sandboxImage ?? string.Empty,
            ["infra.sandbox.default_cpus"] = sandboxCpus.ToString(CultureInfo.InvariantCulture),
            ["infra.sandbox.default_memory"] = sandboxMemory ?? string.Empty,
            ["infra.sandbox.default_timeout"] = sandboxTimeout.ToString(CultureInfo.InvariantCulture),
            ["document_ingestion.enabled"] = documentIngestionEnabled ? "true" : "false",
            ["document_ingestion.internal_parser_connector_id"] = documentIngestionInternalParserConnectorId,
            ["document_ingestion.internal_parser_tool_name"] = documentIngestionInternalParserToolName,
            ["document_ingestion.parser_timeout_seconds"] = documentIngestionParserTimeoutSeconds.ToString(CultureInfo.InvariantCulture),
            ["document_ingestion.parse_required_extensions"] = documentIngestionParseRequiredExtensions,
            ["document_ingestion.pdf_image_fallback_enabled"] = documentIngestionPdfImageFallbackEnabled ? "true" : "false",
            ["document_ingestion.vision_route_allowed"] = documentIngestionVisionRouteAllowed ? "true" : "false",
            ["runtime.model_timeout_seconds"] = modelTimeoutSeconds.ToString(CultureInfo.InvariantCulture),
            ["runtime.max_run_duration_seconds"] = maxRunDurationSeconds.ToString(CultureInfo.InvariantCulture),
            ["runtime.hitl_expiry_seconds"] = hitlExpirySeconds.ToString(CultureInfo.InvariantCulture),
            ["runtime.hitl_expiry_action"] = hitlExpiryAction,
            ["runtime.allow_multiple_tool_calls"] = allowMultipleToolCalls ? "true" : "false",
            ["runtime.allow_concurrent_invocation"] = allowConcurrentInvocation ? "true" : "false",
            ["runtime.max_parallel_tools"] = maxParallelTools.ToString(CultureInfo.InvariantCulture),
            [RuntimeSettingKeys.MalformedToolCallRetries] = malformedToolCallRetries.ToString(CultureInfo.InvariantCulture),
        }, sandboxEnvironmentChanged ? new Dictionary<string, string>
        {
            ["infra.sandbox.container_env_json"] = JsonSerializer.Serialize(new Dictionary<string, string>(sandboxEnvironment), KautukaJsonContext.Default.DictionaryStringString),
        } : null);

        if (sandboxEnvironmentChanged)
        {
            state.SandboxEnvironmentNotices.Clear();
            state.SandboxEnvironmentNotices.AddRange(sandboxEnvironment.Select(pair => ConnectorEnvironmentKeyPolicy.SandboxSettingError(pair.Key, pair.Value)).OfType<string>());
        }
        state.SystemSettings = newSettings;
        logLevelSwitch.SetLevel(KautukaLogLevelSwitch.Parse(logLevel, LogLevel.Debug));
        await desiredStatePublisher.TryPublishCurrentAsync("system-settings-save", cancellationToken).ConfigureAwait(false);
    }

    public void SaveProviderPathPolicySettings(JsonElement body)
    {
        state.PersistRawSettingsAuthoritatively(BuildProviderPathPolicyRawSettings(body));
    }

    public GatewaySystemSettingsResponse GetPayload() => new(
        new GatewaySystemSettingsPayload(
            state.SystemSettings.LogLevel,
            new GatewayObservabilitySettingsPayload(
                state.SystemSettings.CaptureMessageContent),
            new GatewayUpdateSettingsPayload(
                state.SystemSettings.ReleaseChannel),
            new GatewayRuntimeGroundingSettingsPayload(
                state.SystemSettings.Locale,
                state.SystemSettings.TimeZone),
            new GatewayRuntimeLimitsSettingsPayload(
                state.SystemSettings.ModelTimeoutSeconds,
                state.SystemSettings.MaxRunDurationSeconds,
                state.SystemSettings.HitlExpirySeconds,
                state.SystemSettings.HitlExpiryAction,
                state.SystemSettings.AllowMultipleToolCalls,
                state.SystemSettings.AllowConcurrentInvocation,
                state.SystemSettings.MaxParallelTools,
                state.SystemSettings.MalformedToolCallRetries)),
        new GatewayKautukaInfrastructureSettingsPayload(
            new GatewayWorkspaceSettingsPayload(state.SystemSettings.WorkspaceBaseRoot),
            new GatewaySandboxSettingsPayload(
                state.SystemSettings.SandboxImage,
                state.SystemSettings.SandboxDefaultCpus,
                state.SystemSettings.SandboxDefaultMemory,
                state.SystemSettings.SandboxDefaultTimeout, configurationProvider.GetCurrent().Kautuka.Sandbox.ContainerEnvironment, [.. state.SandboxEnvironmentNotices]),
            new GatewayDocumentIngestionSettingsPayload(
                state.SystemSettings.DocumentIngestionEnabled,
                state.SystemSettings.DocumentIngestionInternalParserConnectorId,
                state.SystemSettings.DocumentIngestionInternalParserToolName,
                state.SystemSettings.DocumentIngestionParserTimeoutSeconds,
                state.SystemSettings.DocumentIngestionParseRequiredExtensions,
                state.SystemSettings.DocumentIngestionPdfImageFallbackEnabled,
                state.SystemSettings.DocumentIngestionVisionRouteAllowed)));

    public async Task<GatewaySystemSettingsResponse> GetEffectiveSettingsAsync(CancellationToken cancellationToken = default)
    {
        GatewaySystemSettingsResponse payload = GetPayload();
        string effectiveChannel = await GetEffectiveReleaseChannelAsync(cancellationToken).ConfigureAwait(false);
        return payload with { System = payload.System with { Updates = new GatewayUpdateSettingsPayload(effectiveChannel) } };
    }

    public async Task<GatewayAdvancedSettingsResponse> GetEffectiveAdvancedSettingsAsync(CancellationToken cancellationToken = default)
    {
        GatewayAdvancedSettingsResponse payload = GetAdvancedSettingsPayload();
        string effectiveChannel = await GetEffectiveReleaseChannelAsync(cancellationToken).ConfigureAwait(false);
        return payload with { System = payload.System with { Updates = new GatewayUpdateSettingsPayload(effectiveChannel) } };
    }

    private async Task<string> GetEffectiveReleaseChannelAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            UpdateStatusResponse status = await updateServiceGrpcService.GetUpdateStatusAsync(
                new UpdateServicePingRequest { Message = "settings-update-channel" }, timeout.Token).ConfigureAwait(false);
            if (status.EffectiveReleaseChannel == "preview" || status.EffectiveReleaseChannel == "stable")
            {
                return status.EffectiveReleaseChannel;
            }
        }
        catch (RpcException) when (!cancellationToken.IsCancellationRequested)
        {
            // Preserve the last saved setting when UpdateService is temporarily unavailable.
        }
        catch (InvalidOperationException)
        {
            // The UpdateService client cannot initialize until its certificates are available.
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // A slow UpdateService should not block unrelated settings.
        }

        return state.SystemSettings.ReleaseChannel;
    }

    public GatewayAdvancedSettingsResponse GetAdvancedSettingsPayload()
    {
        GatewaySystemSettingsResponse payload = GetPayload();
        return new GatewayAdvancedSettingsResponse(
            payload.System,
            payload.Kautuka,
            GetPersonaDefinitions(),
            GetProviderPathPolicyPayload(),
            GetMemorySettingsPayload(),
            [.. providerTypeCatalog.ListCatalogEntries()
                .Select(static entry => new GatewayProviderCatalogItem(
                    entry.Type,
                    entry.FriendlyName,
                    entry.DefaultBaseUrl,
                    entry.DefaultHttpTimeoutSeconds,
                    entry.RequiresApiKey,
                    entry.RequiresBaseUrl,
                    entry.SupportsHttpTimeoutSeconds,
                    entry.IsBuiltIn,
                    entry.SeedVersion))], HelperSetupTemplates.Payload(this));
    }

    public async Task SaveAdvancedSettingsAsync(JsonElement body, CancellationToken cancellationToken = default)
    {
        JsonObject? normalizedPersonaDefinitions = null;
        Dictionary<string, string> rawSettings = new(StringComparer.Ordinal);
        if (body.TryGetProperty("helperSetup", out JsonElement setup))
        {
            JsonObject supplied = JsonNode.Parse(setup.GetRawText()) as JsonObject ?? throw new ArgumentException("Enter valid helper instructions.");
            rawSettings[HelperSetupTemplates.SettingKey] = HelperSetupTemplates.ValidatePayload(supplied);
        }

        if (body.TryGetProperty("personaDefinitions", out JsonElement personaDefinitions)
            && personaDefinitions.ValueKind is not JsonValueKind.Undefined and not JsonValueKind.Null)
        {
            normalizedPersonaDefinitions = NormalizePersonaDefinitionsPayload(personaDefinitions);
        }

        if (body.TryGetProperty("providerPathPolicy", out JsonElement providerPathPolicy)
            && providerPathPolicy.ValueKind == JsonValueKind.Object)
        {
            AppendRawSettings(rawSettings, BuildProviderPathPolicyRawSettings(providerPathPolicy));
        }

        bool hasMemory = body.TryGetProperty("memory", out JsonElement memory)
            && memory.ValueKind == JsonValueKind.Object;
        if (hasMemory) _ = BuildMemoryRawSettings(memory);

        if (body.TryGetProperty("providerTypeCatalog", out JsonElement providerTypeCatalogElement)
            && providerTypeCatalogElement.ValueKind == JsonValueKind.Array)
        {
            providerTypeCatalog.SaveCatalogEntries(BuildProviderCatalogEntries(providerTypeCatalogElement));
        }

        JsonObject? systemBody = CreateSystemSettingsBody(body);
        if (systemBody is not null)
        {
            await SaveAsync(
                JsonSerializer.SerializeToElement(systemBody, KautukaJsonContext.Default.JsonObject),
                cancellationToken).ConfigureAwait(false);
        }

        if (normalizedPersonaDefinitions is not null)
        {
            SaveRawJsonSetting(personaDefinitionsKey, normalizedPersonaDefinitions.ToJsonString());
        }

        if (hasMemory || rawSettings.Count > 0)
        {
            lock (state.SettingsWriteSyncRoot)
            {
                // Revalidate consent after asynchronous saves, against the current destination.
                if (hasMemory) AppendRawSettings(rawSettings, BuildMemoryRawSettings(memory));
                state.PersistRawSettingsAuthoritatively(rawSettings);
            }
            if (rawSettings.ContainsKey("memory.organization_embedding_generation"))
                documentIndex?.Invalidate();
        }
    }

    private List<Kautuka.Gateway.Infrastructure.AI.ProviderCatalogEntry> BuildProviderCatalogEntries(JsonElement providerTypeCatalogElement)
    {
        Dictionary<string, Kautuka.Gateway.Infrastructure.AI.ProviderCatalogEntry> currentEntries = providerTypeCatalog
            .ListCatalogEntries()
            .ToDictionary(static entry => entry.Type, StringComparer.OrdinalIgnoreCase);

        var updates = new List<Kautuka.Gateway.Infrastructure.AI.ProviderCatalogEntry>();
        foreach (JsonElement entryElement in providerTypeCatalogElement.EnumerateArray())
        {
            string type = entryElement.GetStringProperty("type", string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(type))
            {
                throw new ArgumentException("Provider catalog entry type is required.");
            }

            if (!currentEntries.TryGetValue(type, out Kautuka.Gateway.Infrastructure.AI.ProviderCatalogEntry? currentEntry))
            {
                throw new ArgumentException($"Unknown provider catalog entry '{type}'.");
            }

            if (!currentEntry.IsBuiltIn)
            {
                throw new ArgumentException($"Provider catalog entry '{type}' is not editable.");
            }

            string friendlyName = entryElement.GetStringProperty("friendlyName", currentEntry.FriendlyName).Trim();
            if (string.IsNullOrWhiteSpace(friendlyName))
            {
                throw new ArgumentException($"Provider catalog entry '{type}' must have a friendly name.");
            }

            string? defaultBaseUrl = entryElement.TryGetProperty("defaultBaseUrl", out JsonElement baseUrlElement)
                ? baseUrlElement.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
                    ? null
                    : string.IsNullOrWhiteSpace(baseUrlElement.GetString()) ? null : baseUrlElement.GetString()!.Trim()
                : currentEntry.DefaultBaseUrl;

            int? defaultHttpTimeoutSeconds = currentEntry.DefaultHttpTimeoutSeconds;
            if (entryElement.TryGetProperty("defaultHttpTimeoutSeconds", out JsonElement timeoutElement))
            {
                defaultHttpTimeoutSeconds = timeoutElement.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
                    ? null
                    : timeoutElement.GetInt32();
                if (defaultHttpTimeoutSeconds is <= 0)
                {
                    throw new ArgumentException($"Provider catalog entry '{type}' must have a positive default timeout when set.");
                }
            }

            updates.Add(currentEntry with
            {
                FriendlyName = friendlyName,
                DefaultBaseUrl = defaultBaseUrl,
                DefaultHttpTimeoutSeconds = defaultHttpTimeoutSeconds,
            });
        }

        return updates;
    }

    public GatewayProviderPathPolicySettingsResponse GetProviderPathPolicyPayload()
    {
        GatewayProviderPathPolicySettings settings = GatewayProviderPathPolicySettings.FromConfiguration(configurationProvider.GetCurrent());
        return new GatewayProviderPathPolicySettingsResponse(
            settings.ToolMinObservations,
            settings.ToolNativeDemotionThreshold,
            settings.StructuredJsonStrictPromotionThreshold,
            settings.StructuredJsonMinObservations,
            settings.VisionEnableThreshold,
            settings.ObservationDecayWindowDays,
            settings.ResponseCompatibilityEnabled);
    }

    // Serialized with model/provider edits so deleting and re-adding a destination cannot restore consent.
    public void RevokeDocumentConsent(string? modelId, string? providerId)
    {
        var settings = configurationProvider.GetMemorySettings();
        if (settings.EmbeddingModelId is not { } selected
            || (selected != modelId && (!state.Models.TryGetValue(selected, out var model) || model.ProviderId != providerId))) return;
        state.PersistRawSettingsAuthoritatively(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["memory.organization_embedding_profile"] = string.Empty,
            ["memory.organization_embedding_generation"] = Guid.NewGuid().ToString("N"),
        });
        documentIndex?.Invalidate();
    }

    public GatewayMemorySettingsResponse GetMemorySettingsPayload()
    {
        MemorySettings settings = configurationProvider.GetMemorySettings();
        var profile = MemorySearchModel.Resolve(state, settings);
        string status = (settings.EmbeddingsEnabled, profile) switch
        {
            (false, _) => "off",
            (true, null) => "unavailable",
            _ when profile.Key != settings.EmbeddingIndexKey => "building",
            _ => settings.EmbeddingStatus,
        };
        string? offer = DocumentOffer(profile, settings);
        string? destination = offer is not null && Uri.TryCreate(profile!.Provider.Settings["base_url"]?.ToString(), UriKind.Absolute, out var uri)
            ? uri.Authority : null;
        string documentStatus = offer is null || settings.OrganizationEmbeddingProfileKey != profile?.Key
            ? "off" : documentIndex?.Status ?? "unavailable";
        return new GatewayMemorySettingsResponse(
            settings.EmbeddingsEnabled,
            settings.FactPersistThreshold,
            settings.FactInjectThreshold,
            settings.MaxInjectedFacts,
            settings.InjectionTokenBudget,
            settings.CompactionImageTokens,
            settings.CompactionPdfPageTokens,
            settings.CompactionDefaultWindowTokens,
            settings.CompactionAutoTimeoutSeconds,
            settings.CompactionAutoRequestLimit,
            settings.CompactionRecentExchanges,
            settings.CompactionSummaryTokens,
            settings.SessionCompactionModelId, settings.NoteLength, settings.NoteCategories, settings.EmbeddingModelId,
            status, offer, destination, documentStatus);
    }

    private static string? DocumentOffer(MemorySearchModel? profile, MemorySettings settings)
        => profile is not null && OrganizationDocumentIndex.Supports(profile)
            ? MemoryClaimEvidence.Hash(profile.Key + "|" + settings.OrganizationEmbeddingGeneration)
            : null;

    private static string NormalizeReleaseChannel(string? candidate, string fallback)
        => string.Equals(candidate?.Trim(), "stable", StringComparison.OrdinalIgnoreCase)
            ? "stable"
            : string.Equals(candidate?.Trim(), "preview", StringComparison.OrdinalIgnoreCase)
                ? "preview"
                : fallback;

    private static string NormalizeHitlExpiryAction(string? candidate)
        => HitlExpiryActions.ToStorage(HitlExpiryActions.Parse(candidate));

    private static string ValidateLocale(string? candidate)
        => RegionalSettings.Culture(candidate)?.Name ?? throw new InvalidOperationException("Choose a supported language and region from the list.");

    private static string ValidateTimeZone(string? candidate)
        => RegionalSettings.Zone(candidate)?.Id ?? throw new InvalidOperationException("Choose a supported time zone from the list.");

    public GatewayPersonaDefinitionsResponse GetPersonaDefinitionsPayload()
        => new(GetPersonaDefinitions());

    public void SavePersonaDefinitions(JsonElement body)
    {
        JsonObject definitions = NormalizePersonaDefinitionsPayload(body);
        SaveRawJsonSetting(personaDefinitionsKey, definitions.ToJsonString());
    }

    public GatewayPersonaProfilesResponse GetPersonaProfilesPayload()
    {
        JsonObject profiles = new();
        foreach ((string agentId, GatewayAgent agent) in state.Agents)
        {
            profiles[agentId] = ResolveAgentPersonaProfile(agent.Persona);
        }

        return new(profiles);
    }

    public JsonObject GetAgentPersonaProfile(string agentId)
    {
        if (state.Agents.TryGetValue(agentId, out GatewayAgent? agent) && agent is not null)
        {
            return ResolveAgentPersonaProfile(agent.Persona);
        }

        return ResolveAgentPersonaProfile(null);
    }

    public JsonObject NormalizeAgentPersonaProfile(JsonObject? profile)
    {
        JsonObject definitions = GetPersonaDefinitions();
        return GatewayPersonaProfileMapper.NormalizeStoredProfile(profile, definitions);
    }

    public JsonObject ResolveAgentPersonaProfile(JsonObject? profile)
    {
        try
        {
            return NormalizeAgentPersonaProfile(profile);
        }
        catch (ArgumentException)
        {
            return GatewayPersonaProfileMapper.BuildDefaultProfile(GetPersonaDefinitions());
        }
    }

    public GatewayOrganizationSettingsResponse GetOrganizationPayload()
        => new(new GatewayOrganizationSettingsPayload(
            state.OrganizationSettings.Name,
            state.OrganizationSettings.Industry, state.SystemSettings.Locale, state.SystemSettings.TimeZone));

    public void SaveOrganization(JsonElement body)
    {
        string locale = body.TryGetProperty("locale", out JsonElement localeValue) ? ValidateLocale(localeValue.GetString()) : state.SystemSettings.Locale;
        string zone = body.TryGetProperty("timeZone", out JsonElement zoneValue) ? ValidateTimeZone(zoneValue.GetString()) : state.SystemSettings.TimeZone;
        if (body.TryGetProperty("locale", out _) || body.TryGetProperty("timeZone", out _))
        {
            JsonObject regional = new() { ["system"] = new JsonObject { ["runtimeGrounding"] = new JsonObject { ["locale"] = locale, ["timeZone"] = zone } } };
            using JsonDocument document = JsonDocument.Parse(regional.ToJsonString());
            Save(document.RootElement);
        }

        string? name = body.TryGetProperty("name", out JsonElement nameEl) && nameEl.ValueKind == JsonValueKind.String
            ? (string.IsNullOrWhiteSpace(nameEl.GetString()) ? null : nameEl.GetString()!.Trim())
            : state.OrganizationSettings.Name;
        string? industry = body.TryGetProperty("industry", out JsonElement industryEl) && industryEl.ValueKind == JsonValueKind.String
            ? (string.IsNullOrWhiteSpace(industryEl.GetString()) ? null : industryEl.GetString()!.Trim())
            : state.OrganizationSettings.Industry;

        state.PersistRawSettingsAuthoritatively(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["workspace.org.name"] = name ?? string.Empty,
            ["workspace.org.industry"] = industry ?? string.Empty,
        });

        state.OrganizationSettings = new GatewayOrganizationSettings { Name = name, Industry = industry };
    }

    private JsonObject GetPersonaDefinitions()
    {
        string? raw = LoadRawJsonSetting(personaDefinitionsKey);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return GatewayPersonaProfileMapper.CreateDefaultDefinitions();
        }

        try
        {
            JsonObject parsed = JsonNode.Parse(raw) as JsonObject ?? GatewayPersonaProfileMapper.CreateDefaultDefinitions();
            return GatewayPersonaProfileMapper.ValidateAndNormalizeDefinitions(parsed);
        }
        catch (JsonException)
        {
            return GatewayPersonaProfileMapper.CreateDefaultDefinitions();
        }
        catch (ArgumentException)
        {
            return GatewayPersonaProfileMapper.CreateDefaultDefinitions();
        }
    }

    public string? ReadSettingJson(string key)
        => LoadRawJsonSetting(key);

    public void WriteSettingJson(string key, string rawJson)
        => SaveRawJsonSetting(key, rawJson);

    private string? LoadRawJsonSetting(string key)
    {
        using var connection = new SqliteConnection(state.Database.ConnectionString);
        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = "SELECT value_json FROM system_settings WHERE key = $key";
        command.Parameters.AddWithValue("$key", key);

        object? value = command.ExecuteScalar();
        if (value is null or DBNull)
        {
            return null;
        }

        string raw = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        if (raw.Length >= 2 && raw[0] == '"' && raw[^1] == '"')
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(raw);
                return doc.RootElement.ValueKind == JsonValueKind.String
                    ? doc.RootElement.GetString()
                    : raw[1..^1];
            }
            catch (JsonException)
            {
                return raw[1..^1];
            }
        }

        return raw;
    }

    private static void AppendRawSettings(Dictionary<string, string> target, IReadOnlyDictionary<string, string> source)
    {
        foreach ((string key, string value) in source)
        {
            target[key] = value;
        }
    }

    private static Dictionary<string, string> BuildProviderPathPolicyRawSettings(JsonElement body)
    {
        var defaults = new GatewayProviderPathPolicySettings();

        int toolMinObservations = body.GetIntProperty(
            "toolMinObservations",
            body.GetIntProperty("tool_min_observations", defaults.ToolMinObservations));
        double toolNativeDemotion = body.GetDoubleProperty(
            "toolNativeDemotionThreshold",
            body.GetDoubleProperty("tool_native_demotion_threshold", defaults.ToolNativeDemotionThreshold));
        double structuredJsonPromotion = body.GetDoubleProperty(
            "structuredJsonStrictPromotionThreshold",
            body.GetDoubleProperty("structured_json_strict_promotion_threshold", defaults.StructuredJsonStrictPromotionThreshold));
        int structuredJsonMinObs = body.GetIntProperty(
            "structuredJsonMinObservations",
            body.GetIntProperty("structured_json_min_observations", defaults.StructuredJsonMinObservations));
        double visionEnable = body.GetDoubleProperty(
            "visionEnableThreshold",
            body.GetDoubleProperty("vision_enable_threshold", defaults.VisionEnableThreshold));
        int observationDecayDays = body.GetIntProperty(
            "observationDecayWindowDays",
            body.GetIntProperty("observation_decay_window_days", defaults.ObservationDecayWindowDays));
        bool responseCompatibilityEnabled = body.GetBoolProperty(
            "responseCompatibilityEnabled",
            body.GetBoolProperty("response_compatibility_enabled", defaults.ResponseCompatibilityEnabled));

        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["provider_path.tool_min_observations"] = toolMinObservations.ToString(CultureInfo.InvariantCulture),
            ["provider_path.tool_native_demotion_threshold"] = toolNativeDemotion.ToString(CultureInfo.InvariantCulture),
            ["provider_path.structured_json_strict_promotion_threshold"] = structuredJsonPromotion.ToString(CultureInfo.InvariantCulture),
            ["provider_path.structured_json_min_observations"] = structuredJsonMinObs.ToString(CultureInfo.InvariantCulture),
            ["provider_path.vision_enable_threshold"] = visionEnable.ToString(CultureInfo.InvariantCulture),
            ["provider_path.observation_decay_window_days"] = observationDecayDays.ToString(CultureInfo.InvariantCulture),
            ["provider_path.fallback_mode_enabled"] = responseCompatibilityEnabled ? "true" : "false",
        };
    }

    private Dictionary<string, string> BuildMemoryRawSettings(JsonElement body)
    {
        var defaults = configurationProvider.GetMemorySettings();

        bool embeddingsEnabled = body.GetBoolProperty(
            "embeddingsEnabled",
            body.GetBoolProperty("embeddings_enabled", defaults.EmbeddingsEnabled));
        double persistThreshold = body.GetDoubleProperty(
            "factPersistThreshold",
            body.GetDoubleProperty("fact_persist_threshold", defaults.FactPersistThreshold));
        double injectThreshold = body.GetDoubleProperty(
            "factInjectThreshold",
            body.GetDoubleProperty("fact_inject_threshold", defaults.FactInjectThreshold));
        int maxInjectedFacts = body.GetIntProperty(
            "maxInjectedFacts",
            body.GetIntProperty("max_injected_facts", defaults.MaxInjectedFacts));
        int injectionTokenBudget = body.GetIntProperty(
            "injectionTokenBudget",
            body.GetIntProperty("injection_token_budget", defaults.InjectionTokenBudget));
        string sessionCompactionModelId = body.GetStringProperty(
            "sessionCompactionModelId",
            body.GetStringProperty("session_compaction_model_id", defaults.SessionCompactionModelId ?? string.Empty));

        var result = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["memory.embeddings_enabled"] = embeddingsEnabled ? "true" : "false",
            ["memory.fact_persist_threshold"] = persistThreshold.ToString(CultureInfo.InvariantCulture),
            ["memory.fact_inject_threshold"] = injectThreshold.ToString(CultureInfo.InvariantCulture),
            ["memory.max_injected_facts"] = maxInjectedFacts.ToString(CultureInfo.InvariantCulture),
            ["memory.injection_token_budget"] = injectionTokenBudget.ToString(CultureInfo.InvariantCulture),
            ["memory.session_compaction_model_id"] = sessionCompactionModelId.Trim(),
        };
        if (body.TryGetProperty("embeddingModelId", out var selection))
        {
            string selected = selection.ValueKind == JsonValueKind.String ? selection.GetString()!.Trim() : string.Empty;
            if (embeddingsEnabled && !state.Models.ContainsKey(selected))
                throw new ArgumentException("Choose a memory search model first.");
            result["memory.embedding_model_id"] = selected;
            if (selected != defaults.EmbeddingModelId || embeddingsEnabled != defaults.EmbeddingsEnabled)
            {
                result["memory.embedding_status"] = "building";
                result["memory.embedding_index_key"] = string.Empty;
                result["memory.embedding_cutoff"] = "2";
            }
        }
        bool changed = !embeddingsEnabled || result.ContainsKey("memory.embedding_index_key");
        if (body.TryGetProperty("organizationEmbeddingConsent", out var consent))
        {
            var profile = MemorySearchModel.Resolve(state, defaults);
            if (consent.ValueKind != JsonValueKind.Null && (changed || consent.ValueKind != JsonValueKind.String
                || string.IsNullOrEmpty(consent.GetString()) || DocumentOffer(profile, defaults) != consent.GetString()))
                throw new ArgumentException("The search model changed. Reload settings and review the destination before sharing policy documents.");
            result["memory.organization_embedding_profile"] = consent.ValueKind == JsonValueKind.Null ? string.Empty : profile!.Key;
        }
        else if (changed && defaults.OrganizationEmbeddingProfileKey is not null)
        {
            result["memory.organization_embedding_profile"] = string.Empty;
        }
        if (result.ContainsKey("memory.organization_embedding_profile") || result.ContainsKey("memory.embedding_index_key"))
            result["memory.organization_embedding_generation"] = Guid.NewGuid().ToString("N");

        if (body.TryGetProperty("compactionImageTokens", out JsonElement compactionImageTokens))
        {
            if (compactionImageTokens.ValueKind != JsonValueKind.Number || !compactionImageTokens.TryGetInt32(out int value) || value <= 0)
                throw new ArgumentException("compactionImageTokens must be a positive whole number.");
            result["memory.compaction_image_tokens"] = value.ToString(CultureInfo.InvariantCulture);
        }
        if (body.TryGetProperty("compactionPdfPageTokens", out JsonElement compactionPdfPageTokens))
        {
            if (compactionPdfPageTokens.ValueKind != JsonValueKind.Number || !compactionPdfPageTokens.TryGetInt32(out int value) || value <= 0)
                throw new ArgumentException("compactionPdfPageTokens must be a positive whole number.");
            result["memory.compaction_pdf_page_tokens"] = value.ToString(CultureInfo.InvariantCulture);
        }
        if (body.TryGetProperty("compactionDefaultWindowTokens", out JsonElement compactionDefaultWindowTokens))
        {
            if (compactionDefaultWindowTokens.ValueKind != JsonValueKind.Number || !compactionDefaultWindowTokens.TryGetInt32(out int value) || value <= 0)
                throw new ArgumentException("compactionDefaultWindowTokens must be a positive whole number.");
            result["memory.compaction_default_window_tokens"] = value.ToString(CultureInfo.InvariantCulture);
        }
        if (body.TryGetProperty("compactionAutoTimeoutSeconds", out JsonElement compactionAutoTimeoutSeconds))
        {
            if (compactionAutoTimeoutSeconds.ValueKind != JsonValueKind.Number || !compactionAutoTimeoutSeconds.TryGetInt32(out int value) || value is < 1 or > 600)
                throw new ArgumentException("Automatic compaction timeout (seconds) must be between 1 and 600.");
            result["memory.compaction_auto_timeout_seconds"] = value.ToString(CultureInfo.InvariantCulture);
        }
        if (body.TryGetProperty("compactionAutoRequestLimit", out JsonElement compactionAutoRequestLimit))
        {
            if (compactionAutoRequestLimit.ValueKind != JsonValueKind.Number || !compactionAutoRequestLimit.TryGetInt32(out int value) || value is < 1 or > 32)
                throw new ArgumentException("Maximum automatic summary requests must be between 1 and 32.");
            result["memory.compaction_auto_request_limit"] = value.ToString(CultureInfo.InvariantCulture);
        }
        if (body.TryGetProperty("compactionRecentExchanges", out JsonElement compactionRecentExchanges))
        {
            if (compactionRecentExchanges.ValueKind != JsonValueKind.Number || !compactionRecentExchanges.TryGetInt32(out int value) || value <= 0) throw new ArgumentException("Recent exchanges to keep must be a positive whole number.");
            result["memory.compaction_recent_exchanges"] = value.ToString(CultureInfo.InvariantCulture);
        }
        if (body.TryGetProperty("compactionSummaryTokens", out JsonElement compactionSummaryTokens))
        {
            if (compactionSummaryTokens.ValueKind != JsonValueKind.Number || !compactionSummaryTokens.TryGetInt32(out int value) || value <= 0) throw new ArgumentException("Maximum summary tokens must be a positive whole number.");
            result["memory.compaction_summary_tokens"] = value.ToString(CultureInfo.InvariantCulture);
        }
        if (body.TryGetProperty("noteLength", out JsonElement noteLength))
        {
            if (noteLength.ValueKind != JsonValueKind.Number || !noteLength.TryGetInt32(out int length) || length <= 0) throw new ArgumentException("Enter a positive length for each note.");
            result["memory.note_length"] = length.ToString(CultureInfo.InvariantCulture);
        }
        if (body.TryGetProperty("noteCategories", out JsonElement noteCategories))
        {
            if (noteCategories.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(noteCategories.GetString())) throw new ArgumentException("Enter at least one note category.");
            result["memory.note_categories"] = noteCategories.GetString()!;
        }
        return result;
    }

    private static JsonObject? CreateSystemSettingsBody(JsonElement body)
    {
        JsonObject payload = new();

        if (body.TryGetProperty("system", out JsonElement system) && system.ValueKind == JsonValueKind.Object)
        {
            payload["system"] = JsonNode.Parse(system.GetRawText());
        }

        if (body.TryGetProperty("kautuka", out JsonElement kautuka) && kautuka.ValueKind == JsonValueKind.Object)
        {
            payload["kautuka"] = JsonNode.Parse(kautuka.GetRawText());
        }

        return payload.Count > 0 ? payload : null;
    }

    private static JsonObject NormalizePersonaDefinitionsPayload(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("Persona definitions payload must be a JSON object.", nameof(body));
        }

        return GatewayPersonaProfileMapper.ValidateAndNormalizeDefinitions(
            JsonObject.Create(body) ?? GatewayPersonaProfileMapper.CreateDefaultDefinitions());
    }

    private void SaveRawJsonSetting(string key, string rawJson)
    {
        using var connection = new SqliteConnection(state.Database.ConnectionString);
        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText =
            "INSERT INTO system_settings (key, value_json, updated_at) VALUES ($key, $valueJson, $updatedAt) ON CONFLICT(key) DO UPDATE SET value_json = excluded.value_json, updated_at = excluded.updated_at";
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$valueJson", rawJson);
        command.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
        _ = command.ExecuteNonQuery();
    }

}
