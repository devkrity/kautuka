using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Assets;
using Kautuka.Gateway.Domain.Connectors;
using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Sandbox;
using Kautuka.Gateway.Domain.Skills;

namespace Kautuka.Gateway.Domain.Stores;

internal sealed partial class GatewayCatalogStore : IGatewayCatalogStore
{
    private readonly ConnectorAuthCatalog? authCatalog;
    private readonly GatewayState state;
    private readonly IAgentDefinitionStore agentDefinitionStore;
    private readonly ITopologyConfigurationWriter topologyWriter;
    private readonly IWorkspaceRuntimeTool workspaceTool;
    private readonly ISkillPackageService skillPackageService;
    private readonly IWorkspaceDesiredStatePublisher desiredStatePublisher;
    private readonly IGatewayContinuationStore continuationStore;
    private readonly IConversationAssetStore assetStore;
    private readonly IGatewaySettingsStore? settingsStore;
    private readonly IProviderTypeCatalog? providerTypeCatalog;
    private readonly IRuntimeEventLifecycle? runtimeEventLifecycle;
    private readonly RemoteMcpCredentialRevisionTracker? remoteRevisions;
    private readonly IConnectorUserEnablement? connectorEnablement;

    public GatewayCatalogStore(
        GatewayState state,
        IAgentDefinitionStore agentDefinitionStore,
        ITopologyConfigurationWriter topologyWriter,
        IWorkspaceRuntimeTool workspaceTool,
        ISkillPackageService skillPackageService,
        IWorkspaceDesiredStatePublisher desiredStatePublisher,
        IGatewayContinuationStore continuationStore,
        IConversationAssetStore assetStore)
        : this(
            state,
            agentDefinitionStore,
            topologyWriter,
            workspaceTool,
            skillPackageService,
            desiredStatePublisher,
            continuationStore,
            assetStore,
            null,
            null,
            null)
    {
    }

    public GatewayCatalogStore(
        GatewayState state,
        IAgentDefinitionStore agentDefinitionStore,
        ITopologyConfigurationWriter topologyWriter,
        IWorkspaceRuntimeTool workspaceTool,
        ISkillPackageService skillPackageService,
        IWorkspaceDesiredStatePublisher desiredStatePublisher,
        IGatewayContinuationStore continuationStore,
        IConversationAssetStore assetStore,
        IGatewaySettingsStore? settingsStore,
        IProviderTypeCatalog? providerTypeCatalog = null,
        IRuntimeEventLifecycle? runtimeEventLifecycle = null,
        RemoteMcpCredentialRevisionTracker? remoteRevisions = null,
        IConnectorUserEnablement? connectorEnablement = null, ConnectorAuthCatalog? authCatalog = null)
    {
        this.authCatalog = authCatalog;
        this.state = state;
        this.agentDefinitionStore = agentDefinitionStore;
        this.topologyWriter = topologyWriter;
        this.workspaceTool = workspaceTool;
        this.skillPackageService = skillPackageService;
        this.desiredStatePublisher = desiredStatePublisher;
        this.continuationStore = continuationStore;
        this.assetStore = assetStore;
        this.settingsStore = settingsStore;
        this.providerTypeCatalog = providerTypeCatalog;
        this.runtimeEventLifecycle = runtimeEventLifecycle;
        this.remoteRevisions = remoteRevisions;
        this.connectorEnablement = connectorEnablement;
    }

    public bool TryGetProvider(string id, out GatewayProvider? provider) =>
        state.Providers.TryGetValue(id, out provider);

    public IReadOnlyList<string> StartupDriftNotes => state.StartupDriftNotes;

    public IReadOnlyList<string> GetAgentOwnerNotices(string agentId) =>
        state.AgentOwnerNotices.TryGetValue(agentId, out IReadOnlyList<string>? notices)
            ? [.. notices.Select(notice => notice.Replace("your agent's files", "the agent's files", StringComparison.Ordinal))] : [];

    public IReadOnlyList<GatewayProvider> ListProviders() =>
        [.. state.Providers.Values];

    public GatewayProvider SaveProvider(JsonElement body)
    {
        string id = body.GetStringProperty("id", "").Trim();
        string type = ProviderTypeCatalogSettings.NormalizeType(body.GetStringProperty("type", ""));
        if (string.IsNullOrWhiteSpace(id))
        {
            id = $"provider-{Guid.NewGuid():N}";
        }

        JsonObject settings = body.GetObjectProperty("settings");
        bool isExistingProvider = state.Providers.TryGetValue(id, out GatewayProvider? existingProvider) && existingProvider is not null;
        if (!isExistingProvider)
        {
            settings = ProviderTypeCatalogSettings.ApplyCreateDefaults(settings, type, providerTypeCatalog);
        }

        settings.Remove("api_key");

        if (providerTypeCatalog is not null
            && !ProviderTypeCatalogSettings.TryValidate(settings, type, providerTypeCatalog, out string validationError))
        {
            throw new ProviderConfigurationException(validationError);
        }

        lock (state.SettingsWriteSyncRoot)
        {
            if (state.Providers.TryGetValue(id, out existingProvider) && (existingProvider.Type != type
                || existingProvider.Settings["base_url"]?.ToString() != settings["base_url"]?.ToString()))
                settingsStore?.RevokeDocumentConsent(null, id);
            topologyWriter.SaveProvider(new ProviderDefinition
            {
                Id = id,
                Type = type,
                Settings = ToSettingsDictionary(settings),
            });

            var provider = new GatewayProvider(id, id, type, settings, Timestamp());
            state.Providers[id] = provider;
            return provider;
        }
    }

    public bool DeleteProvider(string id)
    {
        lock (state.SettingsWriteSyncRoot)
        {
            settingsStore?.RevokeDocumentConsent(null, id);
            topologyWriter.DeleteProvider(id);
            bool removed = state.Providers.TryRemove(id, out _);
            return removed;
        }
    }

    public bool TryGetModel(string id, out GatewayModel? model) =>
        state.Models.TryGetValue(id, out model);

    public IReadOnlyList<GatewayModel> ListModels() =>
        [.. state.Models.Values];

    public GatewayModel SaveModel(JsonElement body)
    {
        string id = body.GetStringProperty("id", "").Trim();
        if (string.IsNullOrWhiteSpace(id))
        {
            id = $"model-{Guid.NewGuid():N}";
        }

        string providerId = body.GetStringProperty("providerId", "");
        string modelName = body.GetStringProperty("modelName", "");
        JsonObject settings = body.GetObjectProperty("settings");
        GatewayModelCapabilities? capabilities = TryReadModelCapabilities(body)
            ?? (state.Models.TryGetValue(id, out GatewayModel? existing)
                ? existing?.Capabilities
                : null);

        lock (state.SettingsWriteSyncRoot)
        {
            if (state.Models.TryGetValue(id, out var previous) && (previous.ModelName != modelName || previous.ProviderId != providerId))
                settingsStore?.RevokeDocumentConsent(id, null);
            topologyWriter.SaveModel(new ModelDefinition
            {
                Id = id,
                ProviderId = providerId,
                ModelName = modelName,
                Settings = ToSettingsDictionary(settings),
                Capabilities = capabilities,
            });

            var model = new GatewayModel(id, providerId, modelName, settings, capabilities, Timestamp());
            state.Models[id] = model;
            return model;
        }
    }

    public void UpdateModelCapabilities(string modelId, GatewayModelCapabilities capabilities)
    {
        if (state.Models.TryGetValue(modelId, out GatewayModel? model) && model is not null)
        {
            topologyWriter.SaveModel(new ModelDefinition
            {
                Id = model.Id,
                ProviderId = model.ProviderId,
                ModelName = model.ModelName,
                Settings = ToSettingsDictionary(model.Settings),
                Capabilities = capabilities,
            });
            state.Models[modelId] = model with { Capabilities = capabilities };
        }
    }

    public bool DeleteModel(string id)
    {
        lock (state.SettingsWriteSyncRoot)
        {
            settingsStore?.RevokeDocumentConsent(id, null);
            topologyWriter.DeleteModel(id);
            bool removed = state.Models.TryRemove(id, out _);
            return removed;
        }
    }

    private void RebuildAgentWorkspacesForAllUsers(string agentId)
    {
        workspaceTool.RebuildAgentWorkspace(agentId);
    }

    private Task<WorkspaceRuntimeContext> RebuildAgentWorkspacesForAllUsersAsync(string agentId, CancellationToken cancellationToken = default)
        => workspaceTool.RebuildAgentWorkspaceAsync(agentId, cancellationToken: cancellationToken);

    private void DeleteAgentWorkspacesForAllUsers(string agentId)
    {
        workspaceTool.DeleteAgentWorkspace(agentId);
    }

    private Task<bool> DeleteAgentWorkspacesForAllUsersAsync(string agentId, CancellationToken cancellationToken = default)
        => workspaceTool.DeleteAgentWorkspaceAsync(agentId, cancellationToken);

}
