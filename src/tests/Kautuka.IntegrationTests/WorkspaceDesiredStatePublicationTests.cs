using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

using Grpc.Core;

using Kautuka.CredentialsHost.Database;
using Kautuka.CredentialsHost.Security;
using Kautuka.Gateway.Domain.Assets;
using Kautuka.Gateway.Domain.Auth;
using Kautuka.Gateway.Domain.Connectors;
using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Memory;
using Kautuka.Gateway.Domain.Sandbox;
using Kautuka.Gateway.Domain.Skills;
using Kautuka.Gateway.Domain.Stores;
using Kautuka.Gateway.Endpoints.Connectors;
using Kautuka.Gateway.Infrastructure.Updates;
using Kautuka.Hosting.Hosting;
using Kautuka.Telemetry.Telemetry;
using Kautuka.UpdateService.Protos;

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kautuka.IntegrationTests;

[Collection(ProcessEnvironmentTestGroup.Name)]
public sealed class WorkspaceDesiredStatePublicationTests
{
    [Fact]
    public void ResolveDesiredStateAppliesManagerProxyDefaultsToContainerConnectors()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();

        PlatformConfiguration platformConfiguration = CreatePlatformConfiguration(
            mcpServers:
            [
                new McpServerDefinition
                {
                    Id = "filesystem",
                    Name = "Filesystem",
                    Transport = McpTransport.Container,
                    ContainerImage = "quay.io/fedora/fedora-minimal:44",
                    ContainerCommand = "npx",
                    ContainerArgs = ["-y", "@modelcontextprotocol/server-filesystem"],
                    Enabled = true,
                    Scope = GatewayOwnershipScopes.System,
                },
            ]);

        var resolver = new WorkspaceRuntimeContextResolver(
            new StaticPlatformConfigurationProvider(platformConfiguration),
            configuration,
            database);

        WorkspaceDesiredStatePayload payload = resolver.ResolveDesiredState();
        WorkspaceMcpContainerConnectorPayload connector = Assert.Single(payload.ContainerConnectors, item =>
            string.Equals(item.ServerId, "filesystem", StringComparison.Ordinal));
        Assert.Equal(GatewayOwnershipScopes.System, connector.CatalogScope);

        Dictionary<string, string> environment = connector.Environment.ToDictionary(static pair => pair.Key, static pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("http://kautuka-pkgs-proxy:20101/npm/", environment["NPM_CONFIG_REGISTRY"]);
        Assert.Equal("http://kautuka-pkgs-proxy:20101/pypi/simple/", environment["UV_INDEX_URL"]);
        Assert.Equal("http://kautuka-pkgs-proxy:20101/pypi/simple/", environment["UV_DEFAULT_INDEX"]);
        Assert.Equal("http://kautuka-pkgs-proxy:20101/pypi/simple/", environment["PIP_INDEX_URL"]);
        Assert.Equal("kautuka-pkgs-proxy", environment["PIP_TRUSTED_HOST"]);
        Assert.False(environment.ContainsKey("PIP_EXTRA_INDEX_URL"));
        Assert.False(environment.ContainsKey("UV_EXTRA_INDEX_URL"));
        Assert.False(environment.ContainsKey("UV_INDEX"));
        Assert.False(environment.ContainsKey("UV_PYTHON_PREFERENCE"));
        Assert.False(environment.ContainsKey("UV_SYSTEM_PYTHON"));
    }

    [Fact]
    public void ResolveDesiredStateRefusesUpstreamProxyMode()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(
            temp.SqlitePath,
            additionalSettings: new Dictionary<string, string?>
            {
                ["ManagerProxy:Mode"] = "upstream",
            });
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();

        var resolver = new WorkspaceRuntimeContextResolver(
            new StaticPlatformConfigurationProvider(CreatePlatformConfiguration()),
            configuration,
            database);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => resolver.ResolveAgentWorkspace("kautuka"));
        Assert.Contains("Mode=upstream", ex.Message, StringComparison.Ordinal);
        Assert.Contains("public-registry fallback", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveDesiredStateRefusesPublicPackageIndexes()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(
            temp.SqlitePath,
            additionalSettings: new Dictionary<string, string?>
            {
                ["ManagerProxy:NpmRegistryUrl"] = "https://registry.npmjs.org/",
            });
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();

        var resolver = new WorkspaceRuntimeContextResolver(
            new StaticPlatformConfigurationProvider(CreatePlatformConfiguration()),
            configuration,
            database);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => resolver.ResolveAgentWorkspace("kautuka"));
        Assert.Contains("registry.npmjs.org", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveDesiredStateStripsPipExtraIndexUrl()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();

        PlatformConfiguration platformConfiguration = CreatePlatformConfiguration(
            sandboxEnvironment: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["PIP_EXTRA_INDEX_URL"] = "https://pypi.org/simple",
                ["UV_EXTRA_INDEX_URL"] = "https://pypi.org/simple",
                ["UV_INDEX"] = "https://pypi.org/simple",
            });

        var resolver = new WorkspaceRuntimeContextResolver(
            new StaticPlatformConfigurationProvider(platformConfiguration),
            configuration,
            database);

        WorkspaceRuntimeContext workspace = resolver.ResolveAgentWorkspace("kautuka");
        Assert.False(workspace.ContainerEnvironment.ContainsKey("PIP_EXTRA_INDEX_URL"));
        Assert.False(workspace.ContainerEnvironment.ContainsKey("UV_EXTRA_INDEX_URL"));
        Assert.False(workspace.ContainerEnvironment.ContainsKey("UV_INDEX"));
        Assert.Equal("http://kautuka-pkgs-proxy:20101/pypi/simple/", workspace.ContainerEnvironment["PIP_INDEX_URL"]);
    }

    [Fact]
    public void ResolveDesiredStateUsesGatewayProxySettingsForAgentSandboxes()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(
            temp.SqlitePath,
            additionalSettings: new Dictionary<string, string?>
            {
                ["ManagerProxy:NpmRegistryUrl"] = "https://gateway.example.invalid/npm/",
                ["ManagerProxy:UvIndexUrl"] = "https://gateway.example.invalid/uv/simple",
                ["ManagerProxy:PipIndexUrl"] = "https://gateway.example.invalid/pip/simple",
            });
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();

        PlatformConfiguration platformConfiguration = CreatePlatformConfiguration(
            sandboxEnvironment: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["NPM_CONFIG_REGISTRY"] = "https://sandbox.example.invalid/npm/",
                ["UV_INDEX_URL"] = "https://sandbox.example.invalid/uv/simple",
                ["PIP_INDEX_URL"] = "https://sandbox.example.invalid/pip/simple",
                ["LOG_LEVEL"] = "debug",
            });

        var resolver = new WorkspaceRuntimeContextResolver(
            new StaticPlatformConfigurationProvider(platformConfiguration),
            configuration,
            database);

        WorkspaceRuntimeContext workspace = resolver.ResolveAgentWorkspace("kautuka");
        Assert.Equal("https://gateway.example.invalid/npm/", workspace.ContainerEnvironment["NPM_CONFIG_REGISTRY"]);
        Assert.Equal("https://gateway.example.invalid/uv/simple", workspace.ContainerEnvironment["UV_INDEX_URL"]);
        Assert.Equal("https://gateway.example.invalid/pip/simple", workspace.ContainerEnvironment["PIP_INDEX_URL"]);
        Assert.False(workspace.ContainerEnvironment.ContainsKey("PIP_TRUSTED_HOST"));
        Assert.Equal("debug", workspace.ContainerEnvironment["LOG_LEVEL"]);
    }

    [Fact]
    public void ResolveDesiredStateUsesGatewayProxySettingsForContainerConnectors()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(
            temp.SqlitePath,
            additionalSettings: new Dictionary<string, string?>
            {
                ["ManagerProxy:NpmRegistryUrl"] = "https://gateway.example.invalid/npm/",
                ["ManagerProxy:UvIndexUrl"] = "https://gateway.example.invalid/uv/simple",
                ["ManagerProxy:PipIndexUrl"] = "https://gateway.example.invalid/pip/simple",
            });
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();

        PlatformConfiguration platformConfiguration = CreatePlatformConfiguration(
            mcpServers:
            [
                new McpServerDefinition
                {
                    Id = "filesystem",
                    Name = "Filesystem",
                    Transport = McpTransport.Container,
                    ContainerImage = "quay.io/fedora/fedora-minimal:44",
                    ContainerCommand = "npx",
                    ContainerArgs = ["-y", "@modelcontextprotocol/server-filesystem"],
                    Enabled = true,
                },
            ],
            sandboxEnvironment: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["NPM_CONFIG_REGISTRY"] = "https://sandbox.example.invalid/npm/",
                ["UV_INDEX_URL"] = "https://sandbox.example.invalid/uv/simple",
                ["PIP_INDEX_URL"] = "https://sandbox.example.invalid/pip/simple",
                ["HTTPS_PROXY"] = "http://shared-proxy.example.invalid:3128",
            });

        var resolver = new WorkspaceRuntimeContextResolver(
            new StaticPlatformConfigurationProvider(platformConfiguration),
            configuration,
            database);

        WorkspaceDesiredStatePayload payload = resolver.ResolveDesiredState();
        WorkspaceMcpContainerConnectorPayload connector = Assert.Single(payload.ContainerConnectors, item =>
            string.Equals(item.ServerId, "filesystem", StringComparison.Ordinal));

        Dictionary<string, string> environment = connector.Environment.ToDictionary(static pair => pair.Key, static pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("https://gateway.example.invalid/npm/", environment["NPM_CONFIG_REGISTRY"]);
        Assert.Equal("https://gateway.example.invalid/uv/simple", environment["UV_INDEX_URL"]);
        Assert.Equal("https://gateway.example.invalid/pip/simple", environment["PIP_INDEX_URL"]);
        Assert.False(environment.ContainsKey("PIP_TRUSTED_HOST"));
        Assert.False(environment.ContainsKey("HTTPS_PROXY"));
    }

    [Fact]
    public void ResolveDesiredStatePublishesOnlyBundleBackedSandboxConnectorBindings()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();

        PlatformConfiguration platformConfiguration = CreatePlatformConfiguration(
            mcpServers:
            [
                new McpServerDefinition
                {
                    Id = "bundle-mcp",
                    Name = "Bundle MCP",
                    Transport = McpTransport.Container,
                    ContainerImage = "ghcr.io/example/bundle:latest",
                    BundlePath = "/tmp/bundle.mcpb",
                    ServerType = "uv",
                    Enabled = true,
                },
                new McpServerDefinition
                {
                    Id = "plain-container",
                    Name = "Plain Container",
                    Transport = McpTransport.Container,
                    ContainerImage = "ghcr.io/example/plain:latest",
                    Enabled = true,
                },
            ]);
        platformConfiguration.Agents.Add(new AgentDefinition
        {
            Id = "agent-alpha",
            Scope = GatewayOwnershipScopes.User,
            Enabled = true,
            Name = "Agent Alpha",
            ModelId = "model-alpha",
            SystemPrompt = "You are alpha.",
            McpBindings =
            [
                new AgentMcpBindingDefinition
                {
                    ConnectorId = "bundle-mcp",
                    Context = "AgentContext",
                },
                new AgentMcpBindingDefinition
                {
                    ConnectorId = "plain-container",
                    Context = "AgentContext",
                },
            ],
        });

        var resolver = new WorkspaceRuntimeContextResolver(
            new StaticPlatformConfigurationProvider(platformConfiguration),
            configuration,
            database);

        WorkspaceDesiredStatePayload payload = resolver.ResolveDesiredState();

        WorkspaceSandboxConnectorBindingsPayload binding = Assert.Single(payload.SandboxConnectorBindings, item =>
            item.ScopeId.Contains("agent-alpha", StringComparison.Ordinal));
        Assert.Empty(binding.ConnectorIds);
        Assert.Empty(binding.EditableConnectorIds!);
    }

    [Theory]
    [InlineData("AgentContext", false, false)]
    [InlineData("OwnContextWithAgentFiles", false, false)]
    [InlineData("OwnContextWithEditableAgentFiles", false, true)]
    public void ResolveDesiredStateDoesNotMountAnotherUsersConnectorBundle(string context, bool shared, bool edit)
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();
        var users = new SqliteGatewayUserCommandRepository(database);
        users.Upsert(new GatewayUser("user-a", "a", "Testing1", "user", true, null, null));
        users.Upsert(new GatewayUser("user-b", "b", "Testing1", "user", true, null, null));

        PlatformConfiguration platformConfiguration = CreatePlatformConfiguration(
            mcpServers:
            [
                new McpServerDefinition
                {
                    Id = "own-bundle",
                    Name = "Own Bundle",
                    Transport = McpTransport.Container,
                    ContainerImage = "ghcr.io/example/own:latest",
                    BundlePath = "/tmp/own.mcpb",
                    ServerType = "uv",
                    Enabled = true,
                    Scope = GatewayOwnershipScopes.User,
                    OwnerUserId = "user-a",
                },
                new McpServerDefinition
                {
                    Id = "foreign-bundle",
                    Name = "Foreign Bundle",
                    Transport = McpTransport.Container,
                    ContainerImage = "ghcr.io/example/foreign:latest",
                    BundlePath = "/tmp/foreign.mcpb",
                    ServerType = "uv",
                    Enabled = true,
                    Scope = GatewayOwnershipScopes.User,
                    OwnerUserId = "user-b",
                },
            ]);
        platformConfiguration.Agents.Add(new AgentDefinition
        {
            Id = "agent-alpha",
            Scope = GatewayOwnershipScopes.User,
            OwnerUserId = "user-a",
            Enabled = true,
            Name = "Agent Alpha",
            ModelId = "model-alpha",
            SystemPrompt = "You are alpha.",
            McpBindings =
            [
                new AgentMcpBindingDefinition { ConnectorId = "own-bundle", Context = context },
                new AgentMcpBindingDefinition { ConnectorId = "foreign-bundle", Context = context },
            ],
        });

        var resolver = new WorkspaceRuntimeContextResolver(
            new StaticPlatformConfigurationProvider(platformConfiguration),
            configuration,
            database);

        WorkspaceDesiredStatePayload payload = resolver.ResolveDesiredState();
        WorkspaceSandboxConnectorBindingsPayload binding = Assert.Single(payload.SandboxConnectorBindings, item =>
            item.ScopeId.Contains("agent-alpha", StringComparison.Ordinal));

        Assert.NotEqual("agent-alpha", binding.ScopeId);
        Assert.Equal(shared ? ["user-a::own-bundle"] : Array.Empty<string>(), binding.ConnectorIds);
        Assert.Equal(context == "OwnContextWithAgentFiles" ? ["user-a::own-bundle"] : Array.Empty<string>(), binding.ReadableConnectorIds);
        Assert.Equal(edit ? ["user-a::own-bundle"] : Array.Empty<string>(), binding.EditableConnectorIds);
    }

    [Fact]
    public void ResolveDesiredStateCreatesSystemScopedConnectorInstancesPerUser()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();
        var users = new SqliteGatewayUserCommandRepository(database);
        users.Upsert(new GatewayUser("user-a", "a", "Testing1", "user", true, null, null));
        users.Upsert(new GatewayUser("user-b", "b", "Testing1", "user", true, null, null));

        PlatformConfiguration platformConfiguration = CreatePlatformConfiguration(
            mcpServers:
            [
                new McpServerDefinition
                {
                    Id = "shared-provider",
                    Name = "Shared Provider",
                    Transport = McpTransport.Container,
                    ContainerImage = "ghcr.io/example/shared-provider:latest",
                    Enabled = true,
                    Scope = GatewayOwnershipScopes.System,
                },
            ]);
        var resolver = new WorkspaceRuntimeContextResolver(
            new StaticPlatformConfigurationProvider(platformConfiguration),
            configuration,
            database);

        WorkspaceDesiredStatePayload payload = resolver.ResolveDesiredState();
        WorkspaceMcpContainerConnectorPayload[] instances = [.. payload.ContainerConnectors
            .Where(connector => connector.ServerId == "shared-provider")];

        Assert.Equal(
            ["system::shared-provider", "user-a::shared-provider", "user-b::shared-provider"],
            instances.Select(static connector => connector.ConnectorId).Order(StringComparer.Ordinal));
        Assert.All(instances, connector => Assert.Equal(GatewayOwnershipScopes.System, connector.CatalogScope));
    }

    [Fact]
    public void ResolveContainerProbeEnvironmentUsesGatewayProxySettings()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(
            temp.SqlitePath,
            additionalSettings: new Dictionary<string, string?>
            {
                ["ManagerProxy:NpmRegistryUrl"] = "https://gateway.example.invalid/npm/",
                ["ManagerProxy:UvIndexUrl"] = "https://gateway.example.invalid/uv/simple",
                ["ManagerProxy:PipIndexUrl"] = "https://gateway.example.invalid/pip/simple",
            });
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();

        PlatformConfiguration platformConfiguration = CreatePlatformConfiguration(
            sandboxEnvironment: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["NPM_CONFIG_REGISTRY"] = "https://sandbox.example.invalid/npm/",
                ["UV_INDEX_URL"] = "https://sandbox.example.invalid/uv/simple",
                ["PIP_INDEX_URL"] = "https://sandbox.example.invalid/pip/simple",
                ["HTTPS_PROXY"] = "http://shared-proxy.example.invalid:3128",
            });

        var resolver = new WorkspaceRuntimeContextResolver(
            new StaticPlatformConfigurationProvider(platformConfiguration),
            configuration,
            database);

        IReadOnlyDictionary<string, string> environment = resolver.ResolveContainerProbeEnvironment(
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["SPLOSE_ROOT"] = "/opt/kautuka/mcpb/config",
                ["PYTHONPATH"] = "/opt/kautuka/mcpb/src",
                ["NODE_PATH"] = "/opt/kautuka/mcpb/node_modules",
                ["PATH"] = "/opt/kautuka/mcpb/bin:/usr/bin",
                ["DOCKER_HOST"] = "tcp://127.0.0.1:2375",
                ["CONTAINER_HOST"] = "unix:///tmp/podman.sock",
                ["PODMAN_CUSTOM"] = "enabled",
                ["NPM_CONFIG_REGISTRY"] = "https://override.example.invalid/npm/",
                ["HTTPS_PROXY"] = "http://attacker.example.invalid:3128",
                ["HOME"] = "/tmp/home",
            });

        Assert.Equal("https://gateway.example.invalid/npm/", environment["NPM_CONFIG_REGISTRY"]);
        Assert.Equal("https://gateway.example.invalid/uv/simple", environment["UV_INDEX_URL"]);
        Assert.Equal("https://gateway.example.invalid/pip/simple", environment["PIP_INDEX_URL"]);
        Assert.False(environment.ContainsKey("PIP_TRUSTED_HOST"));
        Assert.False(environment.ContainsKey("HTTPS_PROXY"));
        Assert.Equal("/opt/kautuka/mcpb/config", environment["SPLOSE_ROOT"]);
        Assert.Equal("/opt/kautuka/mcpb/src", environment["PYTHONPATH"]);
        Assert.Equal("/opt/kautuka/mcpb/node_modules", environment["NODE_PATH"]);
        Assert.Equal("/opt/kautuka/mcpb/bin:/usr/bin", environment["PATH"]);
        Assert.Equal("tcp://127.0.0.1:2375", environment["DOCKER_HOST"]);
        Assert.Equal("unix:///tmp/podman.sock", environment["CONTAINER_HOST"]);
        Assert.Equal("enabled", environment["PODMAN_CUSTOM"]);
        Assert.False(environment.ContainsKey("HOME"));
    }

    [Fact]
    public void UnsupportedConnectorSettingsAreRefusedOnSaveAndFlaggedAtStartup()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();
        var definitionStore = new SqliteAgentDefinitionStore(configuration, database);
        GatewayState state = GatewayState.FromDatabase(
            database,
            NullLogger<GatewayState>.Instance,
            new GatewayMemoryStore(),
            definitionStore,
            configuration,
            new NoOpWorkspaceRuntimeTool());
        var topologyWriter = new SqliteTopologyConfigurationWriter(
            database,
            new SqlitePlatformConfigurationProvider(database, definitionStore));
        var store = new GatewayCatalogStore(
            state,
            definitionStore,
            topologyWriter,
            new NoOpWorkspaceRuntimeTool(),
            new NoOpSkillPackageService(),
            new RecordingDesiredStatePublisher(),
            new NoOpContinuationStore(),
            new NoOpConversationAssetStore());

        GatewayMcpServer supported = store.SaveMcpServer(
            "supported-container",
            new GatewayConnectorUpsertRequest
            {
                Name = "Supported Container",
                Transport = "container",
                ContainerImage = "example/supported@sha256:" + new string('a', 64),
                EnvKeys = ["PYTHONPATH", "DOCKER_HOST", "NODE_PATH"],
            },
            "user",
            "owner");
        Assert.Equal(["PYTHONPATH", "DOCKER_HOST", "NODE_PATH"], supported.EnvKeys);

        int suffix = 0;
        foreach (string unsupported in new[] { "HTTP_PROXY", "NPM_CONFIG_REGISTRY", "HOME", "BAD-KEY" })
        {
            suffix++;
            ArgumentException refused = Assert.Throws<ArgumentException>(() => store.SaveMcpServer(
                "bad-" + suffix,
                new GatewayConnectorUpsertRequest
                {
                    Name = "Unsupported",
                    Transport = "container",
                    ContainerImage = "example/unsupported@sha256:" + new string('b', 64),
                    EnvKeys = [unsupported],
                },
                "user",
                "owner"));
            Assert.Contains(unsupported, refused.Message, StringComparison.Ordinal);
        }

        // Simulate a v0.1.27 database row that already stored an unsupported setting name.
        topologyWriter.SaveMcpServer(new McpServerDefinition
        {
            Id = "legacy-proxy-connector",
            Name = "Legacy Proxy Connector",
            Transport = McpTransport.Container,
            ContainerImage = "example/legacy@sha256:" + new string('c', 64),
            EnvKeys = ["HTTPS_PROXY", "PYTHONPATH"],
        });

        GatewayState reloaded = GatewayState.FromDatabase(
            database,
            NullLogger<GatewayState>.Instance,
            new GatewayMemoryStore(),
            definitionStore,
            configuration,
            new NoOpWorkspaceRuntimeTool());
        string note = Assert.Single(reloaded.StartupDriftNotes);
        Assert.Contains("Legacy Proxy Connector", note, StringComparison.Ordinal);
        Assert.Contains("HTTPS_PROXY", note, StringComparison.Ordinal);
        var ownerPayload = Kautuka.Gateway.Endpoints.Connectors.GatewayConnectorEndpointMappings.ToConnectorPayload(reloaded.McpServers["legacy-proxy-connector"]);
        Assert.Equal("This connector still works without 'HTTPS_PROXY'. Select the pencil Edit button on this card, remove the setting from Environment credentials, then select Save changes.", Assert.Single(ownerPayload.Notices!));
    }

    [Fact]
    public void SaveAgentPublishesDesiredState()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        GatewayState state = CreateState(temp.SqlitePath);
        var topologyWriter = new RecordingTopologyWriter();
        var workspaceTool = new NoOpWorkspaceRuntimeTool();
        var publisher = new RecordingDesiredStatePublisher();
        var store = new GatewayCatalogStore(
            state,
            new SqliteAgentDefinitionStore(CreateConfiguration(temp.SqlitePath)),
            topologyWriter,
            workspaceTool,
            new NoOpSkillPackageService(),
            publisher,
            new NoOpContinuationStore(),
            new NoOpConversationAssetStore());

        GatewayAgent agent = store.SaveAgent(
            "agent-alpha",
            new GatewayAgentUpsertRequest
            {
                Name = "Alpha Agent",
                ModelId = "model-alpha",
                SystemPrompt = "You are alpha.",
                Session = new GatewayAgentSessionPayload
                {
                    HistoryEnabled = true,
                    MaxHistoryRuns = 5,
                    SummariesEnabled = true,
                },
                Sandbox = new GatewayAgentSandboxPayload
                {
                    Enabled = true,
                    AllowedLanguages = ["bash"],
                    MaxMemory = "2g",
                    MaxTimeout = 120,
                },
                ApprovalConfig = new GatewayApprovalConfigPayload(),
                ToolExposure = new GatewayAgentToolExposurePayload(),
            },
            "owner-user");

        Assert.Equal("agent-alpha", agent.Id);
        Assert.Equal("disabled", agent.SuperExecMode);
        Assert.Contains("agent-save", publisher.Reasons);
        Assert.Contains(topologyWriter.SavedAgents, static item => item.Id == "agent-alpha");
    }

    [Fact]
    public void SaveAgentDefaultsBlankSuperExecModeToDisabled()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        GatewayState state = CreateState(temp.SqlitePath);
        var store = new GatewayCatalogStore(
            state,
            new SqliteAgentDefinitionStore(CreateConfiguration(temp.SqlitePath)),
            new RecordingTopologyWriter(),
            new NoOpWorkspaceRuntimeTool(),
            new NoOpSkillPackageService(),
            new RecordingDesiredStatePublisher(),
            new NoOpContinuationStore(),
            new NoOpConversationAssetStore());

        GatewayAgent agent = store.SaveAgent(
            "agent-alpha",
            new GatewayAgentUpsertRequest
            {
                Name = "Alpha Agent",
                ModelId = "model-alpha",
                SuperExecMode = "   ",
                ApprovalConfig = new GatewayApprovalConfigPayload(),
                ToolExposure = new GatewayAgentToolExposurePayload(),
            },
            "owner-user");

        Assert.Equal("disabled", agent.SuperExecMode);
    }

    [Fact]
    public void SaveAgentPersistsThinRegistryRowToSharedDatabase()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        GatewayState state = CreateState(temp.SqlitePath, configuration);
        var database = new KautukaDatabase(configuration);
        var topologyWriter = new RecordingTopologyWriter();
        var workspaceTool = new NoOpWorkspaceRuntimeTool();
        var publisher = new RecordingDesiredStatePublisher();
        var store = new GatewayCatalogStore(
            state,
            new SqliteAgentDefinitionStore(configuration, new KautukaDatabase(configuration)),
            topologyWriter,
            workspaceTool,
            new NoOpSkillPackageService(),
            publisher,
            new NoOpContinuationStore(),
            new NoOpConversationAssetStore());

        _ = store.SaveAgent(
            "agent-alpha",
            new GatewayAgentUpsertRequest
            {
                Name = "Alpha Agent",
                ModelId = "model-alpha",
                SystemPrompt = "You are alpha.",
                ApprovalConfig = new GatewayApprovalConfigPayload(),
                ToolExposure = new GatewayAgentToolExposurePayload(),
            },
            "owner-user");

        using var connection = new SqliteConnection($"Data Source={KautukaDatabase.ResolvePath(configuration)}");
        connection.Open();

        using var columnCommand = connection.CreateCommand();
        columnCommand.CommandText = "SELECT name FROM pragma_table_info('agents') ORDER BY cid";
        List<string> columns = [];
        using (SqliteDataReader reader = columnCommand.ExecuteReader())
        {
            while (reader.Read())
            {
                columns.Add(reader.GetString(0));
            }
        }

        Assert.Contains("storage_locator_key", columns);
        Assert.DoesNotContain("name", columns);
        Assert.DoesNotContain("model_id", columns);

        using var rowCommand = connection.CreateCommand();
        rowCommand.CommandText = "SELECT scope, enabled, owner_user_id, storage_locator_key FROM agents WHERE id = $id";
        rowCommand.Parameters.AddWithValue("$id", "agent-alpha");
        using SqliteDataReader rowReader = rowCommand.ExecuteReader();
        Assert.True(rowReader.Read());
        Assert.Equal(GatewayOwnershipScopes.User, rowReader.GetString(0));
        Assert.Equal(1L, rowReader.GetInt64(1));
        Assert.Equal("owner-user", rowReader.GetString(2));
        Assert.False(string.IsNullOrWhiteSpace(rowReader.GetString(3)));
    }

    [Fact]
    public void InviteUserCommitsAuthoritativeRowBeforeProjectionAndReconstructsFromDatabase()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        GatewayState state = CreateState(temp.SqlitePath, configuration);
        var repository = new SqliteGatewayUserCommandRepository(new KautukaDatabase(configuration));
        var store = new GatewayUserStore(state, new NoOpTokenStore(), repository);
        using JsonDocument body = JsonDocument.Parse("""{"username":"reader","password":"password-123","role":"user"}""");

        GatewayUserListItem? invited = store.InviteUser(body.RootElement, out string? error);

        Assert.Null(error);
        Assert.NotNull(invited);
        GatewayState reconstructed = CreateState(temp.SqlitePath, configuration);
        Assert.True(reconstructed.Users.TryGetValue("reader", out GatewayUser? persisted));
        Assert.Equal(invited!.Id, persisted!.Id);
    }

    [Fact]
    public void InviteUserDoesNotMutateProjectionWhenAuthoritativeWriteFails()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        GatewayState state = CreateState(temp.SqlitePath, configuration);
        var store = new GatewayUserStore(state, new NoOpTokenStore(), new FailingUserCommandRepository());
        using JsonDocument body = JsonDocument.Parse("""{"username":"reader","password":"password-123","role":"user"}""");

        Assert.Throws<InvalidOperationException>(() => store.InviteUser(body.RootElement, out _));
        Assert.False(state.Users.ContainsKey("reader"));
    }

    [Fact]
    public async Task SaveAgentAsyncAppendsDefinitionVersionAndKeepsReadableSettingSnapshots()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();

        var definitionStore = new SqliteAgentDefinitionStore(configuration);
        GatewayState state = GatewayState.FromDatabase(
            database,
            NullLogger<GatewayState>.Instance,
            new GatewayMemoryStore(),
            definitionStore,
            configuration,
            new NoOpWorkspaceRuntimeTool());
        state.Models["model-alpha"] = new GatewayModel("model-alpha", "provider-alpha", "Alpha Model", new JsonObject(), null, DateTimeOffset.UtcNow.ToString("O"));
        state.Models["model-beta"] = new GatewayModel("model-beta", "provider-beta", "Beta Model", new JsonObject(), null, DateTimeOffset.UtcNow.ToString("O"));
        state.McpServers["mcp-shell"] = new GatewayMcpServer(
            "mcp-shell",
            "Shell Tools",
            string.Empty,
            string.Empty,
            null,
            "container",
            null,
            null,
            null,
            [],
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            true,
            false,
            DateTimeOffset.UtcNow.ToString("O"),
            DateTimeOffset.UtcNow.ToString("O"),
            GatewayOwnershipScopes.User,
            "owner-user");
        state.Skills["skill-triage"] = new GatewaySkill(
            "skill-triage",
            "Triage Skill",
            string.Empty,
            "hash",
            "ready",
            "/tmp/skill-triage",
            false,
            true,
            true,
            [],
            DateTimeOffset.UtcNow.ToString("O"),
            new Dictionary<string, string>(),
            GatewayOwnershipScopes.User,
            "owner-user");
        var topologyWriter = new SqliteTopologyConfigurationWriter(
            database,
            new SqlitePlatformConfigurationProvider(database, definitionStore));
        var store = new GatewayCatalogStore(
            state,
            definitionStore,
            topologyWriter,
            new NoOpWorkspaceRuntimeTool(),
            new NoOpSkillPackageService(),
            new RecordingDesiredStatePublisher(),
            new NoOpContinuationStore(),
            new NoOpConversationAssetStore());

        _ = await store.SaveAgentAsync(
            "agent-alpha",
            new GatewayAgentUpsertRequest
            {
                Name = "Alpha Agent",
                ModelId = "model-alpha",
                SystemPrompt = "You are alpha.",
                ApprovalConfig = new GatewayApprovalConfigPayload(),
                ToolExposure = new GatewayAgentToolExposurePayload(),
            },
            "owner-user",
            TestContext.Current.CancellationToken).ConfigureAwait(true);

        _ = await store.SaveAgentAsync(
            "agent-alpha",
            new GatewayAgentUpsertRequest
            {
                Name = "Alpha Agent v2",
                ModelId = "model-beta",
                SystemPrompt = "You are alpha v2.",
                McpBindings =
                [
                    new GatewayAgentMcpBindingPayload
                    {
                        ConnectorId = "mcp-shell",
                        Context = "OwnContext",
                    },
                ],
                SkillAttachments = [new GatewayAgentSkillAttachmentPayload { SkillId = "skill-triage", Mode = "trusted" }],
                Persona = new JsonObject
                {
                    ["temperature"] = 0.5,
                    ["style"] = "professional",
                    ["tone"] = "neutral",
                    ["verbosity"] = "concise",
                },
                ApprovalConfig = new GatewayApprovalConfigPayload(),
                ToolExposure = new GatewayAgentToolExposurePayload
                {
                    Description = "Expose selected tools",
                },
            },
            "owner-user",
            TestContext.Current.CancellationToken).ConfigureAwait(true);

        AgentDefinition? latest = definitionStore.TryLoadLatestDefinition(definitionStore.GetStorageLocatorKey("agent-alpha"));
        Assert.NotNull(latest);
        Assert.Equal("Alpha Agent v2", latest!.Name);
        Assert.Equal("model-beta", latest.ModelId);
        Assert.Equal("You are alpha v2.", latest.SystemPrompt);

        string agentDatabasePath = Path.Combine(
            KautukaHostPathPolicy.ResolveSharedStateRoot(configuration),
            "agents",
            "agent-alpha",
            "agent.db");
        using var connection = new SqliteConnection($"Data Source={agentDatabasePath}");
        await connection.OpenAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);

        using var versionCommand = connection.CreateCommand();
        versionCommand.CommandText = "SELECT COUNT(*) FROM agent_definition_versions";
        object? versionCount = await versionCommand.ExecuteScalarAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.Equal(2L, Convert.ToInt64(versionCount, CultureInfo.InvariantCulture));

        using var currentCommand = connection.CreateCommand();
        currentCommand.CommandText = "SELECT version FROM agent_definition_current WHERE singleton_id = 1";
        object? currentVersion = await currentCommand.ExecuteScalarAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.Equal(2L, Convert.ToInt64(currentVersion, CultureInfo.InvariantCulture));

        using var settingsCommand = connection.CreateCommand();
        settingsCommand.CommandText = "SELECT setting_id, setting_name, value_json FROM agent_definition_settings WHERE version = 2 ORDER BY setting_id";
        using SqliteDataReader reader = await settingsCommand.ExecuteReaderAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
        List<(string Id, string Name, string ValueJson)> settings = [];
        while (await reader.ReadAsync(TestContext.Current.CancellationToken).ConfigureAwait(true))
        {
            settings.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }

        Assert.Contains(settings, static item => item.Id == "name" && item.Name == "Name" && item.ValueJson == "\"Alpha Agent v2\"");
        Assert.Contains(settings, static item => item.Id == "model_id" && item.Name == "Model" && item.ValueJson.Contains("\"id\":\"model-beta\"", StringComparison.Ordinal) && item.ValueJson.Contains("\"name\":\"Beta Model\"", StringComparison.Ordinal));
        Assert.Contains(settings, static item => item.Id == "mcp_bindings" && item.Name == "MCP bindings" && item.ValueJson.Contains("\"connectorId\":\"mcp-shell\"", StringComparison.Ordinal) && item.ValueJson.Contains("\"connectorName\":\"Shell Tools\"", StringComparison.Ordinal) && item.ValueJson.Contains("\"context\":\"OwnContext\"", StringComparison.Ordinal));
        Assert.Contains(settings, static item => item.Id == "skill_attachments" && item.Name == "Skill attachments" && item.ValueJson.Contains("\"skillId\":\"skill-triage\"", StringComparison.Ordinal) && item.ValueJson.Contains("\"skillName\":\"Triage Skill\"", StringComparison.Ordinal));
        Assert.Contains(settings, static item => item.Id == "persona" && item.Name == "Persona" && item.ValueJson.Contains("\"temperature\":0.5", StringComparison.Ordinal) && item.ValueJson.Contains("\"style\":\"professional\"", StringComparison.Ordinal));
        Assert.Contains(settings, static item => item.Id == "tool_exposure" && item.Name == "Tool exposure" && item.ValueJson.Contains("Expose selected tools", StringComparison.Ordinal));

        IReadOnlyList<AgentDefinitionRevision> revisions = definitionStore.ListDefinitionRevisions(
            definitionStore.GetStorageLocatorKey("agent-alpha"));
        Assert.Equal(2, revisions.Count);
        Assert.Equal(2, revisions[0].Revision);
        Assert.Equal(1, revisions[1].Revision);
        Assert.NotEmpty(definitionStore.ListDefinitionSettings(definitionStore.GetStorageLocatorKey("agent-alpha"), 1));
        Assert.NotEmpty(definitionStore.ListDefinitionSettings(definitionStore.GetStorageLocatorKey("agent-alpha"), 2));

        GatewayAgentRevisionsResponse? listed = store.TryListAgentRevisions("agent-alpha");
        Assert.NotNull(listed);
        Assert.Equal(2, listed.CurrentRevision);
        GatewayAgentRevisionListItem revisionTwo = Assert.Single(listed.Revisions, static item => item.Revision == 2);
        Assert.Contains("name", revisionTwo.ChangedSettingIds);
        Assert.Contains("Name", revisionTwo.ChangedSettingNames);
        Assert.DoesNotContain("scope", revisionTwo.ChangedSettingIds);

        GatewayAgentRevisionDiffResponse? initial = store.TryGetAgentRevisionDiff("agent-alpha", 1, fromRevision: null);
        Assert.NotNull(initial);
        Assert.Null(initial.FromRevision);
        Assert.Empty(initial.Changes);

        GatewayAgentRevisionDiffResponse? diff = store.TryGetAgentRevisionDiff("agent-alpha", 2, fromRevision: null);
        Assert.NotNull(diff);
        Assert.Equal(1, diff.FromRevision);
        Assert.Contains(diff.Changes, static change => change.SettingId == "name");
        Assert.Contains(diff.Changes, static change => change.SettingId == "model_id");
        Assert.Contains(diff.Changes, static change => change.SettingId == "system_prompt");
        Assert.Contains(diff.Changes, static change => change.SettingId == "mcp_bindings");
        Assert.Contains(diff.Changes, static change => change.SettingId == "skill_attachments");
        Assert.Contains(diff.Changes, static change => change.SettingId == "persona");
        Assert.Contains(diff.Changes, static change => change.SettingId == "tool_exposure");
        Assert.DoesNotContain(diff.Changes, static change => change.SettingId == "scope");
    }

    [Fact]
    public void UpgradeIsolatesCredentialedBindingsOnceAndRejectsNewSandboxBindings()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();
        var definitionStore = new SqliteAgentDefinitionStore(configuration, database);
        GatewayState state = GatewayState.FromDatabase(
            database,
            NullLogger<GatewayState>.Instance,
            new GatewayMemoryStore(),
            definitionStore,
            configuration,
            new NoOpWorkspaceRuntimeTool());
        var topologyWriter = new SqliteTopologyConfigurationWriter(
            database,
            new SqlitePlatformConfigurationProvider(database, definitionStore));
        var store = new GatewayCatalogStore(
            state,
            definitionStore,
            topologyWriter,
            new NoOpWorkspaceRuntimeTool(),
            new NoOpSkillPackageService(),
            new RecordingDesiredStatePublisher(),
            new NoOpContinuationStore(),
            new NoOpConversationAssetStore());

        var request = new GatewayAgentUpsertRequest
        {
            Sandbox = new GatewayAgentSandboxPayload { Enabled = true },
            McpBindings = [new GatewayAgentMcpBindingPayload { ConnectorId = "secret", Context = "AgentContext" }]
        };
        var previous = store.SaveAgent("agent", new GatewayAgentUpsertRequest { Sandbox = request.Sandbox }, "owner");
        _ = definitionStore.SaveDefinition(definitionStore.GetStorageLocatorKey("agent"),
            new AgentDefinition
            {
                Id = "agent",
                Name = "agent",
                Scope = GatewayOwnershipScopes.User,
                Enabled = true,
                Sandbox = new AgentSandboxDefinition { Enabled = true },
                McpBindings = [new AgentMcpBindingDefinition { ConnectorId = "secret", Context = "AgentContext" }],
            });
        var sandboxDisabledAgent = store.SaveAgent(
            "agent-no-sandbox",
            new GatewayAgentUpsertRequest
            {
                Sandbox = new GatewayAgentSandboxPayload { Enabled = false },
                McpBindings = [new GatewayAgentMcpBindingPayload { ConnectorId = "secret", Context = "OwnContext" }],
            },
            "owner");
        // Simulate a v0.1.27 stored binding where sandbox was off or remote connector had AgentContext.
        _ = definitionStore.SaveDefinition(
            definitionStore.GetStorageLocatorKey("agent-no-sandbox"),
            new AgentDefinition
            {
                Id = "agent-no-sandbox",
                Name = "agent-no-sandbox",
                Scope = GatewayOwnershipScopes.User,
                Enabled = true,
                Sandbox = new AgentSandboxDefinition { Enabled = false },
                McpBindings = [new AgentMcpBindingDefinition { ConnectorId = "secret", Context = "AgentContext" }],
            });
        topologyWriter.SaveMcpServer(new McpServerDefinition
        {
            Id = "secret",
            Name = "Secret",
            Transport = McpTransport.Container,
            ContainerImage = "example/secret@sha256:" + new string('b', 64),
            EnvKeys = ["TOKEN"]
        });
        GatewayState Reload() => GatewayState.FromDatabase(database, NullLogger<GatewayState>.Instance,
            new GatewayMemoryStore(), definitionStore, configuration, new NoOpWorkspaceRuntimeTool());
        var upgraded = Reload();
        Assert.Equal("OwnContext", Assert.Single(upgraded.Agents["agent"].McpBindings!).Context);
        Assert.Equal("OwnContext", Assert.Single(upgraded.Agents["agent-no-sandbox"].McpBindings!).Context);
        Assert.Equal(previous.Revision + 2, upgraded.Agents["agent"].Revision);
        Assert.Equal(sandboxDisabledAgent.Revision + 2, upgraded.Agents["agent-no-sandbox"].Revision);
        Assert.Equal(2, upgraded.StartupDriftNotes.Count);
        Assert.Contains(upgraded.StartupDriftNotes, static note => note.Contains("isolated execution", StringComparison.Ordinal));
        Assert.Equal(
            "Connector Secret now runs separately for safety. Review Agent Files to allow access.",
            Assert.Single(upgraded.AgentOwnerNotices["agent"]));
        Assert.Equal(
            "Connector Secret now runs separately for safety. Review Agent Files to allow access.",
            Assert.Single(upgraded.AgentOwnerNotices["agent-no-sandbox"]));

        // A sandbox selection is not a file access grant.
        var runtimeResolver = new WorkspaceRuntimeContextResolver(
            new SqlitePlatformConfigurationProvider(database, definitionStore),
            configuration,
            database);
        Assert.Equal(
            Kautuka.Manager.Protos.WorkspaceMcpExecutionContext.Isolated,
            McpAgentToolProvider.NormalizeBindingContext(Assert.Single(upgraded.Agents["agent"].McpBindings!).Context));
        WorkspaceRuntimeContext agentWorkspace = runtimeResolver.ResolveAgentWorkspace("agent", "owner");
        List<string> connectorRunArgs = Kautuka.Manager.RuntimeContainer.Hosting.ConnectorContainerSpecBuilder.BuildRun(
            new Kautuka.Manager.RuntimeContainer.Hosting.WorkspaceMcpContainerConnectorDefinition(
                "owner::secret",
                "example/secret@sha256:" + new string('b', 64),
                "node",
                ["server.js"],
                true,
                false,
                null,
                "node",
                [],
                30,
                600),
            "secret-test",
            Kautuka.Manager.Protos.WorkspaceMcpExecutionContext.Isolated,
            new Kautuka.Manager.RuntimeContainer.Sandbox.Models.ContainerContext(
                agentWorkspace.ScopeType,
                agentWorkspace.ScopeId,
                agentWorkspace.UserId,
                agentWorkspace.HostWorkspacePath,
                agentWorkspace.ContainerWorkspacePath,
                "example/secret@sha256:" + new string('b', 64),
                1,
                "512m",
                30,
                [],
                new Dictionary<string, string>())
            {
                WorkspaceBaseRoot = runtimeResolver.ResolveRuntimeSettings().WorkspaceBaseRoot,
            },
            persistent: true,
            allocatedIp: "10.247.1.10",
            isBraked: false);
        Assert.DoesNotContain("--volume", connectorRunArgs);

        var secondReload = Reload();
        Assert.Equal(upgraded.Agents["agent"].Revision, secondReload.Agents["agent"].Revision);
        Assert.Empty(secondReload.StartupDriftNotes);
        // Owner notice persists across restarts until the non-admin owner saves the agent.
        var upgradedStore = new GatewayCatalogStore(secondReload, definitionStore, topologyWriter, new NoOpWorkspaceRuntimeTool(),
            new NoOpSkillPackageService(), new RecordingDesiredStatePublisher(), new NoOpContinuationStore(), new NoOpConversationAssetStore());
        var nonAdminOwner = new GatewayUser("owner", "owner", "h", "user", true, null, null);
        var otherNonAdmin = new GatewayUser("other", "other", "h", "user", true, null, null);
        Assert.False(GatewayOwnershipAccess.IsAdmin(nonAdminOwner));
        Assert.True(GatewayOwnershipAccess.CanManageAgent(nonAdminOwner, secondReload.Agents["agent"]));
        Assert.False(GatewayOwnershipAccess.CanManageAgent(otherNonAdmin, secondReload.Agents["agent"]));
        GatewayAgentListItem ownerItem = GatewayAgentSettingsMapper.ToListItem(
            secondReload.Agents["agent"],
            new System.Text.Json.Nodes.JsonObject(),
            GatewayOwnershipAccess.CanManageAgent(nonAdminOwner, secondReload.Agents["agent"]) ? upgradedStore.GetAgentOwnerNotices("agent") : null, nonAdminOwner.Id);
        Assert.NotNull(ownerItem.Notices);
        Assert.True(ownerItem.CanAcknowledgeNotices);
        var adminItem = GatewayAgentSettingsMapper.ToListItem(secondReload.Agents["agent"], new JsonObject(),
            upgradedStore.GetAgentOwnerNotices("agent"), "another-administrator");
        Assert.False(adminItem.CanAcknowledgeNotices);
        Assert.DoesNotContain("your agent", Assert.Single(adminItem.Notices!), StringComparison.Ordinal);
        Assert.Equal(
            ["Connector Secret now runs separately for safety. Review Agent Files to allow access."],
            ownerItem.Notices);

        Assert.Contains("isolated execution", Assert.Throws<ArgumentException>(() => upgradedStore.SaveAgent("agent", request, "owner")).Message, StringComparison.Ordinal);

        upgradedStore.SaveMcpServer("plain", new GatewayConnectorUpsertRequest { Name = "Plain", Transport = "container", ContainerImage = "example/plain@sha256:" + new string('a', 64) }, "user", "owner");
        upgradedStore.SaveAgent("agent", new GatewayAgentUpsertRequest
        {
            Sandbox = new GatewayAgentSandboxPayload { Enabled = true },
            McpBindings = [new GatewayAgentMcpBindingPayload { ConnectorId = "plain", Context = "OwnContext" }]
        }, "owner");
        upgradedStore.SaveAgent("agent", new GatewayAgentUpsertRequest
        {
            Name = "Updated by administrator",
            AcknowledgedNotices = [.. upgradedStore.GetAgentOwnerNotices("agent")],
            Sandbox = new GatewayAgentSandboxPayload { Enabled = true }
        }, "administrator");
        Assert.True(upgradedStore.TryGetAgent("agent", out var ownerPreserved));
        Assert.Equal("owner", ownerPreserved!.OwnerUserId);
        Assert.Single(upgradedStore.GetAgentOwnerNotices("agent"));
        upgradedStore.SaveAgent("agent", new GatewayAgentUpsertRequest
        {
            Sandbox = new GatewayAgentSandboxPayload { Enabled = true },
            McpBindings = [new GatewayAgentMcpBindingPayload { ConnectorId = "plain", Context = "OwnContext" }],
            AcknowledgedNotices = [.. upgradedStore.GetAgentOwnerNotices("agent")]
        }, "owner");
        Assert.Empty(upgradedStore.GetAgentOwnerNotices("agent"));
        upgradedStore.SaveMcpServer("plain", new GatewayConnectorUpsertRequest { Name = "Plain", Transport = "container", ContainerImage = "example/plain@sha256:" + new string('a', 64), EnvKeys = ["API_KEY"] }, "user", "owner");
    }

    [Fact]
    public async Task DeleteSkillPersistsAgentAttachmentRemovalAcrossRestart()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();
        var definitionStore = new SqliteAgentDefinitionStore(configuration, database);
        GatewayState state = GatewayState.FromDatabase(
            database,
            NullLogger<GatewayState>.Instance,
            new GatewayMemoryStore(),
            definitionStore,
            configuration,
            new NoOpWorkspaceRuntimeTool());
        var topologyWriter = new SqliteTopologyConfigurationWriter(
            database,
            new SqlitePlatformConfigurationProvider(database, definitionStore));
        var store = new GatewayCatalogStore(
            state,
            definitionStore,
            topologyWriter,
            new NoOpWorkspaceRuntimeTool(),
            new NoOpSkillPackageService(),
            new RecordingDesiredStatePublisher(),
            new NoOpContinuationStore(),
            new NoOpConversationAssetStore());

        using JsonDocument skillBody = JsonDocument.Parse(
            """{"name":"Restart Skill","packageHash":"hash","status":"ready","enabled":true}""");
        _ = store.SaveSkill("skill-restart", skillBody.RootElement, GatewayOwnershipScopes.User, "owner-user");
        _ = await store.SaveAgentAsync(
            "agent-skill-restart",
            new GatewayAgentUpsertRequest
            {
                Name = "Skill Restart Agent",
                ModelId = "model-alpha",
                SystemPrompt = "prompt",
                Sandbox = new GatewayAgentSandboxPayload { Enabled = true },
                SkillAttachments =
                [
                    new GatewayAgentSkillAttachmentPayload { SkillId = "skill-restart", Mode = "trusted" },
                ],
                ApprovalConfig = new GatewayApprovalConfigPayload(),
                ToolExposure = new GatewayAgentToolExposurePayload(),
            },
            "owner-user",
            TestContext.Current.CancellationToken).ConfigureAwait(true);

        Assert.True(store.DeleteSkill("skill-restart"));

        GatewayState reloaded = GatewayState.FromDatabase(
            database,
            NullLogger<GatewayState>.Instance,
            new GatewayMemoryStore(),
            new SqliteAgentDefinitionStore(configuration, database),
            configuration,
            new NoOpWorkspaceRuntimeTool());
        GatewayAgent reloadedAgent = Assert.IsType<GatewayAgent>(reloaded.Agents["agent-skill-restart"]);
        Assert.Empty(reloadedAgent.SkillAttachments);
        Assert.False(reloaded.Skills.ContainsKey("skill-restart"));
    }

    [Fact]
    public void SaveSkillRejectsACaseVariantOfAnExistingId()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        GatewayState state = CreateState(temp.SqlitePath);
        var store = new GatewayCatalogStore(
            state,
            new SqliteAgentDefinitionStore(CreateConfiguration(temp.SqlitePath)),
            new RecordingTopologyWriter(),
            new NoOpWorkspaceRuntimeTool(),
            new NoOpSkillPackageService(),
            new RecordingDesiredStatePublisher(),
            new NoOpContinuationStore(),
            new NoOpConversationAssetStore());
        using JsonDocument body = JsonDocument.Parse(
            """{"name":"Audit","packageHash":"hash","status":"ready","enabled":true}""");

        GatewaySkill saved = store.SaveSkill("AuditSkill", body.RootElement, GatewayOwnershipScopes.System, null);
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            store.SaveSkill("auditskill", body.RootElement, GatewayOwnershipScopes.System, null));

        Assert.Equal("AuditSkill", saved.Id);
        Assert.Contains("auditskill", error.Message, StringComparison.Ordinal);
        Assert.False(state.Skills.ContainsKey("auditskill"));
    }

    [Fact]
    public async Task ConcurrentSkillWritersCannotPersistCaseVariantIds()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        var database = new KautukaDatabase(CreateConfiguration(temp.SqlitePath));
        database.EnsureReady();
        System.Reflection.MethodInfo upsert = typeof(SqliteTopologyConfigurationWriter)
            .GetMethod("UpsertSkill", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool>[] writes = Enumerable.Range(0, 8).Select(index => Task.Run(async () =>
        {
            await start.Task;
            var writer = new SqliteTopologyConfigurationWriter(database, null!);
            var skill = new SkillDefinition { SkillId = index % 2 == 0 ? "AuditRace" : "auditrace", Name = "Race", PackageHash = "test", Status = "ready" };
            try
            {
                upsert.Invoke(writer, [skill]);
                return true;
            }
            catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException is InvalidOperationException)
            {
                return false;
            }
        }, TestContext.Current.CancellationToken)).ToArray();
        start.SetResult();
        bool[] outcomes = await Task.WhenAll(writes);

        Assert.Equal(4, outcomes.Count(static success => success));
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection(database.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM skills WHERE id IN ('AuditRace', 'auditrace')";
        Assert.Equal(1L, await command.ExecuteScalarAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void DeleteAgentPublishesDesiredState()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        GatewayState state = CreateState(temp.SqlitePath);
        state.Agents["agent-alpha"] = new GatewayAgent(
            "agent-alpha",
            "Alpha Agent",
            "model-alpha",
            "prompt",
            "trusted",
            new JsonObject(),
            new JsonObject(),
            new JsonObject(),
            [],
            "owner-user",
            DateTimeOffset.UtcNow.ToString("O"),
            new JsonObject(),
            new JsonObject());

        var topologyWriter = new RecordingTopologyWriter();
        var workspaceTool = new NoOpWorkspaceRuntimeTool();
        var publisher = new RecordingDesiredStatePublisher();
        var store = new GatewayCatalogStore(
            state,
            new SqliteAgentDefinitionStore(CreateConfiguration(temp.SqlitePath)),
            topologyWriter,
            workspaceTool,
            new NoOpSkillPackageService(),
            publisher,
            new NoOpContinuationStore(),
            new NoOpConversationAssetStore());

        bool removed = store.DeleteAgent("agent-alpha");

        Assert.True(removed);
        Assert.Contains("agent-delete", publisher.Reasons);
        Assert.Contains("agent-alpha", topologyWriter.DeletedAgents);
    }

    [Fact]
    public void DeleteAgentIsBlockedWhileAnotherAgentUsesItAsATool()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        GatewayState state = CreateState(temp.SqlitePath);
        state.Agents["agent-child"] = new GatewayAgent(
            "agent-child",
            "Child Agent",
            "model-alpha",
            "prompt",
            "trusted",
            new JsonObject(),
            new JsonObject(),
            new JsonObject(),
            [],
            "owner-user",
            DateTimeOffset.UtcNow.ToString("O"),
            new JsonObject(),
            new JsonObject());
        state.Agents["agent-parent"] = new GatewayAgent(
            "agent-parent",
            "Parent Agent",
            "model-alpha",
            "prompt",
            "trusted",
            new JsonObject(),
            new JsonObject(),
            new JsonObject(),
            [],
            "owner-user",
            DateTimeOffset.UtcNow.ToString("O"),
            new JsonObject
            {
                ["agentToolIds"] = new JsonArray("agent-child"),
            },
            new JsonObject(),
            Scope: GatewayOwnershipScopes.User);

        var topologyWriter = new RecordingTopologyWriter();
        var publisher = new RecordingDesiredStatePublisher();
        var store = new GatewayCatalogStore(
            state,
            new SqliteAgentDefinitionStore(CreateConfiguration(temp.SqlitePath)),
            topologyWriter,
            new NoOpWorkspaceRuntimeTool(),
            new NoOpSkillPackageService(),
            publisher,
            new NoOpContinuationStore(),
            new NoOpConversationAssetStore());

        bool removed = store.DeleteAgent("agent-child");

        Assert.False(removed);
        Assert.True(state.Agents.ContainsKey("agent-child"));
        Assert.DoesNotContain("agent-delete", publisher.Reasons);
        Assert.DoesNotContain("agent-child", topologyWriter.DeletedAgents);
    }

    [Fact]
    public async Task DeleteAgentRemovesThinRegistryRowAndAgentStore()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();

        var definitionStore = new SqliteAgentDefinitionStore(configuration, database);
        GatewayState state = GatewayState.FromDatabase(
            database,
            NullLogger<GatewayState>.Instance,
            new GatewayMemoryStore(),
            definitionStore,
            configuration,
            new NoOpWorkspaceRuntimeTool());
        var topologyWriter = new SqliteTopologyConfigurationWriter(
            database,
            new SqlitePlatformConfigurationProvider(database, definitionStore));
        var store = new GatewayCatalogStore(
            state,
            definitionStore,
            topologyWriter,
            new NoOpWorkspaceRuntimeTool(),
            new NoOpSkillPackageService(),
            new RecordingDesiredStatePublisher(),
            new NoOpContinuationStore(),
            new NoOpConversationAssetStore());

        _ = await store.SaveAgentAsync(
            "agent-delete",
            new GatewayAgentUpsertRequest
            {
                Name = "Delete Me",
                ModelId = "model-alpha",
                SystemPrompt = "prompt",
                ApprovalConfig = new GatewayApprovalConfigPayload(),
                ToolExposure = new GatewayAgentToolExposurePayload(),
            },
            "owner-user",
            TestContext.Current.CancellationToken).ConfigureAwait(true);

        string agentDirectoryPath = Path.Combine(
            KautukaHostPathPolicy.ResolveSharedStateRoot(configuration),
            "agents",
            "agent-delete");
        Assert.True(Directory.Exists(agentDirectoryPath));

        bool removed = await store.DeleteAgentAsync("agent-delete", TestContext.Current.CancellationToken).ConfigureAwait(true);

        Assert.True(removed);
        Assert.False(Directory.Exists(agentDirectoryPath));

        using var connection = new SqliteConnection($"Data Source={KautukaDatabase.ResolvePath(configuration)}");
        await connection.OpenAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM agents WHERE id = $id";
        command.Parameters.AddWithValue("$id", "agent-delete");
        object? count = await command.ExecuteScalarAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.Equal(0L, Convert.ToInt64(count, CultureInfo.InvariantCulture));
        Assert.Null(definitionStore.TryLoadLatestDefinition(definitionStore.GetStorageLocatorKey("agent-delete")));
    }

    [Fact]
    public async Task SaveAgentAsyncRejectsAgentSandboxBindingWhenSandboxDisabled()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();

        var definitionStore = new SqliteAgentDefinitionStore(configuration, database);
        GatewayState state = GatewayState.FromDatabase(
            database,
            NullLogger<GatewayState>.Instance,
            new GatewayMemoryStore(),
            definitionStore,
            configuration,
            new NoOpWorkspaceRuntimeTool());
        var topologyWriter = new SqliteTopologyConfigurationWriter(
            database,
            new SqlitePlatformConfigurationProvider(database, definitionStore));
        var store = new GatewayCatalogStore(
            state,
            definitionStore,
            topologyWriter,
            new NoOpWorkspaceRuntimeTool(),
            new NoOpSkillPackageService(),
            new RecordingDesiredStatePublisher(),
            new NoOpContinuationStore(),
            new NoOpConversationAssetStore());

        ArgumentException ex = await Assert.ThrowsAsync<ArgumentException>(() => store.SaveAgentAsync(
            "agent-disabled-sandbox",
            new GatewayAgentUpsertRequest
            {
                Name = "Disabled Sandbox Agent",
                ModelId = "model-alpha",
                SystemPrompt = "prompt",
                Sandbox = new GatewayAgentSandboxPayload
                {
                    Enabled = false,
                },
                McpBindings =
                [
                    new GatewayAgentMcpBindingPayload
                    {
                        ConnectorId = "bundle-mcp",
                        Context = "AgentContext",
                    },
                ],
                ApprovalConfig = new GatewayApprovalConfigPayload(),
                ToolExposure = new GatewayAgentToolExposurePayload(),
            },
            "owner-user",
            TestContext.Current.CancellationToken));

        Assert.Equal("Connectors require isolated execution. Choose a file permission.", ex.Message);
    }

    [Fact]
    public async Task SaveAgentAsyncRejectsActiveSkillAttachmentWhenSandboxDisabled()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();

        var definitionStore = new SqliteAgentDefinitionStore(configuration, database);
        GatewayState state = GatewayState.FromDatabase(
            database,
            NullLogger<GatewayState>.Instance,
            new GatewayMemoryStore(),
            definitionStore,
            configuration,
            new NoOpWorkspaceRuntimeTool());
        var topologyWriter = new SqliteTopologyConfigurationWriter(
            database,
            new SqlitePlatformConfigurationProvider(database, definitionStore));
        var store = new GatewayCatalogStore(
            state,
            definitionStore,
            topologyWriter,
            new NoOpWorkspaceRuntimeTool(),
            new NoOpSkillPackageService(),
            new RecordingDesiredStatePublisher(),
            new NoOpContinuationStore(),
            new NoOpConversationAssetStore());

        ArgumentException ex = await Assert.ThrowsAsync<ArgumentException>(() => store.SaveAgentAsync(
            "agent-disabled-sandbox-skills",
            new GatewayAgentUpsertRequest
            {
                Name = "Disabled Sandbox Skills Agent",
                ModelId = "model-alpha",
                SystemPrompt = "prompt",
                Sandbox = new GatewayAgentSandboxPayload
                {
                    Enabled = false,
                },
                SkillAttachments =
                [
                    new GatewayAgentSkillAttachmentPayload
                    {
                        SkillId = "skill-triage",
                        Mode = "trusted",
                    },
                ],
                ApprovalConfig = new GatewayApprovalConfigPayload(),
                ToolExposure = new GatewayAgentToolExposurePayload(),
            },
            "owner-user",
            TestContext.Current.CancellationToken));

        Assert.Equal("Active skill attachments require sandbox to be enabled for that agent.", ex.Message);
    }

    [Fact]
    public void TryLoadLatestDefinitionRejectsLegacyAgentStoreWithoutMutation()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        var store = new SqliteAgentDefinitionStore(configuration);
        string storageLocatorKey = store.GetStorageLocatorKey("agent-legacy");
        string agentDatabasePath = Path.Combine(
            KautukaHostPathPolicy.ResolveSharedStateRoot(configuration),
            "agents",
            storageLocatorKey,
            "agent.db");

        Directory.CreateDirectory(Path.GetDirectoryName(agentDatabasePath) ?? throw new InvalidOperationException("Expected agent database directory."));

        AgentDefinitionSerializer.SerializedAgentDefinition serialized = AgentDefinitionSerializer.Serialize(new AgentDefinition
        {
            Id = "agent-legacy",
            Scope = GatewayOwnershipScopes.User,
            Enabled = true,
            Name = "Legacy Agent",
            ModelId = "model-alpha",
            SystemPrompt = "Legacy prompt",
            SuperExecMode = "trusted",
            ApprovalPolicy = new ApprovalPolicy(),
            Session = new AgentSessionDefinition(),
            Sandbox = new AgentSandboxDefinition(),
            McpBindings = [],
            SkillAttachments = [],
            Persona = new JsonObject(),
            ToolExposure = new AgentToolExposureDefinition(),
        });

        using (var connection = new SqliteConnection($"Data Source={agentDatabasePath}"))
        {
            connection.Open();

            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE agent_definition_versions (
                    version                  INTEGER PRIMARY KEY,
                    agent_id                 TEXT NOT NULL,
                    scope                    TEXT NOT NULL,
                    enabled                  INTEGER NOT NULL,
                    name                     TEXT NOT NULL,
                    model_id                 TEXT NOT NULL,
                    system_prompt            TEXT NOT NULL,
                    super_exec_mode          TEXT NOT NULL,
                    session_json             TEXT NOT NULL,
                    sandbox_json             TEXT NOT NULL,
                    skill_attachments_json   TEXT NOT NULL,
                    persona_json             TEXT NOT NULL,
                    approval_config_json     TEXT NOT NULL,
                    tool_exposure_json       TEXT NOT NULL,
                    continuation_mode_json   TEXT NOT NULL,
                    created_at               TEXT NOT NULL
                );

                CREATE TABLE agent_definition_settings (
                    version      INTEGER NOT NULL,
                    setting_id   TEXT NOT NULL,
                    setting_name TEXT NOT NULL,
                    value_json   TEXT NOT NULL,
                    PRIMARY KEY (version, setting_id)
                );

                CREATE TABLE agent_definition_current (
                    singleton_id INTEGER PRIMARY KEY CHECK (singleton_id = 1),
                    version      INTEGER NOT NULL,
                    activated_at TEXT NOT NULL
                );
                """;
            command.ExecuteNonQuery();

            using SqliteCommand insert = connection.CreateCommand();
            insert.CommandText = """
                INSERT INTO agent_definition_versions (
                    version, agent_id, scope, enabled, name, model_id, system_prompt, super_exec_mode,
                    session_json, sandbox_json, skill_attachments_json, persona_json,
                    approval_config_json, tool_exposure_json, continuation_mode_json, created_at)
                VALUES (
                    1, $agentId, $scope, $enabled, $name, $modelId, $systemPrompt, $superExecMode,
                    $sessionJson, $sandboxJson, $skillAttachmentsJson, $personaJson,
                    $approvalConfigJson, $toolExposureJson, '{}', $createdAt);

                INSERT INTO agent_definition_current (singleton_id, version, activated_at)
                VALUES (1, 1, $createdAt);
                """;
            insert.Parameters.AddWithValue("$agentId", serialized.Id);
            insert.Parameters.AddWithValue("$scope", serialized.Scope);
            insert.Parameters.AddWithValue("$enabled", serialized.Enabled);
            insert.Parameters.AddWithValue("$name", serialized.Name);
            insert.Parameters.AddWithValue("$modelId", serialized.ModelId);
            insert.Parameters.AddWithValue("$systemPrompt", serialized.SystemPrompt);
            insert.Parameters.AddWithValue("$superExecMode", serialized.SuperExecMode);
            insert.Parameters.AddWithValue("$sessionJson", serialized.SessionJson);
            insert.Parameters.AddWithValue("$sandboxJson", serialized.SandboxJson);
            insert.Parameters.AddWithValue("$skillAttachmentsJson", serialized.SkillAttachmentsJson);
            insert.Parameters.AddWithValue("$personaJson", serialized.PersonaJson);
            insert.Parameters.AddWithValue("$approvalConfigJson", serialized.ApprovalConfigJson);
            insert.Parameters.AddWithValue("$toolExposureJson", serialized.ToolExposureJson);
            insert.Parameters.AddWithValue("$createdAt", DateTimeOffset.UtcNow.ToString("O"));
            insert.ExecuteNonQuery();
        }

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => store.TryLoadLatestDefinition(storageLocatorKey));
        Assert.Contains("Automatic migration and destructive repair are disabled", error.Message, StringComparison.Ordinal);

        using var verifyConnection = new SqliteConnection($"Data Source={agentDatabasePath}");
        verifyConnection.Open();
        using (SqliteCommand count = verifyConnection.CreateCommand())
        {
            count.CommandText = "SELECT COUNT(*) FROM agent_definition_versions WHERE agent_id = 'agent-legacy'";
            Assert.Equal(1L, count.ExecuteScalar());
        }

        using SqliteCommand pragma = verifyConnection.CreateCommand();
        pragma.CommandText = "PRAGMA table_info(agent_definition_versions);";
        using SqliteDataReader reader = pragma.ExecuteReader();
        bool legacyColumnPreserved = false;
        while (reader.Read())
        {
            legacyColumnPreserved |= string.Equals("continuation_mode_json", reader.GetString(1), StringComparison.Ordinal);
        }

        Assert.True(legacyColumnPreserved);
    }

    [Fact]
    public async Task SaveAgentAsyncDoesNotPersistRegistryRowWhenAgentStoreBootstrapFails()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(
            temp.SqlitePath,
            additionalSettings: new Dictionary<string, string?>
            {
                ["Kautuka:SqliteVec:ExtensionPath"] = Path.Combine(temp.Root, "missing", "vec0.so"),
            });
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();

        var definitionStore = new SqliteAgentDefinitionStore(configuration, database);
        GatewayState state = GatewayState.FromDatabase(
            database,
            NullLogger<GatewayState>.Instance,
            new GatewayMemoryStore(),
            definitionStore,
            configuration,
            new NoOpWorkspaceRuntimeTool());
        var store = new GatewayCatalogStore(
            state,
            definitionStore,
            new RecordingTopologyWriter(),
            new NoOpWorkspaceRuntimeTool(),
            new NoOpSkillPackageService(),
            new RecordingDesiredStatePublisher(),
            new NoOpContinuationStore(),
            new NoOpConversationAssetStore());

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAgentAsync(
            "agent-broken",
            new GatewayAgentUpsertRequest
            {
                Name = "Broken Agent",
                ModelId = "model-alpha",
                SystemPrompt = "prompt",
                ApprovalConfig = new GatewayApprovalConfigPayload(),
                ToolExposure = new GatewayAgentToolExposurePayload(),
            },
            "owner-user",
            TestContext.Current.CancellationToken)).ConfigureAwait(true);

        using var connection = new SqliteConnection($"Data Source={KautukaDatabase.ResolvePath(configuration)}");
        await connection.OpenAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM agents WHERE id = $id";
        command.Parameters.AddWithValue("$id", "agent-broken");
        object? count = await command.ExecuteScalarAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.Equal(0L, Convert.ToInt64(count, CultureInfo.InvariantCulture));

        string agentDirectoryPath = Path.Combine(KautukaHostPathPolicy.ResolveSharedStateRoot(configuration), "agents", "agent-broken");
        Assert.False(Directory.Exists(agentDirectoryPath));
        Assert.False(state.Agents.ContainsKey("agent-broken"));
    }

    [Fact]
    public async Task DeleteAgentAsyncRestoresStoreWhenAtomicDeleteFails()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();

        var backingStore = new SqliteAgentDefinitionStore(configuration);
        string storageLocatorKey = backingStore.GetStorageLocatorKey("agent-delete-fail");
        backingStore.SaveDefinition(
            storageLocatorKey,
            new AgentDefinition
            {
                Id = "agent-delete-fail",
                Scope = GatewayOwnershipScopes.User,
                Enabled = true,
                Name = "Delete Fail",
                ModelId = "model-alpha",
                SystemPrompt = "prompt",
                SuperExecMode = "trusted",
                McpBindings = [],
                SkillAttachments = [],
                Session = new AgentSessionDefinition(),
                Sandbox = new AgentSandboxDefinition(),
                ApprovalPolicy = new ApprovalPolicy(),
                ToolExposure = new AgentToolExposureDefinition(),
            });

        GatewayState state = GatewayState.FromDatabase(
            database,
            NullLogger<GatewayState>.Instance,
            new GatewayMemoryStore(),
            backingStore,
            configuration,
            new NoOpWorkspaceRuntimeTool());
        state.AgentStorageLocators["agent-delete-fail"] = storageLocatorKey;
        state.Agents["agent-delete-fail"] = new GatewayAgent(
            "agent-delete-fail",
            "Delete Fail",
            "model-alpha",
            "prompt",
            "trusted",
            new JsonObject(),
            new JsonObject(),
            new JsonObject(),
            [],
            "owner-user",
            DateTimeOffset.UtcNow.ToString("O"),
            new JsonObject(),
            new JsonObject());

        var store = new GatewayCatalogStore(
            state,
            new ThrowingAtomicAgentDefinitionStore(backingStore, storageLocatorKey),
            new RecordingTopologyWriter(),
            new NoOpWorkspaceRuntimeTool(),
            new NoOpSkillPackageService(),
            new RecordingDesiredStatePublisher(),
            new NoOpContinuationStore(),
            new NoOpConversationAssetStore());

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.DeleteAgentAsync("agent-delete-fail", TestContext.Current.CancellationToken)).ConfigureAwait(true);

        string agentDirectoryPath = Path.Combine(KautukaHostPathPolicy.ResolveSharedStateRoot(configuration), "agents", "agent-delete-fail");
        Assert.True(Directory.Exists(agentDirectoryPath));
        Assert.True(state.Agents.ContainsKey("agent-delete-fail"));
        Assert.True(state.AgentStorageLocators.ContainsKey("agent-delete-fail"));
    }

    [Fact]
    public void GatewayStateFromDatabaseSkipsBrokenAgentStore()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();

        using (var connection = new SqliteConnection($"Data Source={KautukaDatabase.ResolvePath(configuration)}"))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "INSERT INTO agents (id, scope, enabled, owner_user_id, storage_locator_key, created_at, updated_at) VALUES ($id, 'user', 1, '', $storageLocatorKey, $now, $now);";
            command.Parameters.AddWithValue("$id", "agent-bad-load");
            command.Parameters.AddWithValue("$storageLocatorKey", "agent-bad-load");
            command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            command.ExecuteNonQuery();
        }

        GatewayState state = GatewayState.FromDatabase(
            database,
            NullLogger<GatewayState>.Instance,
            new GatewayMemoryStore(),
            new SqliteAgentDefinitionStore(configuration),
            configuration,
            new NoOpWorkspaceRuntimeTool());

        Assert.False(state.Agents.ContainsKey("agent-bad-load"));
        Assert.False(state.AgentStorageLocators.ContainsKey("agent-bad-load"));
    }

    [Fact]
    public void ResolverBuildsHumanReadableOwnerAwareAgentScopeName()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        GatewayState state = CreateState(temp.SqlitePath, configuration);
        var database = new KautukaDatabase(configuration);
        var user = new GatewayUser(
            "user-ash",
            "ash",
            "Testing1",
            "user",
            true,
            null,
            null);
        new SqliteGatewayUserCommandRepository(database).Upsert(user);
        state.Users[user.Username] = user;
        var catalogStore = new GatewayCatalogStore(
            state,
            new SqliteAgentDefinitionStore(configuration, database),
            new RecordingTopologyWriter(),
            new NoOpWorkspaceRuntimeTool(),
            new NoOpSkillPackageService(),
            new RecordingDesiredStatePublisher(),
            new NoOpContinuationStore(),
            new NoOpConversationAssetStore());
        _ = catalogStore.SaveAgent(
            "agent-alpha",
            new GatewayAgentUpsertRequest
            {
                Name = "Faster Brain",
                ModelId = "model-alpha",
                SystemPrompt = "prompt",
                ApprovalConfig = new GatewayApprovalConfigPayload(),
                ToolExposure = new GatewayAgentToolExposurePayload(),
            },
            "user-ash");

        var resolver = new WorkspaceRuntimeContextResolver(
            new SqlitePlatformConfigurationProvider(database, new SqliteAgentDefinitionStore(configuration, database)),
            configuration,
            database);

        WorkspaceRuntimeContext context = resolver.ResolveAgentWorkspace("agent-alpha");

        Assert.Equal("user-ash-agent-alpha", context.ScopeId);
        Assert.EndsWith(Path.Combine("agents", "user-ash-agent-alpha"), context.HostWorkspacePath, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveDesiredStateSeparatesAgentsWhoseNamesSanitizeToOneScope()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        GatewayState state = CreateState(temp.SqlitePath, configuration);
        var database = new KautukaDatabase(configuration);
        var user = new GatewayUser("user-ash", "ash", "Testing1", "user", true, null, null);
        new SqliteGatewayUserCommandRepository(database).Upsert(user);
        state.Users[user.Username] = user;
        var catalogStore = new GatewayCatalogStore(
            state,
            new SqliteAgentDefinitionStore(configuration, database),
            new RecordingTopologyWriter(),
            new NoOpWorkspaceRuntimeTool(),
            new NoOpSkillPackageService(),
            new RecordingDesiredStatePublisher(),
            new NoOpContinuationStore(),
            new NoOpConversationAssetStore());
        catalogStore.SaveAgent(
            "agent-b",
            new GatewayAgentUpsertRequest
            {
                Name = "Notes!",
                ModelId = "model-alpha",
                SystemPrompt = "prompt",
                ApprovalConfig = new GatewayApprovalConfigPayload(),
                ToolExposure = new GatewayAgentToolExposurePayload(),
            },
            "user-ash");
        catalogStore.SaveAgent(
            "agent-a",
            new GatewayAgentUpsertRequest
            {
                Name = "Notes",
                ModelId = "model-alpha",
                SystemPrompt = "prompt",
                ApprovalConfig = new GatewayApprovalConfigPayload(),
                ToolExposure = new GatewayAgentToolExposurePayload(),
            },
            "user-ash");

        var resolver = new WorkspaceRuntimeContextResolver(
            new SqlitePlatformConfigurationProvider(database, new SqliteAgentDefinitionStore(configuration, database)),
            configuration,
            database);

        WorkspaceDesiredStatePayload payload = resolver.ResolveDesiredState();
        WorkspaceRuntimeContext[] notes =
        [
            .. payload.Workspaces.Where(workspace =>
                workspace.HostWorkspacePath.EndsWith(Path.Combine("agents", "user-ash-agent-a"), StringComparison.OrdinalIgnoreCase)
                || workspace.HostWorkspacePath.EndsWith(Path.Combine("agents", "user-ash-agent-b"), StringComparison.OrdinalIgnoreCase)),
        ];

        Assert.Equal(2, notes.Length);
        Assert.All(notes, workspace => Assert.Equal("user-ash", workspace.UserId));
        Assert.DoesNotContain(notes, workspace => workspace.HostWorkspacePath.EndsWith(Path.Combine("agents", "ash-notes"), StringComparison.OrdinalIgnoreCase));
        Assert.Contains(notes, workspace => workspace.ScopeId.Contains("agent-a", StringComparison.Ordinal));
        Assert.Contains(notes, workspace => workspace.ScopeId.Contains("agent-b", StringComparison.Ordinal));
        Assert.Equal(2, notes.Select(workspace => workspace.HostWorkspacePath).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void ResolveDesiredStateDoesNotShareAHostPathAcrossOwnerNameAliases()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        GatewayState state = CreateState(temp.SqlitePath, configuration);
        var database = new KautukaDatabase(configuration);
        var users = new SqliteGatewayUserCommandRepository(database);
        var victim = new GatewayUser("user-ab", "ab", "Testing1", "user", true, null, null);
        var attacker = new GatewayUser("user-abc", "ab-c", "Testing1", "user", true, null, null);
        users.Upsert(victim);
        users.Upsert(attacker);
        state.Users[victim.Username] = victim;
        state.Users[attacker.Username] = attacker;
        var catalogStore = new GatewayCatalogStore(
            state,
            new SqliteAgentDefinitionStore(configuration, database),
            new RecordingTopologyWriter(),
            new NoOpWorkspaceRuntimeTool(),
            new NoOpSkillPackageService(),
            new RecordingDesiredStatePublisher(),
            new NoOpContinuationStore(),
            new NoOpConversationAssetStore());
        catalogStore.SaveAgent(
            "agent-victim",
            new GatewayAgentUpsertRequest
            {
                Name = "c-secret",
                ModelId = "model-alpha",
                SystemPrompt = "prompt",
                ApprovalConfig = new GatewayApprovalConfigPayload(),
                ToolExposure = new GatewayAgentToolExposurePayload(),
            },
            victim.Id);
        catalogStore.SaveAgent(
            "a",
            new GatewayAgentUpsertRequest
            {
                Name = "secret",
                ModelId = "model-alpha",
                SystemPrompt = "prompt",
                ApprovalConfig = new GatewayApprovalConfigPayload(),
                ToolExposure = new GatewayAgentToolExposurePayload(),
            },
            attacker.Id);

        var resolver = new WorkspaceRuntimeContextResolver(
            new SqlitePlatformConfigurationProvider(database, new SqliteAgentDefinitionStore(configuration, database)),
            configuration,
            database);

        WorkspaceDesiredStatePayload payload = resolver.ResolveDesiredState();
        WorkspaceRuntimeContext[] aliased =
        [
            .. payload.Workspaces.Where(workspace =>
                workspace.HostWorkspacePath.EndsWith(Path.Combine("agents", "user-ab-agent-victim"), StringComparison.OrdinalIgnoreCase)
                || workspace.HostWorkspacePath.EndsWith(Path.Combine("agents", "user-abc-a"), StringComparison.OrdinalIgnoreCase)),
        ];

        Assert.Equal(2, aliased.Length);
        Assert.DoesNotContain(aliased, workspace => workspace.HostWorkspacePath.EndsWith(Path.Combine("agents", "ab-c-secret"), StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, aliased.Select(workspace => workspace.HostWorkspacePath).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void ResolveDesiredStateMountsEachSystemAgentUserSeparately()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        GatewayState state = CreateState(temp.SqlitePath, configuration);
        var database = new KautukaDatabase(configuration);
        var first = new GatewayUser("user-ash", "ash", "Testing1", "user", true, null, null);
        var second = new GatewayUser("user-bee", "bee", "Testing1", "user", true, null, null);
        var users = new SqliteGatewayUserCommandRepository(database);
        users.Upsert(first);
        users.Upsert(second);
        state.Users[first.Username] = first;
        state.Users[second.Username] = second;
        var catalogStore = new GatewayCatalogStore(
            state,
            new SqliteAgentDefinitionStore(configuration, database),
            new RecordingTopologyWriter(),
            new NoOpWorkspaceRuntimeTool(),
            new NoOpSkillPackageService(),
            new RecordingDesiredStatePublisher(),
            new NoOpContinuationStore(),
            new NoOpConversationAssetStore());
        _ = catalogStore.SaveAgent(
            "shared-brain",
            new GatewayAgentUpsertRequest
            {
                Name = "Shared Brain",
                ModelId = "model-alpha",
                SystemPrompt = "prompt",
                ApprovalConfig = new GatewayApprovalConfigPayload(),
                ToolExposure = new GatewayAgentToolExposurePayload(),
            },
            first.Id);
        _ = catalogStore.SaveAgent(
            "private-brain",
            new GatewayAgentUpsertRequest
            {
                Name = "Private Brain",
                ModelId = "model-alpha",
                SystemPrompt = "prompt",
                ApprovalConfig = new GatewayApprovalConfigPayload(),
                ToolExposure = new GatewayAgentToolExposurePayload(),
            },
            first.Id);

        using (var connection = new SqliteConnection(database.ConnectionString))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE agents SET scope = 'system' WHERE id = $id;";
            command.Parameters.AddWithValue("$id", "shared-brain");
            command.ExecuteNonQuery();
        }

        var resolver = new WorkspaceRuntimeContextResolver(
            new SqlitePlatformConfigurationProvider(database, new SqliteAgentDefinitionStore(configuration, database)),
            configuration,
            database);
        WorkspaceDesiredStatePayload payload = resolver.ResolveDesiredState();
        WorkspaceRuntimeContext[] shared = [.. payload.Workspaces.Where(workspace => workspace.ScopeId == "user-ash-shared-brain")];
        Assert.Equal(2, shared.Length);
        Assert.Contains(shared, workspace => workspace.HostWorkspacePath.EndsWith(Path.Combine("shared-brain", "user-ash"), StringComparison.OrdinalIgnoreCase));
        Assert.Contains(shared, workspace => workspace.HostWorkspacePath.EndsWith(Path.Combine("shared-brain", "user-bee"), StringComparison.OrdinalIgnoreCase));
        Assert.All(shared, workspace => Assert.False(string.Equals(
            Path.GetFileName(workspace.HostWorkspacePath),
            "shared-brain",
            StringComparison.OrdinalIgnoreCase)));
        WorkspaceRuntimeContext privateWorkspace = Assert.Single(payload.Workspaces, workspace => workspace.ScopeId == "user-ash-private-brain");
        Assert.EndsWith(Path.Combine("agents", "user-ash-private-brain"), privateWorkspace.HostWorkspacePath, StringComparison.Ordinal);
    }

    [Fact]
    public void WorkspaceIdentityKeepsExistingFilesWhenCollidingAgentsChange()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        GatewayState state = CreateState(temp.SqlitePath, configuration);
        var database = new KautukaDatabase(configuration);
        var user = new GatewayUser("user-ash", "ash", "Testing1", "user", true, null, null);
        new SqliteGatewayUserCommandRepository(database).Upsert(user);
        state.Users[user.Username] = user;
        var catalogStore = new GatewayCatalogStore(
            state,
            new SqliteAgentDefinitionStore(configuration, database),
            new RecordingTopologyWriter(),
            new NoOpWorkspaceRuntimeTool(),
            new NoOpSkillPackageService(),
            new RecordingDesiredStatePublisher(),
            new NoOpContinuationStore(),
            new NoOpConversationAssetStore());
        GatewayAgentUpsertRequest Request(string name) => new()
        {
            Name = name,
            ModelId = "model-alpha",
            SystemPrompt = "prompt",
            ApprovalConfig = new GatewayApprovalConfigPayload(),
            ToolExposure = new GatewayAgentToolExposurePayload(),
        };
        catalogStore.SaveAgent("agent-a", Request("Notes"), user.Id);

        string agentsRoot = Path.Combine(WorkspaceHostRootPolicy.ResolveWorkspaceBaseRoot(configuration, null), "agents");
        string legacyDirectory = Path.Combine(agentsRoot, "ash-notes");
        Directory.CreateDirectory(legacyDirectory);
        File.WriteAllText(Path.Combine(legacyDirectory, "kept.txt"), "kept-note");

        var provider = new SqlitePlatformConfigurationProvider(database, new SqliteAgentDefinitionStore(configuration, database));
        var resolver = new WorkspaceRuntimeContextResolver(provider, configuration, database);
        WorkspaceRuntimeContext first = resolver.ResolveAgentWorkspace("agent-a");
        Assert.Equal("agent-a", first.AgentId);
        Assert.EndsWith(Path.Combine("agents", "user-ash-agent-a"), first.HostWorkspacePath, StringComparison.OrdinalIgnoreCase);
        Directory.CreateDirectory(first.HostWorkspacePath);
        File.WriteAllText(Path.Combine(first.HostWorkspacePath, "kept.txt"), "kept-note");
        Assert.Equal("kept-note", File.ReadAllText(Path.Combine(first.HostWorkspacePath, "kept.txt")));
        Assert.Equal("kept-note", File.ReadAllText(Path.Combine(legacyDirectory, "kept.txt")));

        catalogStore.SaveAgent("agent-a", Request("Other Notes"), user.Id);
        WorkspaceRuntimeContext renamed = resolver.ResolveAgentWorkspace("agent-a");
        Assert.Equal(first.HostWorkspacePath, renamed.HostWorkspacePath);
        Assert.Equal("kept-note", File.ReadAllText(Path.Combine(renamed.HostWorkspacePath, "kept.txt")));

        catalogStore.SaveAgent("agent-b", Request("Other Notes"), user.Id);
        WorkspaceRuntimeContext collided = resolver.ResolveAgentWorkspace("agent-a");
        WorkspaceRuntimeContext other = resolver.ResolveAgentWorkspace("agent-b");
        Assert.Equal(first.HostWorkspacePath, collided.HostWorkspacePath);
        Assert.NotEqual(collided.HostWorkspacePath, other.HostWorkspacePath);
        Assert.Equal("kept-note", File.ReadAllText(Path.Combine(collided.HostWorkspacePath, "kept.txt")));
        Directory.CreateDirectory(other.HostWorkspacePath);
        File.WriteAllText(Path.Combine(other.HostWorkspacePath, "other.txt"), "other-note");

        Assert.True(catalogStore.DeleteAgent("agent-b"));
        WorkspaceRuntimeContext remaining = resolver.ResolveAgentWorkspace("agent-a");
        Assert.Equal(first.HostWorkspacePath, remaining.HostWorkspacePath);
        Assert.Equal("kept-note", File.ReadAllText(Path.Combine(remaining.HostWorkspacePath, "kept.txt")));
        Assert.False(File.Exists(Path.Combine(remaining.HostWorkspacePath, "other.txt")));

        string abandoned = Path.Combine(agentsRoot, "ash-other-notes");
        Directory.CreateDirectory(abandoned);
        File.WriteAllText(Path.Combine(abandoned, "stolen.txt"), "stolen-note");
        WorkspaceRuntimeContext afterAbandoned = resolver.ResolveAgentWorkspace("agent-a");
        Assert.Equal(first.HostWorkspacePath, afterAbandoned.HostWorkspacePath);
        Assert.False(File.Exists(Path.Combine(afterAbandoned.HostWorkspacePath, "stolen.txt")));
        Assert.Equal("stolen-note", File.ReadAllText(Path.Combine(abandoned, "stolen.txt")));
    }

    [Fact]
    public void WorkspaceIdentityDoesNotCollapseIdsThatSanitizeAlike()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        GatewayState state = CreateState(temp.SqlitePath, configuration);
        var database = new KautukaDatabase(configuration);
        var user = new GatewayUser("user-ash", "ash", "Testing1", "user", true, null, null);
        new SqliteGatewayUserCommandRepository(database).Upsert(user);
        state.Users[user.Username] = user;
        var catalogStore = new GatewayCatalogStore(
            state,
            new SqliteAgentDefinitionStore(configuration, database),
            new RecordingTopologyWriter(),
            new NoOpWorkspaceRuntimeTool(),
            new NoOpSkillPackageService(),
            new RecordingDesiredStatePublisher(),
            new NoOpContinuationStore(),
            new NoOpConversationAssetStore());
        GatewayAgentUpsertRequest request = new()
        {
            Name = "Notes",
            ModelId = "model-alpha",
            SystemPrompt = "prompt",
            ApprovalConfig = new GatewayApprovalConfigPayload(),
            ToolExposure = new GatewayAgentToolExposurePayload(),
        };
        catalogStore.SaveAgent("my_agent", request, user.Id);
        catalogStore.SaveAgent("my-agent", request, user.Id);

        var resolver = new WorkspaceRuntimeContextResolver(
            new SqlitePlatformConfigurationProvider(database, new SqliteAgentDefinitionStore(configuration, database)),
            configuration,
            database);
        WorkspaceRuntimeContext underscored = resolver.ResolveAgentWorkspace("my_agent");
        Directory.CreateDirectory(underscored.HostWorkspacePath);
        File.WriteAllText(Path.Combine(underscored.HostWorkspacePath, "kept.txt"), "underscored");
        WorkspaceRuntimeContext dashed = resolver.ResolveAgentWorkspace("my-agent");

        Assert.NotEqual(underscored.HostWorkspacePath, dashed.HostWorkspacePath);
        Assert.Equal("underscored", File.ReadAllText(Path.Combine(underscored.HostWorkspacePath, "kept.txt")));
        Assert.False(File.Exists(Path.Combine(dashed.HostWorkspacePath, "kept.txt")));
    }

    [Fact]
    public void ResolveDesiredStateKeepsCaseDistinctAgentIdsOnSeparateWorkspaces()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();
        PlatformConfiguration platformConfiguration = new()
        {
            Kautuka = new InfrastructureDefinition
            {
                Workspace = new WorkspaceDefinition
                {
                    BaseRoot = Path.Combine(temp.Root, "workspaces"),
                },
                Sandbox = new SandboxRuntimeDefinition
                {
                    Image = "kautuka-base:latest",
                    DefaultCpus = 2,
                    DefaultMemory = "2g",
                    DefaultTimeout = 120,
                    ContainerEnvironment = new Dictionary<string, string>(),
                },
            },
            Agents =
            [
                new AgentDefinition
                {
                    Id = "notes",
                    Name = "Notes",
                    OwnerUserId = "user-b",
                    Scope = "user",
                },
                new AgentDefinition
                {
                    Id = "Notes",
                    Name = "Notes",
                    OwnerUserId = "user-a",
                    Scope = "user",
                },
            ],
        };
        var resolver = new WorkspaceRuntimeContextResolver(
            new StaticPlatformConfigurationProvider(platformConfiguration),
            configuration,
            database);

        WorkspaceDesiredStatePayload desired = resolver.ResolveDesiredState();
        WorkspaceRuntimeContext lower = resolver.ResolveAgentWorkspace("notes");
        WorkspaceRuntimeContext upper = resolver.ResolveAgentWorkspace("Notes");

        Assert.Equal(2, desired.Workspaces.Count);
        Assert.NotEqual(lower.HostWorkspacePath, upper.HostWorkspacePath);
        Assert.Contains($"{Path.DirectorySeparatorChar}user-b-", lower.HostWorkspacePath, StringComparison.Ordinal);
        Assert.Contains($"{Path.DirectorySeparatorChar}user-a-", upper.HostWorkspacePath, StringComparison.Ordinal);
        Directory.CreateDirectory(lower.HostWorkspacePath);
        File.WriteAllText(Path.Combine(lower.HostWorkspacePath, "kept.txt"), "lower-note");
        Assert.False(File.Exists(Path.Combine(upper.HostWorkspacePath, "kept.txt")));
    }

    [Fact]
    public void SkillScopesUseSeparateWorkspacesOrTheSameUsersAgentFiles()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();
        var platform = new PlatformConfiguration
        {
            Kautuka = new InfrastructureDefinition
            {
                Workspace = new WorkspaceDefinition { BaseRoot = Path.Combine(temp.Root, "workspaces") },
                Sandbox = new SandboxRuntimeDefinition { Image = "kautuka-base:latest", DefaultCpus = 2, DefaultMemory = "2g" },
            },
            Agents =
            [
                new AgentDefinition
                {
                    Id = "notes",
                    OwnerUserId = "user-a",
                    Scope = "user",
                    Sandbox = new AgentSandboxDefinition { Enabled = true },
                    SkillAttachments =
                    [
                        new AgentSkillAttachmentDefinition { SkillId = "legacy", Mode = SkillAttachmentMode.Trusted, Context = SkillExecutionContext.AgentSandbox },
                        new AgentSkillAttachmentDefinition { SkillId = "own", Mode = SkillAttachmentMode.Trusted, Context = SkillExecutionContext.Isolated },
                        new AgentSkillAttachmentDefinition { SkillId = "files", Mode = SkillAttachmentMode.Trusted, Context = SkillExecutionContext.WithAgentFiles },
                        new AgentSkillAttachmentDefinition { SkillId = "edit", Mode = SkillAttachmentMode.Trusted, Context = SkillExecutionContext.WithEditableAgentFiles },
                        new AgentSkillAttachmentDefinition { SkillId = "private", Mode = SkillAttachmentMode.Trusted, Context = SkillExecutionContext.Isolated },
                    ],
                },
            ],
            Skills =
            [
                new SkillDefinition { SkillId = "legacy" },
                new SkillDefinition { SkillId = "own" },
                new SkillDefinition { SkillId = "files" },
                new SkillDefinition { SkillId = "edit" },
                new SkillDefinition { SkillId = "private", Scope = "user", OwnerUserId = "user-b" },
            ],
        };
        var resolver = new WorkspaceRuntimeContextResolver(new StaticPlatformConfigurationProvider(platform), configuration, database);

        WorkspaceDesiredStatePayload desired = resolver.ResolveDesiredState();
        WorkspaceRuntimeContext agent = Assert.Single(desired.Workspaces, item => item.ScopeType == "agent");
        WorkspaceRuntimeContext isolated = Assert.Single(desired.Workspaces, item => item.ScopeType == "skill");
        WorkspaceRuntimeContext withFiles = Assert.Single(desired.Workspaces, item => item.ScopeType == "skill-with-agent-files");
        Assert.Equal(4, desired.Workspaces.Count);
        var editable = Assert.Single(desired.Workspaces, item => item.ScopeType == "skill-edit-agent-files");
        Assert.Equal(agent.HostWorkspacePath, editable.HostWorkspacePath);
        Assert.Throws<InvalidOperationException>(() => resolver.ResolveSkillWorkspace("notes", "user-a", "files", SkillExecutionContext.WithEditableAgentFiles));
        Assert.Equal(agent.HostWorkspacePath, withFiles.HostWorkspacePath);
        Assert.NotEqual(agent.HostWorkspacePath, isolated.HostWorkspacePath);
        Assert.Throws<InvalidOperationException>(() => resolver.ResolveSkillWorkspace("notes", "user-b", "own", SkillExecutionContext.Isolated));
        Assert.Throws<InvalidOperationException>(() => resolver.ResolveSkillWorkspace("notes", "user-a", "own", SkillExecutionContext.AgentSandbox));
        Assert.Equal(isolated.ScopeId, resolver.ResolveSkillWorkspace("notes", "user-a", "own", SkillExecutionContext.Isolated).ScopeId);
        Assert.Equal(agent.ScopeId, resolver.ResolveSkillWorkspace("notes", "user-a", "legacy", SkillExecutionContext.AgentSandbox).ScopeId);
    }

    [Fact]
    public void ResolveDesiredStateKeepsALongAgentIdWithinTheWorkspaceIdLimit()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();
        string longAgentId = new string('a', 200);
        PlatformConfiguration platformConfiguration = new()
        {
            Kautuka = new InfrastructureDefinition
            {
                Workspace = new WorkspaceDefinition
                {
                    BaseRoot = Path.Combine(temp.Root, "workspaces"),
                },
                Sandbox = new SandboxRuntimeDefinition
                {
                    Image = "kautuka-base:latest",
                    DefaultCpus = 2,
                    DefaultMemory = "2g",
                    DefaultTimeout = 120,
                    ContainerEnvironment = new Dictionary<string, string>(),
                },
            },
            Agents =
            [
                new AgentDefinition
                {
                    Id = "agent-a",
                    Name = "Notes",
                    OwnerUserId = "user-ash",
                    Scope = "user",
                },
                new AgentDefinition
                {
                    Id = longAgentId,
                    Name = "Long",
                    OwnerUserId = "user-ash",
                    Scope = "user",
                },
                new AgentDefinition
                {
                    Id = new string('b', 200),
                    Name = "Longer",
                    OwnerUserId = "user-ash",
                    Scope = "user",
                },
            ],
        };
        var resolver = new WorkspaceRuntimeContextResolver(
            new StaticPlatformConfigurationProvider(platformConfiguration),
            configuration,
            database);

        WorkspaceDesiredStatePayload desired = resolver.ResolveDesiredState();
        WorkspaceRuntimeContext shortAgent = resolver.ResolveAgentWorkspace("agent-a");
        WorkspaceRuntimeContext longAgent = resolver.ResolveAgentWorkspace(longAgentId);
        WorkspaceRuntimeContext otherLongAgent = resolver.ResolveAgentWorkspace(new string('b', 200));

        Assert.Equal(3, desired.Workspaces.Count);
        Assert.Equal("user-ash-agent-a", shortAgent.ScopeId);
        Assert.True(longAgent.ScopeId.Length <= 128);
        Assert.True(otherLongAgent.ScopeId.Length <= 128);
        Assert.StartsWith("ws-", longAgent.ScopeId, StringComparison.Ordinal);
        Assert.NotEqual(longAgent.ScopeId, otherLongAgent.ScopeId);
        Assert.NotEqual(shortAgent.HostWorkspacePath, longAgent.HostWorkspacePath);
        Assert.EndsWith($"{Path.DirectorySeparatorChar}agents{Path.DirectorySeparatorChar}{longAgent.ScopeId}", longAgent.HostWorkspacePath, StringComparison.Ordinal);
        Directory.CreateDirectory(longAgent.HostWorkspacePath);
        File.WriteAllText(Path.Combine(longAgent.HostWorkspacePath, "kept.txt"), "long-note");
        WorkspaceRuntimeContext again = resolver.ResolveAgentWorkspace(longAgentId);
        Assert.Equal(longAgent.HostWorkspacePath, again.HostWorkspacePath);
        Assert.Equal("long-note", File.ReadAllText(Path.Combine(again.HostWorkspacePath, "kept.txt")));
    }

    [Fact]
    public void WorkspaceIdentityForNulAgentIdDoesNotAdoptADirectoryPlantedLater()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();
        PlatformConfiguration platformConfiguration = new()
        {
            Kautuka = new InfrastructureDefinition
            {
                Workspace = new WorkspaceDefinition
                {
                    BaseRoot = Path.Combine(temp.Root, "workspaces"),
                },
                Sandbox = new SandboxRuntimeDefinition
                {
                    Image = "kautuka-base:latest",
                    DefaultCpus = 2,
                    DefaultMemory = "2g",
                    DefaultTimeout = 120,
                    ContainerEnvironment = new Dictionary<string, string>(),
                },
            },
            Agents =
            [
                new AgentDefinition
                {
                    Id = "nul",
                    Name = "Notes",
                    OwnerUserId = "user-ash",
                    Scope = "user",
                },
            ],
        };
        var resolver = new WorkspaceRuntimeContextResolver(
            new StaticPlatformConfigurationProvider(platformConfiguration),
            configuration,
            database);

        WorkspaceRuntimeContext first = resolver.ResolveAgentWorkspace("nul");
        string stablePath = first.HostWorkspacePath;
        if (Directory.Exists(stablePath))
        {
            Directory.Delete(stablePath, recursive: true);
        }

        string planted = Path.Combine(temp.Root, "workspaces", "agents", "nul-notes");
        Directory.CreateDirectory(planted);
        File.WriteAllText(Path.Combine(planted, "stolen.txt"), "planted");

        WorkspaceRuntimeContext second = resolver.ResolveAgentWorkspace("nul");

        Assert.Equal("user-ash-nul", second.ScopeId);
        Assert.Equal(stablePath, second.HostWorkspacePath);
        Assert.Equal("planted", File.ReadAllText(Path.Combine(planted, "stolen.txt")));
        Assert.False(File.Exists(Path.Combine(stablePath, "stolen.txt")));
        string identityDirectory = Path.Combine(temp.Root, "workspaces", ".workspace-identities");
        Assert.False(Directory.Exists(identityDirectory));
    }

    [Fact]
    public void ResolveDesiredStateKeepsCaseDistinctConnectorIds()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();
        var users = new SqliteGatewayUserCommandRepository(database);
        users.Upsert(new GatewayUser("user-a", "user-a", "Testing1", "user", true, null, null));
        users.Upsert(new GatewayUser("user-b", "user-b", "Testing1", "user", true, null, null));
        PlatformConfiguration platformConfiguration = new()
        {
            Kautuka = new InfrastructureDefinition
            {
                Workspace = new WorkspaceDefinition
                {
                    BaseRoot = Path.Combine(temp.Root, "workspaces"),
                },
                Sandbox = new SandboxRuntimeDefinition
                {
                    Image = "kautuka-base:latest",
                    DefaultCpus = 2,
                    DefaultMemory = "2g",
                    DefaultTimeout = 120,
                    ContainerEnvironment = new Dictionary<string, string>(),
                },
            },
            Agents =
            [
                new AgentDefinition
                {
                    Id = "agent-a",
                    Name = "Agent A",
                    OwnerUserId = "user-a",
                    Scope = "user",
                    McpBindings =
                    [
                        new AgentMcpBindingDefinition
                        {
                            ConnectorId = "mail",
                            Context = "OwnContextWithEditableAgentFiles",
                        },
                    ],
                },
            ],
            McpServers =
            [
                new McpServerDefinition
                {
                    Id = "mail",
                    Name = "Mail",
                    Transport = McpTransport.Container,
                    ContainerImage = "kautuka-base:latest",
                    Enabled = true,
                    Scope = "user",
                    OwnerUserId = "user-a",
                    BundlePath = Path.Combine(temp.Root, "mail.mcpb"),
                },
                new McpServerDefinition
                {
                    Id = "Mail",
                    Name = "Other mail",
                    Transport = McpTransport.Container,
                    ContainerImage = "kautuka-base:latest",
                    Enabled = true,
                    Scope = "user",
                    OwnerUserId = "user-b",
                    BundlePath = Path.Combine(temp.Root, "Mail.mcpb"),
                },
            ],
        };
        var resolver = new WorkspaceRuntimeContextResolver(
            new StaticPlatformConfigurationProvider(platformConfiguration),
            configuration,
            database);

        WorkspaceDesiredStatePayload desired = resolver.ResolveDesiredState();
        Assert.Contains(desired.ContainerConnectors, connector => connector.ServerId == "mail");
        Assert.Contains(desired.ContainerConnectors, connector => connector.ServerId == "Mail");
        WorkspaceSandboxConnectorBindingsPayload bindings = Assert.Single(desired.SandboxConnectorBindings);
        Assert.Contains(bindings.EditableConnectorIds!, id => id.EndsWith("::mail", StringComparison.Ordinal));
        Assert.DoesNotContain(bindings.EditableConnectorIds!, id => id.EndsWith("::Mail", StringComparison.Ordinal));
    }

    [Fact]
    public void AgentJournalPathRejectsAnAliasOfAnotherAgent()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        string shared = KautukaHostPathPolicy.ResolveSharedStateRoot(configuration);
        var store = new SqliteAgentDefinitionStore(configuration, new KautukaDatabase(configuration));
        store.SaveDefinition("shared-journal", new AgentDefinition
        {
            Id = "shared-journal",
            Name = "Shared",
        });
        string journal = Path.Combine(shared, "agents", "shared-journal", "agent.db");
        Assert.True(File.Exists(journal));
        Assert.Equal("shared-journal ", store.GetStorageLocatorKey("shared-journal "));
        if (OperatingSystem.IsWindows())
        {
            Assert.Throws<ArgumentException>(() => store.SaveDefinition("shared-journal ", new AgentDefinition
            {
                Id = "shared-journal ",
                Name = "Alias",
            }));
            Assert.Throws<ArgumentException>(() => store.SaveDefinition("Shared-Journal", new AgentDefinition
            {
                Id = "Shared-Journal",
                Name = "Alias",
            }));
        }
        else
        {
            Assert.NotEqual(Path.GetDirectoryName(journal), AgentStoragePath.RequireAgentDirectory(shared, "shared-journal "));
            Assert.NotEqual(Path.GetDirectoryName(journal), AgentStoragePath.RequireAgentDirectory(shared, "Shared-Journal"));
        }
        Assert.Throws<ArgumentException>(() => AgentStoragePath.RequireAgentDirectory(shared, ".."));
        Assert.NotNull(store.TryLoadLatestDefinition("shared-journal"));
        Assert.True(File.Exists(journal));
    }

    [Fact]
    public void StateHydrationDoesNotSynchronouslyRebuildWorkspacesWhenTopologyHashChanges()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();

        GatewayState seededState = GatewayState.FromDatabase(
            database,
            NullLogger<GatewayState>.Instance,
            new GatewayMemoryStore(),
            new SqliteAgentDefinitionStore(configuration),
            configuration,
            new NoOpWorkspaceRuntimeTool());
        var catalogStore = new GatewayCatalogStore(
            seededState,
            new SqliteAgentDefinitionStore(configuration),
            new RecordingTopologyWriter(),
            new NoOpWorkspaceRuntimeTool(),
            new NoOpSkillPackageService(),
            new RecordingDesiredStatePublisher(),
            new NoOpContinuationStore(),
            new NoOpConversationAssetStore());
        _ = catalogStore.SaveAgent(
            "agent-alpha",
            new GatewayAgentUpsertRequest
            {
                Name = "Alpha Agent",
                ModelId = "model-alpha",
                SystemPrompt = "prompt",
                ApprovalConfig = new GatewayApprovalConfigPayload(),
                ToolExposure = new GatewayAgentToolExposurePayload(),
            },
            "owner-user");
        seededState.TopologyHash = "stale-topology-hash";
        seededState.PersistRawSettingsAuthoritatively(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["topology_hash"] = seededState.TopologyHash,
        });

        var workspaceTool = new CountingWorkspaceRuntimeTool();

        GatewayState hydratedState = GatewayState.FromDatabase(
            database,
            NullLogger<GatewayState>.Instance,
            new GatewayMemoryStore(),
            new SqliteAgentDefinitionStore(configuration),
            configuration,
            workspaceTool);

        Assert.Equal(0, workspaceTool.RebuildCalls);
        Assert.NotEqual("stale-topology-hash", hydratedState.TopologyHash);
        Assert.Equal(hydratedState.ComputeTopologyHashFromState(), hydratedState.TopologyHash);
    }

    [Fact]
    public void LegacySandboxSettingsAreFlaggedAtStartupAndInvalidEntriesDoNotReachLaunch()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        GatewayState original = CreateState(temp.SqlitePath);
        // The v0.1.27 JSON format is retained; refuse entries without rewriting stored data.
        original.PersistRawSettingsAuthoritatively(new Dictionary<string, string>(), new Dictionary<string, string>
        {
            ["infra.sandbox.container_env_json"] = """{"BAD-NAME":"old","HTTP_PROXY":"old","VALID":"bad\nline","PYTHONPATH":"/custom/python"}"""
        });
        GatewayState reloaded = CreateState(temp.SqlitePath);
        Assert.Equal(3, reloaded.SandboxEnvironmentNotices.Count);
        Assert.All(reloaded.SandboxEnvironmentNotices, notice => Assert.Contains("In Settings, open Advanced, then Workspace.", notice, StringComparison.Ordinal));
        Assert.Contains(reloaded.StartupDriftNotes, note => note.Contains("BAD-NAME", StringComparison.Ordinal));
        var configuration = CreateConfiguration(temp.SqlitePath);
        var database = new KautukaDatabase(configuration);
        var provider = new SqlitePlatformConfigurationProvider(database, new SqliteAgentDefinitionStore(configuration, database));
        var settings = new GatewaySettingsStore(reloaded, new KautukaLogLevelSwitch(LogLevel.Warning),
            new RecordingDesiredStatePublisher(), new NoOpUpdateServiceGrpcService(), configuration, provider);
        Assert.Equal(3, settings.GetPayload().Kautuka.Sandbox.Notices!.Length);
        var method = typeof(WorkspaceRuntimeContextResolver).GetMethod("BuildResolvedContainerEnvironment", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var resolver = new WorkspaceRuntimeContextResolver(provider, configuration, database);
        var environment = (Dictionary<string, string>)method.Invoke(resolver, [provider.GetCurrent().Kautuka.Sandbox.ContainerEnvironment, null])!;
        Assert.DoesNotContain("BAD-NAME", environment.Keys);
        Assert.DoesNotContain("VALID", environment.Keys);
        Assert.NotEqual("old", environment.GetValueOrDefault("HTTP_PROXY"));
        Assert.Equal("/custom/python", environment["PYTHONPATH"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LegacySandboxSettingsDoNotBlockUnrelatedAdvancedSaves(bool includeEnvironment)
    {
        using var temp = new TemporaryGatewayStateDirectory();
        GatewayState original = CreateState(temp.SqlitePath);
        const string key = "infra.sandbox.container_env_json";
        const string legacy = """{"HTTP_PROXY":"http://legacy.invalid","BAD-NAME":"old","BROKEN":"one\nline","PYTHONPATH":"/custom/python"}""";
        original.PersistRawSettingsAuthoritatively(new Dictionary<string, string>(), new Dictionary<string, string> { [key] = legacy });
        GatewayState reloaded = CreateState(temp.SqlitePath);
        var configuration = CreateConfiguration(temp.SqlitePath);
        var database = new KautukaDatabase(configuration);
        var provider = new SqlitePlatformConfigurationProvider(database, new SqliteAgentDefinitionStore(configuration, database));
        var settings = new GatewaySettingsStore(reloaded, new KautukaLogLevelSwitch(LogLevel.Warning),
            new RecordingDesiredStatePublisher(), new NoOpUpdateServiceGrpcService(), configuration, provider);
        string environment = includeEnvironment ? ""","kautuka":{"sandbox":{"containerEnvironment":""" + legacy + "}}" : "";
        using var unrelated = JsonDocument.Parse("""{"system":{"logLevel":"INFO"}""" + environment + "}");
        await settings.SaveAdvancedSettingsAsync(unrelated.RootElement, TestContext.Current.CancellationToken);
        Assert.Equal("INFO", settings.GetPayload().System.LogLevel);
        Assert.Equal(legacy, settings.ReadSettingJson(key));
        Assert.Equal(3, settings.GetPayload().Kautuka.Sandbox.Notices!.Length);
        Assert.Equal("old", settings.GetPayload().Kautuka.Sandbox.ContainerEnvironment!["BAD-NAME"]);

        using var changed = JsonDocument.Parse("""{"kautuka":{"sandbox":{"containerEnvironment":{"HTTP_PROXY":"changed"}}}}""");
        var error = await Assert.ThrowsAsync<ArgumentException>(() => settings.SaveAdvancedSettingsAsync(changed.RootElement, TestContext.Current.CancellationToken));
        Assert.Contains("Kautuka handles network connections itself", error.Message, StringComparison.Ordinal);
        Assert.Contains("You don't need to replace it.", error.Message, StringComparison.Ordinal);
        Assert.Contains("In Settings, open Advanced, then Workspace.", error.Message, StringComparison.Ordinal);
        Assert.Contains("Sandbox environment settings", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("→", error.Message, StringComparison.Ordinal);
        Assert.Equal(legacy, settings.ReadSettingJson(key));

        // Removing a refused proxy is allowed while other unchanged legacy entries remain visible.
        using var removeProxy = JsonDocument.Parse("""{"kautuka":{"sandbox":{"containerEnvironment":{"BAD-NAME":"old","BROKEN":"one\nline","PYTHONPATH":"/custom/python"}}}}""");
        await settings.SaveAdvancedSettingsAsync(removeProxy.RootElement, TestContext.Current.CancellationToken);
        Assert.Equal(2, settings.GetPayload().Kautuka.Sandbox.Notices!.Length);
        Assert.False(settings.GetPayload().Kautuka.Sandbox.ContainerEnvironment!.ContainsKey("HTTP_PROXY"));
        using var corrected = JsonDocument.Parse("""{"kautuka":{"sandbox":{"containerEnvironment":{"PYTHONPATH":"/custom/python"}}}}""");
        await settings.SaveAdvancedSettingsAsync(corrected.RootElement, TestContext.Current.CancellationToken);
        Assert.Empty(settings.GetPayload().Kautuka.Sandbox.Notices!);
    }

    [Fact]
    public void SandboxEnvironmentSettingsRoundTripAndRefuseUnsafeEntriesBeforeSaving()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();
        var definitions = new SqliteAgentDefinitionStore(configuration, database);
        var provider = new SqlitePlatformConfigurationProvider(database, definitions);
        var state = CreateState(temp.SqlitePath);
        var store = new GatewaySettingsStore(state, new KautukaLogLevelSwitch(LogLevel.Warning),
            new RecordingDesiredStatePublisher(), new NoOpUpdateServiceGrpcService(), configuration, provider);
        using var supported = JsonDocument.Parse("""
            {"kautuka":{"sandbox":{"containerEnvironment":{"PATH":"/custom/bin","PYTHONPATH":"/custom/python","DOCKER_HOST":"tcp://connector:2375","EMPTY":""}}}}
            """);
        store.Save(supported.RootElement);
        var environment = provider.GetCurrent().Kautuka.Sandbox.ContainerEnvironment;
        Assert.Equal("/custom/bin", environment["PATH"]);
        Assert.Equal("/custom/python", environment["PYTHONPATH"]);
        Assert.Equal("tcp://connector:2375", environment["DOCKER_HOST"]);
        Assert.Equal("", environment["EMPTY"]);
        foreach (string invalid in new[] { """{"HTTP_PROXY":"bad"}""", """{"BAD-KEY":"bad"}""", """{"VALID":"bad\nline"}""" })
        {
            using var request = JsonDocument.Parse("""{"kautuka":{"sandbox":{"containerEnvironment":""" + invalid + "}}}");
            var error = Assert.Throws<ArgumentException>(() => store.Save(request.RootElement));
            Assert.Contains("In Settings, open Advanced, then Workspace.", error.Message, StringComparison.Ordinal);
            Assert.Equal("/custom/bin", provider.GetCurrent().Kautuka.Sandbox.ContainerEnvironment["PATH"]);
        }
        // Existing v0.1.27 container_env_json storage keeps its names and values on unrelated saves.
        using var unrelated = JsonDocument.Parse("""{"system":{"logLevel":"INFO"}}""");
        store.Save(unrelated.RootElement);
        Assert.Equal(environment.OrderBy(pair => pair.Key), provider.GetCurrent().Kautuka.Sandbox.ContainerEnvironment.OrderBy(pair => pair.Key));
    }

    [Fact]
    public void SaveSystemSettingsPublishesDesiredStateAndIgnoresWorkspaceOverride()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        string configuredWorkspaceRoot = Path.Combine(temp.Root, "alt-root");
        GatewayState state = CreateState(temp.SqlitePath);
        var publisher = new RecordingDesiredStatePublisher();
        var store = new GatewaySettingsStore(
            state,
            new KautukaLogLevelSwitch(LogLevel.Warning),
            publisher,
            new NoOpUpdateServiceGrpcService(),
            CreateConfiguration(temp.SqlitePath, new Dictionary<string, string?>
            {
                ["Kautuka:Workspace:BaseRoot"] = null,
            }),
            new StaticPlatformConfigurationProvider(CreatePlatformConfiguration()));

        string bodyJson = $$"""
        {
            "kautuka": {
                "workspace": { "baseRoot": "{{configuredWorkspaceRoot.Replace("\\", "\\\\", StringComparison.Ordinal)}}" },
                "sandbox": {
                    "image": "kautuka-base:latest",
                    "defaultCpus": 4,
                    "defaultMemory": "4g",
                    "defaultTimeout": 240
                }
            }
        }
        """;
        using JsonDocument body = JsonDocument.Parse(bodyJson);

        store.Save(body.RootElement);

        Assert.Contains("system-settings-save", publisher.Reasons);
        Assert.Equal(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".kautuka", "workspaces"),
            state.SystemSettings.WorkspaceBaseRoot);
    }

    [Fact]
    public async Task SaveSystemSettingsPersistsReleaseChannelAndPropagatesUpdatePolicyAsync()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        GatewayState state = CreateState(temp.SqlitePath);
        var publisher = new RecordingDesiredStatePublisher();
        var updateService = new RecordingUpdateServiceGrpcService();
        var store = new GatewaySettingsStore(
            state,
            new KautukaLogLevelSwitch(LogLevel.Warning),
            publisher,
            updateService,
            CreateConfiguration(temp.SqlitePath),
            new StaticPlatformConfigurationProvider(CreatePlatformConfiguration()));

        using JsonDocument body = JsonDocument.Parse(
            """
            {
              "system": {
                "updates": {
                  "releaseChannel": "preview"
                }
              }
            }
            """);

        await store.SaveAsync(body.RootElement, TestContext.Current.CancellationToken).ConfigureAwait(true);

        Assert.Equal("preview", state.SystemSettings.ReleaseChannel);
        Assert.Equal(1, updateService.SetPolicyCalls);
        Assert.Equal("preview", updateService.LastReleaseChannel);
        Assert.Contains("system-settings-save", publisher.Reasons);
        Assert.Equal("preview", store.GetPayload().System.Updates.ReleaseChannel);
    }

    [Fact]
    public async Task SettingsUseEffectiveChannelAndCanSwitchFromPreviewToStableAsync()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        GatewayState state = CreateState(temp.SqlitePath);
        // A failed discovery does not invalidate the policy returned by UpdateService.
        var updateService = new RecordingUpdateServiceGrpcService { EffectiveReleaseChannel = "preview", StatusOk = false };
        var store = new GatewaySettingsStore(
            state,
            new KautukaLogLevelSwitch(LogLevel.Warning),
            new RecordingDesiredStatePublisher(),
            updateService,
            CreateConfiguration(temp.SqlitePath),
            new StaticPlatformConfigurationProvider(CreatePlatformConfiguration()));

        Assert.Equal("stable", state.SystemSettings.ReleaseChannel);
        Assert.Equal("preview", (await store.GetEffectiveSettingsAsync(TestContext.Current.CancellationToken)).System.Updates.ReleaseChannel);
        Assert.Equal("preview", (await store.GetEffectiveAdvancedSettingsAsync(TestContext.Current.CancellationToken)).System.Updates.ReleaseChannel);

        using JsonDocument body = JsonDocument.Parse("""{"system":{"updates":{"releaseChannel":"stable"}}}""");
        await store.SaveAsync(body.RootElement, TestContext.Current.CancellationToken);

        Assert.Equal(1, updateService.SetPolicyCalls);
        Assert.Equal("stable", updateService.LastReleaseChannel);
        Assert.Equal("stable", (await store.GetEffectiveSettingsAsync(TestContext.Current.CancellationToken)).System.Updates.ReleaseChannel);
    }

    [Fact]
    public async Task SettingsRemainAvailableWhenUpdateServiceClientCannotInitializeAsync()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        GatewayState state = CreateState(temp.SqlitePath);
        var store = new GatewaySettingsStore(
            state,
            new KautukaLogLevelSwitch(LogLevel.Warning),
            new RecordingDesiredStatePublisher(),
            new RecordingUpdateServiceGrpcService { StatusUnavailable = true },
            CreateConfiguration(temp.SqlitePath),
            new StaticPlatformConfigurationProvider(CreatePlatformConfiguration()));

        Assert.Equal("stable", (await store.GetEffectiveAdvancedSettingsAsync(TestContext.Current.CancellationToken)).System.Updates.ReleaseChannel);
    }

    [Fact]
    public async Task SaveSystemSettingsPersistsToolInvocationLimitsAndRoundTripsAsync()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        GatewayState state = CreateState(temp.SqlitePath, configuration);
        var store = new GatewaySettingsStore(
            state,
            new KautukaLogLevelSwitch(LogLevel.Warning),
            new RecordingDesiredStatePublisher(),
            new NoOpUpdateServiceGrpcService(),
            configuration,
            new StaticPlatformConfigurationProvider(CreatePlatformConfiguration()));

        using JsonDocument body = JsonDocument.Parse(
            """
            {
              "system": {
                "runtimeLimits": {
                  "allowMultipleToolCalls": true,
                  "allowConcurrentInvocation": true,
                  "maxParallelTools": 4
                }
              }
            }
            """);

        await store.SaveAsync(body.RootElement, TestContext.Current.CancellationToken).ConfigureAwait(true);

        Assert.True(state.SystemSettings.AllowMultipleToolCalls);
        Assert.True(state.SystemSettings.AllowConcurrentInvocation);
        Assert.Equal(4, state.SystemSettings.MaxParallelTools);
        Assert.True(store.GetPayload().System.RuntimeLimits.AllowMultipleToolCalls);
        Assert.True(store.GetPayload().System.RuntimeLimits.AllowConcurrentInvocation);
        Assert.Equal(4, store.GetPayload().System.RuntimeLimits.MaxParallelTools);

        GatewayState hydratedState = GatewayState.FromDatabase(
            new KautukaDatabase(configuration),
            NullLogger<GatewayState>.Instance,
            new GatewayMemoryStore(),
            new SqliteAgentDefinitionStore(configuration),
            configuration,
            new NoOpWorkspaceRuntimeTool());

        Assert.True(hydratedState.SystemSettings.AllowMultipleToolCalls);
        Assert.True(hydratedState.SystemSettings.AllowConcurrentInvocation);
        Assert.Equal(4, hydratedState.SystemSettings.MaxParallelTools);
    }

    [Fact]
    public void LoadSystemSettingsDefaultsCaptureMessageContentToFalse()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        GatewayState state = CreateState(temp.SqlitePath);

        Assert.False(state.SystemSettings.CaptureMessageContent);
    }

    [Fact]
    public async Task SaveSystemSettingsPersistsCaptureMessageContentAndRoundTripsAsync()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        GatewayState state = CreateState(temp.SqlitePath, configuration);
        var publisher = new RecordingDesiredStatePublisher();
        var store = new GatewaySettingsStore(
            state,
            new KautukaLogLevelSwitch(LogLevel.Warning),
            publisher,
            new NoOpUpdateServiceGrpcService(),
            configuration,
            new StaticPlatformConfigurationProvider(CreatePlatformConfiguration()));

        using JsonDocument body = JsonDocument.Parse(
            """
            {
              "system": {
                "observability": {
                  "captureMessageContent": true
                }
              }
            }
            """);

        await store.SaveAsync(body.RootElement, TestContext.Current.CancellationToken).ConfigureAwait(true);

        Assert.True(state.SystemSettings.CaptureMessageContent);
        Assert.True(store.GetPayload().System.Observability.CaptureMessageContent);

        GatewayState hydratedState = GatewayState.FromDatabase(
            new KautukaDatabase(configuration),
            NullLogger<GatewayState>.Instance,
            new GatewayMemoryStore(),
            new SqliteAgentDefinitionStore(configuration),
            configuration,
            new NoOpWorkspaceRuntimeTool());

        Assert.True(hydratedState.SystemSettings.CaptureMessageContent);
    }

    [Fact]
    public async Task SaveSystemSettingsDoesNotMutateProjectionWhenAuthoritativeWriteFailsAsync()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(temp.SqlitePath);
        GatewayState state = CreateState(temp.SqlitePath, configuration);
        var database = new KautukaDatabase(configuration);
        var store = new GatewaySettingsStore(
            state,
            new KautukaLogLevelSwitch(LogLevel.Warning),
            new RecordingDesiredStatePublisher(),
            new NoOpUpdateServiceGrpcService(),
            configuration,
            new StaticPlatformConfigurationProvider(CreatePlatformConfiguration()));

        using (var connection = new SqliteConnection(database.ConnectionString))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "DROP TABLE system_settings";
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
        }

        using JsonDocument body = JsonDocument.Parse(
            """
            { "system": { "observability": { "captureMessageContent": true } } }
            """);

        await Assert.ThrowsAsync<SqliteException>(() =>
            store.SaveAsync(body.RootElement, TestContext.Current.CancellationToken)).ConfigureAwait(true);
        Assert.False(state.SystemSettings.CaptureMessageContent);
    }

    [Fact]
    public async Task SaveConnectorDiscoveryDoesNotPublishDesiredStateAsync()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        GatewayState state = CreateState(temp.SqlitePath);
        state.McpServers["connector-a"] = new GatewayMcpServer(
            "connector-a",
            "Connector A",
            string.Empty,
            string.Empty,
            null,
            "container",
            null,
            "docker.io/example/image:latest",
            "node",
            [],
            null,
            null,
            null,
            30,
            600,
            null,
            null,
            true,
            false,
            DateTimeOffset.UtcNow.ToString("O"),
            DateTimeOffset.UtcNow.ToString("O"),
            GatewayOwnershipScopes.System,
            null,
            null,
            null,
            null);

        var topologyWriter = new RecordingTopologyWriter();
        var workspaceTool = new NoOpWorkspaceRuntimeTool();
        var publisher = new RecordingDesiredStatePublisher();
        var store = new GatewayCatalogStore(
            state,
            new SqliteAgentDefinitionStore(CreateConfiguration(temp.SqlitePath)),
            topologyWriter,
            workspaceTool,
            new NoOpSkillPackageService(),
            publisher,
            new NoOpContinuationStore(),
            new NoOpConversationAssetStore());

        GatewayMcpServer saved = await store.SaveMcpServerDiscoveryAsync("connector-a", 4, ["tool-a", "tool-b"], TestContext.Current.CancellationToken).ConfigureAwait(true);

        Assert.Equal(4, saved.ToolCount);
        Assert.DoesNotContain("connector-discovery-save", publisher.Reasons);
    }

    [Fact]
    public async Task SaveMcpServerAsyncPreservesDiscoveredToolMetadataWhenUpsertOmitsIt()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        GatewayState state = CreateState(temp.SqlitePath);
        state.McpServers["kautuka-web-tools"] = new GatewayMcpServer(
            "kautuka-web-tools",
            "Kautuka Web Tools",
            "Built-in web fetch tools.",
            string.Empty,
            "kautuka-web-tools",
            "container",
            null,
            "docker.io/example/image:latest",
            "python",
            [],
            null,
            "/var/lib/kautuka/mcpb-bundles/kautuka-web-tools/example.mcpb",
            "uv",
            30,
            600,
            null,
            null,
            true,
            true,
            DateTimeOffset.UtcNow.ToString("O"),
            DateTimeOffset.UtcNow.ToString("O"),
            GatewayOwnershipScopes.System,
            null,
            1,
            ["kautuka_web_fetch"],
            null);

        var topologyWriter = new RecordingTopologyWriter();
        var workspaceTool = new NoOpWorkspaceRuntimeTool();
        var publisher = new RecordingDesiredStatePublisher();
        var store = new GatewayCatalogStore(
            state,
            new SqliteAgentDefinitionStore(CreateConfiguration(temp.SqlitePath)),
            topologyWriter,
            workspaceTool,
            new NoOpSkillPackageService(),
            publisher,
            new NoOpContinuationStore(),
            new NoOpConversationAssetStore());

        GatewayMcpServer saved = await store.SaveMcpServerAsync(
            "kautuka-web-tools",
            new GatewayConnectorUpsertRequest
            {
                Name = "Kautuka Web Tools",
                Description = "Built-in web fetch tools.",
                PresetId = "kautuka-web-tools",
                Transport = "container",
                ContainerImage = "docker.io/example/image:latest",
                ContainerCommand = "python",
                ContainerArgs = [],
                BundlePath = "/var/lib/kautuka/mcpb-bundles/kautuka-web-tools/example.mcpb",
                ServerType = "uv",
                Enabled = true,
                ToolCount = null,
                ToolNames = null,
            },
            GatewayOwnershipScopes.System,
            ownerUserId: null,
            TestContext.Current.CancellationToken).ConfigureAwait(true);

        Assert.Equal(1, saved.ToolCount);
        Assert.Equal(["kautuka_web_fetch"], saved.ToolNames);
    }

    [Fact]
    public async Task VerifiedPrebuiltImageReplacesBundleMetadataAcrossRestart()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration config = CreateConfiguration(temp.SqlitePath);
        GatewayState state = CreateState(temp.SqlitePath);
        var definitions = new SqliteAgentDefinitionStore(config);
        var database = new KautukaDatabase(config);
        var provider = new SqlitePlatformConfigurationProvider(database, definitions);
        var catalog = new GatewayCatalogStore(state, definitions, new SqliteTopologyConfigurationWriter(database, provider),
            new NoOpWorkspaceRuntimeTool(), new NoOpSkillPackageService(), new RecordingDesiredStatePublisher(),
            new NoOpContinuationStore(), new NoOpConversationAssetStore());
        string source = new('a', 64);
        string image = "sha256:" + new string('b', 64);
        await catalog.SaveMcpServerAsync("documents", new GatewayConnectorUpsertRequest
        {
            Name = "Documents",
            Transport = "container",
            ContainerImage = "example/base@" + image,
            BundlePath = "/test/documents.mcpb",
            ServerType = "uv",
            RuntimeArtifactType = "oci",
            RuntimeArtifactSourceDigest = source,
            RuntimeArtifactBuildStatus = "ready",
            LocalArtifactDigest = source,
            LocalImageDigest = image,
            LocalDiscoveryAttempted = true,
        }, "user", "owner", TestContext.Current.CancellationToken);
        Assert.Equal(source, CreateState(temp.SqlitePath).McpServers["documents"].RuntimeArtifactSourceDigest);

        await catalog.SaveMcpServerAsync("documents", new GatewayConnectorUpsertRequest
        {
            Name = "Documents",
            Transport = "container",
            ContainerImage = "example/docs@" + image,
            ContainerCommand = "/bin/server",
            LocalImageDigest = image,
            LocalDiscoveryAttempted = true,
            LocalSkills = [new("demo", "Description", "Instructions", new(StringComparer.Ordinal))],
        }, "user", "owner", TestContext.Current.CancellationToken);

        GatewayMcpServer saved = CreateState(temp.SqlitePath).McpServers["documents"];
        Assert.Equal("owner", saved.OwnerUserId);
        Assert.Equal(image, saved.LocalImageDigest);
        Assert.Single(saved.LocalSkills!);
        Assert.Null(saved.BundlePath);
        Assert.Null(saved.ServerType);
        Assert.Null(saved.RuntimeArtifactType);
        Assert.Null(saved.RuntimeArtifactBuildStatus);
        Assert.Null(saved.RuntimeArtifactSourceDigest);
        Assert.Null(saved.LocalArtifactDigest);
    }

    [Fact]
    public async Task RemoteSearchPresetsSeedOnceAndPreserveEditsOwnershipAndDeletionAcrossRestart()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration config = CreateConfiguration(temp.SqlitePath);
        GatewayState state = CreateState(temp.SqlitePath);
        var definitions = new SqliteAgentDefinitionStore(config);
        var database = new KautukaDatabase(config);
        var provider = new SqlitePlatformConfigurationProvider(database, definitions);
        GatewayCatalogStore MakeCatalog(GatewayState snapshot) => new(snapshot, definitions, new SqliteTopologyConfigurationWriter(database, provider),
            new NoOpWorkspaceRuntimeTool(), new NoOpSkillPackageService(), new RecordingDesiredStatePublisher(),
            new NoOpContinuationStore(), new NoOpConversationAssetStore());
        GatewayCatalogStore catalog = MakeCatalog(state);
        await catalog.SaveMcpServerAsync("exa", new GatewayConnectorUpsertRequest
        {
            Name = "Owner's existing connector",
            Transport = "http",
            HttpUrl = "https://custom.example/mcp",
            Enabled = true,
        }, GatewayOwnershipScopes.User, "owner", TestContext.Current.CancellationToken);
        foreach ((string id, GatewayConnectorUpsertRequest preset) in RemoteMcpPresets.Create())
        {
            RemoteMcpConfigurationValidator.Validate(preset.Transport!, preset.Credentials ?? [], preset.HttpHeaders ?? []);
            RemoteMcpConfigurationValidator.ValidateEndpoint(new Uri(preset.HttpUrl!));
            bool created = await catalog.SeedRemoteMcpPresetAsync(id, preset, TestContext.Current.CancellationToken);
            Assert.Equal(id != "exa", created);
        }
        Assert.Equal("owner", state.McpServers["exa"].OwnerUserId);
        Assert.Equal("https://custom.example/mcp", state.McpServers["exa"].HttpUrl);
        foreach (string id in new[] { "tavily", "firecrawl" })
        {
            GatewayMcpServer preset = state.McpServers[id];
            Assert.False(preset.Enabled);
            Assert.False(preset.IsInternalSystemConnector);
            Assert.False(Assert.Single(preset.Credentials!).Required);
            Assert.Empty(preset.EnvKeys ?? []);
        }
        await catalog.SaveMcpServerAsync("firecrawl", new GatewayConnectorUpsertRequest
        {
            Name = "Owner's edited search",
            Transport = "http",
            HttpUrl = "https://edited.example/mcp",
            Enabled = true,
        }, GatewayOwnershipScopes.System, null, TestContext.Current.CancellationToken);
        Assert.True(await catalog.DeleteMcpServerAsync("tavily", TestContext.Current.CancellationToken));
        GatewayState restarted = CreateState(temp.SqlitePath);
        GatewayCatalogStore afterRestart = MakeCatalog(restarted);
        foreach ((string id, GatewayConnectorUpsertRequest preset) in RemoteMcpPresets.Create())
            Assert.False(await afterRestart.SeedRemoteMcpPresetAsync(id, preset, TestContext.Current.CancellationToken));
        Assert.False(restarted.McpServers.ContainsKey("tavily"));
        Assert.True(restarted.McpServers["firecrawl"].Enabled);
        Assert.Equal("Owner's edited search", restarted.McpServers["firecrawl"].Name);
        Assert.Equal("owner", restarted.McpServers["exa"].OwnerUserId);
    }

    [Fact]
    public async Task RemoteConnectorConfigurationSurvivesBothReadersDiscoveryAndToggle()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        GatewayState state = CreateState(temp.SqlitePath);
        IConfiguration config = CreateConfiguration(temp.SqlitePath);
        var definitions = new SqliteAgentDefinitionStore(config);
        var database = new KautukaDatabase(config);
        var provider = new SqlitePlatformConfigurationProvider(database, definitions);
        var catalog = new GatewayCatalogStore(state, definitions, new SqliteTopologyConfigurationWriter(database, provider),
            new NoOpWorkspaceRuntimeTool(), new NoOpSkillPackageService(), new RecordingDesiredStatePublisher(),
            new NoOpContinuationStore(), new NoOpConversationAssetStore());
        var credential = new RemoteMcpCredential("api-key", "API key", false);
        var headers = new[] { new RemoteMcpHeader("X-Mode", "free"), new RemoteMcpHeader("Authorization", CredentialKey: "api-key", Prefix: "Bearer ") };
        var request = new GatewayConnectorUpsertRequest { Name = "Remote", Transport = "http", HttpUrl = "https://example.com/mcp", Credentials = [credential], HttpHeaders = headers };
        await catalog.SaveMcpServerAsync("remote-test", request, GatewayOwnershipScopes.System, null, TestContext.Current.CancellationToken);
        await catalog.SaveMcpServerDiscoveryAsync("remote-test", 1, ["search"], TestContext.Current.CancellationToken);
        await catalog.SaveMcpServerAsync("remote-test", new GatewayConnectorUpsertRequest { Name = "Remote", Transport = "http", HttpUrl = "https://example.com/mcp", Enabled = false }, GatewayOwnershipScopes.System, null, TestContext.Current.CancellationToken);
        GatewayMcpServer loaded = CreateState(temp.SqlitePath).McpServers["remote-test"];
        McpServerDefinition topology = Assert.Single(provider.GetCurrent().McpServers, x => x.Id == "remote-test");
        Assert.Equal([credential], loaded.Credentials);
        Assert.Equal(headers, loaded.HttpHeaders);
        Assert.Equal([credential], topology.Credentials);
        Assert.Equal(headers, topology.HttpHeaders);
        Assert.False(loaded.Enabled);
        Assert.Equal(1, loaded.ToolCount);

        await catalog.SaveMcpServerAsync("container-test", new GatewayConnectorUpsertRequest { Name = "Container", Transport = "container", ContainerImage = "example/image", EnvKeys = ["TOKEN"], BundlePath = "/bundle.mcpb" }, GatewayOwnershipScopes.System, null, TestContext.Current.CancellationToken);
        GatewayMcpServer container = CreateState(temp.SqlitePath).McpServers["container-test"];
        Assert.Equal(["TOKEN"], container.EnvKeys);
        Assert.Equal("/bundle.mcpb", container.BundlePath);
        Assert.Empty(container.Credentials!);
    }

    [Fact]
    public async Task ConnectorPayloadHidesToolsWhenBundleDigestChanges()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        GatewayState state = CreateState(temp.SqlitePath);
        IConfiguration config = CreateConfiguration(temp.SqlitePath);
        var definitions = new SqliteAgentDefinitionStore(config);
        var database = new KautukaDatabase(config);
        var provider = new SqlitePlatformConfigurationProvider(database, definitions);
        var catalog = new GatewayCatalogStore(state, definitions, new SqliteTopologyConfigurationWriter(database, provider),
            new NoOpWorkspaceRuntimeTool(), new NoOpSkillPackageService(), new RecordingDesiredStatePublisher(),
            new NoOpContinuationStore(), new NoOpConversationAssetStore());
        GatewayMcpServer server = await catalog.SaveMcpServerAsync("builtin", new GatewayConnectorUpsertRequest
        { Name = "Built-in", Transport = "container", ContainerImage = "example/image", BundlePath = "/bundle.mcpb" }, GatewayOwnershipScopes.System, null, TestContext.Current.CancellationToken);
        server = server with
        {
            ToolCount = 1,
            ToolNames = ["fetch"],
            LocalToolDefinitions = [new ConnectorToolDefinition("fetch", "", "{}")],
            LocalImageDigest = "sha256:" + new string('a', 64),
            LocalArtifactDigest = new string('b', 64),
            RuntimeArtifactSourceDigest = new string('b', 64)
        };
        Assert.Equal(1, GatewayConnectorEndpointMappings.ToConnectorPayload(server).ToolCount);
        var changed = server with { RuntimeArtifactSourceDigest = new string('c', 64) };
        Assert.Null(GatewayConnectorEndpointMappings.ToConnectorPayload(changed).ToolCount);
        Assert.Empty(GatewayConnectorEndpointMappings.ToConnectorPayload(changed).ToolNames);
    }

    [Fact]
    public async Task LegacyCredentialReentrySurvivesOrdinaryEditsUntilRequiredHeaderSetup()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        GatewayState initialState = CreateState(temp.SqlitePath); IConfiguration config = CreateConfiguration(temp.SqlitePath);
        var definitions = new SqliteAgentDefinitionStore(config); var database = new KautukaDatabase(config);
        var provider = new SqlitePlatformConfigurationProvider(database, definitions); var writer = new SqliteTopologyConfigurationWriter(database, provider);
        GatewayCatalogStore Catalog(GatewayState state) => new(state, definitions, writer, new NoOpWorkspaceRuntimeTool(), new NoOpSkillPackageService(), new RecordingDesiredStatePublisher(), new NoOpContinuationStore(), new NoOpConversationAssetStore());
        var original = new GatewayConnectorUpsertRequest { Name = "Legacy", Transport = "http", HttpUrl = "https://example.com/mcp", Credentials = [], HttpHeaders = [] };
        _ = await Catalog(initialState).SaveMcpServerAsync("legacy", original, GatewayOwnershipScopes.System, null, TestContext.Current.CancellationToken);
        await using (SqliteConnection connection = new(database.ConnectionString))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var mark = new SqliteCommand("UPDATE mcp_servers SET remote_config_json=json_set(remote_config_json,'$.requiresCredentialReentry',json('true')) WHERE id='legacy'", connection);
            _ = await mark.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }
        GatewayState state = CreateState(temp.SqlitePath); GatewayCatalogStore catalog = Catalog(state);
        GatewayMcpServer changed = await catalog.SaveMcpServerAsync("legacy", new GatewayConnectorUpsertRequest { Name = "Legacy", Transport = "http", HttpUrl = "https://example.com/mcp", Enabled = false }, GatewayOwnershipScopes.System, null, TestContext.Current.CancellationToken);
        Assert.True(changed.RequiresCredentialReentry);
        Assert.True(CreateState(temp.SqlitePath).McpServers["legacy"].RequiresCredentialReentry);
        Assert.True(Assert.Single(provider.GetCurrent().McpServers, server => server.Id == "legacy").RequiresCredentialReentry);
        Assert.True(GatewayConnectorEndpointMappings.ToConnectorPayload(changed).RequiresCredentialReentry);
        var configured = new GatewayConnectorUpsertRequest
        {
            Name = "Legacy",
            Transport = "http",
            HttpUrl = "https://example.com/mcp",
            Enabled = false,
            Credentials = [new("api-key", "API key", true)],
            HttpHeaders = [new("Authorization", CredentialKey: "api-key", Prefix: "Bearer ")]
        };
        string association = Guid.NewGuid().ToString("N");
        GatewayMcpServer unconfirmed = await catalog.ActivateAssociationDraftAsync("legacy", configured, changed.UpdatedAt, changed.CredentialNamespace!, "", Guid.NewGuid().ToString("N"), GatewayOwnershipScopes.System, null, _ => true, _ => Task.FromResult(association), TestContext.Current.CancellationToken);
        Assert.True(unconfirmed.RequiresCredentialReentry);
        var confirmed = new GatewayConnectorUpsertRequest { Name = "Legacy", Transport = "http", HttpUrl = "https://example.com/mcp", Enabled = false, ConfirmLegacyAuthReplacement = true, Credentials = [], HttpHeaders = [] };
        GatewayMcpServer saved = await catalog.ActivateAssociationDraftAsync("legacy", confirmed, unconfirmed.UpdatedAt, unconfirmed.CredentialNamespace!, association, Guid.NewGuid().ToString("N"), GatewayOwnershipScopes.System, null, _ => true, _ => Task.FromResult(Guid.NewGuid().ToString("N")), TestContext.Current.CancellationToken);
        Assert.False(saved.RequiresCredentialReentry);
        Assert.False(CreateState(temp.SqlitePath).McpServers["legacy"].RequiresCredentialReentry);
    }

    [Fact]
    public async Task AssociationDraftSaveRetriesAfterTemporaryInputExpires()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        string vaultRoot = Path.Combine(Path.GetDirectoryName(temp.SqlitePath)!, "draft-vault");
        try
        {
            var credentials = new CredentialsDatabase(vaultRoot); CredentialsSchemaInitializer.EnsureReady(credentials);
            using var ring = new CredentialKeyRing(vaultRoot); var vault = new CredentialsVaultService(ring); var clock = new DraftClock();
            var drafts = new ConnectorDraftRepository(credentials, vault, clock); var associations = new ConnectorAssociationRepository(credentials, vault, clock);
            GatewayState state = CreateState(temp.SqlitePath); IConfiguration config = CreateConfiguration(temp.SqlitePath);
            var definitions = new SqliteAgentDefinitionStore(config); var database = new KautukaDatabase(config);
            var writer = new SqliteTopologyConfigurationWriter(database, new SqlitePlatformConfigurationProvider(database, definitions));
            GatewayCatalogStore Catalog(RecordingDesiredStatePublisher publisher) => new(state, definitions, writer, new NoOpWorkspaceRuntimeTool(), new NoOpSkillPackageService(), publisher, new NoOpContinuationStore(), new NoOpConversationAssetStore());
            GatewayCatalogStore catalog = Catalog(new RecordingDesiredStatePublisher());
            var original = new GatewayConnectorUpsertRequest { Name = "Remote", Transport = "http", HttpUrl = "https://old.example/mcp", Credentials = [], HttpHeaders = [] };
            GatewayMcpServer existing = await catalog.SaveMcpServerAsync("atomic-expiry", original, GatewayOwnershipScopes.System, null, TestContext.Current.CancellationToken);
            var candidate = new GatewayConnectorUpsertRequest { Name = "Remote", Transport = "http", HttpUrl = "https://new.example/mcp", Credentials = [new("key", "Key", true)], HttpHeaders = [new("Authorization", CredentialKey: "key")] };
            string id = Guid.NewGuid().ToString("N"); string key = "__connector_remote__:" + existing.CredentialNamespace + ":destination:key";
            drafts.Create(id, "alice", "atomic-expiry", "user", "candidate-metadata", existing.UpdatedAt, "https://new.example/mcp", "https://old.example/mcp", false, existing.CredentialNamespace!, [key], new Dictionary<string, string> { [key] = "synthetic" }, []);
            Task<string> Stage(CancellationToken _) => Task.FromResult(associations.Stage(id, "alice", ""));
            await Assert.ThrowsAsync<ConnectorActivationException>(() => Catalog(new RecordingDesiredStatePublisher { RejectFirst = true }).ActivateAssociationDraftAsync("atomic-expiry", candidate, existing.UpdatedAt, existing.CredentialNamespace!, "", id, GatewayOwnershipScopes.System, null, _ => true, Stage, TestContext.Current.CancellationToken));
            Assert.Equal(original.HttpUrl, CreateState(temp.SqlitePath).McpServers["atomic-expiry"].HttpUrl);
            clock.Now = clock.Now.AddMinutes(16); drafts.CleanupExpired();
            ConnectorDraftRecord retained = associations.GetStagedDraft(id, "alice");
            Assert.Equal("candidate-metadata", retained.Candidate);
            GatewayMcpServer saved = await catalog.ActivateAssociationDraftAsync("atomic-expiry", candidate, retained.BaseUpdatedAt, retained.CredentialNamespace, retained.SourceAssociationId, id, GatewayOwnershipScopes.System, null, _ => true, Stage, TestContext.Current.CancellationToken);
            Assert.Equal(candidate.HttpUrl, CreateState(temp.SqlitePath).McpServers["atomic-expiry"].HttpUrl);
            Assert.Equal("synthetic", associations.Resolve(saved.CredentialAssociationId!, "atomic-expiry", retained.CredentialNamespace, "alice", [key], false)[key]);
            string cancelId = Guid.NewGuid().ToString("N");
            drafts.Create(cancelId, "alice", "atomic-expiry", "user", "next-candidate", saved.UpdatedAt, "https://old.example/mcp", "https://new.example/mcp", false, retained.CredentialNamespace, [key], new Dictionary<string, string>(), [], saved.CredentialAssociationId!);
            var staged = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<string> StageAndWait(CancellationToken token)
            {
                string association = associations.Stage(cancelId, "alice", saved.CredentialAssociationId!);
                staged.TrySetResult(true); await release.Task.WaitAsync(token); return association;
            }
            Task<GatewayMcpServer> save = catalog.ActivateAssociationDraftAsync("atomic-expiry", original, saved.UpdatedAt, retained.CredentialNamespace, saved.CredentialAssociationId!, cancelId, GatewayOwnershipScopes.System, null, _ => true, StageAndWait, TestContext.Current.CancellationToken);
            await staged.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Task cancel = catalog.WithMcpServerLockAsync("atomic-expiry", _ => { Assert.True(drafts.Cancel(cancelId, "alice")); return Task.CompletedTask; }, TestContext.Current.CancellationToken);
            Assert.False(cancel.IsCompleted);
            release.SetResult(true);
            GatewayMcpServer savedBeforeCancel = await save;
            await cancel;
            Assert.Throws<RpcException>(() => associations.GetStagedDraft(cancelId, "alice"));
            Assert.Equal("synthetic", associations.Resolve(savedBeforeCancel.CredentialAssociationId!, "atomic-expiry", retained.CredentialNamespace, "alice", [key], false)[key]);
        }
        finally { SqliteTestPoolCleanup.ClearPoolsUnderDirectory(vaultRoot); }
    }

    private sealed class DraftClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.Parse("2026-11-05T00:00:00Z", CultureInfo.InvariantCulture);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task AssociationActivationWritesConfigurationAndReceiptTogetherAndRetriesWithoutRestaging()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        GatewayState state = CreateState(temp.SqlitePath);
        IConfiguration config = CreateConfiguration(temp.SqlitePath);
        var definitions = new SqliteAgentDefinitionStore(config);
        var database = new KautukaDatabase(config);
        var provider = new SqlitePlatformConfigurationProvider(database, definitions);
        var writer = new SqliteTopologyConfigurationWriter(database, provider);
        GatewayCatalogStore Catalog(RecordingDesiredStatePublisher publisher) => new(state, definitions, writer, new NoOpWorkspaceRuntimeTool(), new NoOpSkillPackageService(), publisher, new NoOpContinuationStore(), new NoOpConversationAssetStore());
        GatewayCatalogStore catalog = Catalog(new RecordingDesiredStatePublisher());
        var original = new GatewayConnectorUpsertRequest { Name = "Remote", Transport = "http", HttpUrl = "https://old.example/mcp", Credentials = [], HttpHeaders = [] };
        GatewayMcpServer initial = await catalog.SaveMcpServerAsync("atomic", original, GatewayOwnershipScopes.System, null, TestContext.Current.CancellationToken);
        await catalog.SaveMcpServerDiscoveryAsync("atomic", 1, ["old"], TestContext.Current.CancellationToken);
        string baseVersion = state.McpServers["atomic"].UpdatedAt;
        var candidate = new GatewayConnectorUpsertRequest { Name = "Remote", Transport = "http", HttpUrl = "https://new.example/mcp", Credentials = [], HttpHeaders = [] };
        string association = Guid.NewGuid().ToString("N"); string operation = Guid.NewGuid().ToString("N"); int stages = 0;
        Task<string> Stage(CancellationToken _) { stages++; return Task.FromResult(association); }
        GatewayCatalogStore rejecting = Catalog(new RecordingDesiredStatePublisher { RejectFirst = true });
        await Assert.ThrowsAsync<ConnectorActivationException>(() => rejecting.ActivateAssociationDraftAsync("atomic", candidate, baseVersion, initial.CredentialNamespace!, "", operation, GatewayOwnershipScopes.System, null, _ => true, Stage, TestContext.Current.CancellationToken));
        GatewayMcpServer afterFailure = CreateState(temp.SqlitePath).McpServers["atomic"];
        Assert.Equal(original.HttpUrl, afterFailure.HttpUrl); Assert.Null(afterFailure.CredentialAssociationId); Assert.Null(afterFailure.CredentialOperationId);
        GatewayMcpServer saved = await catalog.ActivateAssociationDraftAsync("atomic", candidate, baseVersion, initial.CredentialNamespace!, "", operation, GatewayOwnershipScopes.System, null, _ => true, Stage, TestContext.Current.CancellationToken);
        GatewayMcpServer reloaded = CreateState(temp.SqlitePath).McpServers["atomic"];
        McpServerDefinition topology = Assert.Single(provider.GetCurrent().McpServers, item => item.Id == "atomic");
        Assert.Equal(candidate.HttpUrl, reloaded.HttpUrl); Assert.Equal(association, reloaded.CredentialAssociationId); Assert.Equal(operation, reloaded.CredentialOperationId);
        Assert.Equal(association, topology.CredentialAssociationId); Assert.Equal(operation, topology.CredentialOperationId); Assert.Null(reloaded.ToolCount);
        GatewayMcpServer retried = await catalog.ActivateAssociationDraftAsync("atomic", candidate, baseVersion, initial.CredentialNamespace!, "", operation, GatewayOwnershipScopes.System, null, _ => true, Stage, TestContext.Current.CancellationToken);
        Assert.Equal(saved.UpdatedAt, retried.UpdatedAt); Assert.Equal(2, stages);
        await Assert.ThrowsAsync<InvalidOperationException>(() => catalog.ActivateAssociationDraftAsync("atomic", candidate, baseVersion, initial.CredentialNamespace!, "wrong-source", operation, GatewayOwnershipScopes.System, null, _ => true, Stage, TestContext.Current.CancellationToken));
        bool authorized = true;
        Task<string> RevokeDuringStage(CancellationToken _) { authorized = false; return Task.FromResult(Guid.NewGuid().ToString("N")); }
        string nextOperation = Guid.NewGuid().ToString("N");
        await Assert.ThrowsAsync<InvalidOperationException>(() => catalog.ActivateAssociationDraftAsync("atomic", original, saved.UpdatedAt, initial.CredentialNamespace!, association, nextOperation, GatewayOwnershipScopes.System, null, _ => authorized, RevokeDuringStage, TestContext.Current.CancellationToken));
        Assert.Equal(association, CreateState(temp.SqlitePath).McpServers["atomic"].CredentialAssociationId);
        authorized = true;
        await catalog.SaveMcpServerAsync("atomic", original, GatewayOwnershipScopes.System, null, TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<InvalidOperationException>(() => catalog.ActivateAssociationDraftAsync("atomic", candidate, saved.UpdatedAt, initial.CredentialNamespace!, association, nextOperation, GatewayOwnershipScopes.System, null, _ => authorized, Stage, TestContext.Current.CancellationToken));
        Assert.Equal(association, CreateState(temp.SqlitePath).McpServers["atomic"].CredentialAssociationId);
        Assert.True(await catalog.DeleteMcpServerAsync("atomic", TestContext.Current.CancellationToken));
        GatewayMcpServer recreated = await catalog.SaveMcpServerAsync("atomic", original, GatewayOwnershipScopes.System, null, TestContext.Current.CancellationToken);
        Assert.NotEqual(initial.CredentialNamespace, recreated.CredentialNamespace);
        await Assert.ThrowsAsync<InvalidOperationException>(() => catalog.ActivateAssociationDraftAsync("atomic", candidate, saved.UpdatedAt, initial.CredentialNamespace!, association, nextOperation, GatewayOwnershipScopes.System, null, _ => authorized, Stage, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ConnectorActivationRejectionRollsBackSqliteAndLaterSavePersists()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        GatewayState state = CreateState(temp.SqlitePath);
        var publisher = new RecordingDesiredStatePublisher { RejectFirst = true };
        IConfiguration config = CreateConfiguration(temp.SqlitePath);
        var definitions = new SqliteAgentDefinitionStore(config);
        var database = new KautukaDatabase(config);
        var writer = new SqliteTopologyConfigurationWriter(database, new SqlitePlatformConfigurationProvider(database, definitions));
        var catalog = new GatewayCatalogStore(state, definitions, writer, new NoOpWorkspaceRuntimeTool(),
            new NoOpSkillPackageService(), publisher, new NoOpContinuationStore(), new NoOpConversationAssetStore());
        var request = new GatewayConnectorUpsertRequest
        {
            Name = "Test connector",
            Transport = "container",
            ContainerImage = "docker.io/example/image:latest",
            ContainerCommand = "test",
            ContainerArgs = [],
            Enabled = true,
        };

        await Assert.ThrowsAsync<ConnectorActivationException>(() => catalog.SaveSystemMcpServerAsync("retry-test", request, TestContext.Current.CancellationToken));
        Assert.False(catalog.TryGetMcpServer("retry-test", out _));
        Assert.DoesNotContain(CreateState(temp.SqlitePath).McpServers.Values, server => server.Id == "retry-test");

        await catalog.SaveSystemMcpServerAsync("retry-test", request, TestContext.Current.CancellationToken);
        Assert.True(catalog.TryGetMcpServer("retry-test", out _));
        Assert.Single(CreateState(temp.SqlitePath).McpServers.Values, server => server.Id == "retry-test");
    }

    [Fact]
    public async Task BuiltInConnectorRegistrationStopsWhenPublisherConvertsCancellationToFailure()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        using var cancellation = new CancellationTokenSource();
        GatewayState state = CreateState(temp.SqlitePath);
        var publisher = new RecordingDesiredStatePublisher { RejectFirst = true, OnPublish = cancellation.Cancel };
        var catalog = new GatewayCatalogStore(state, new SqliteAgentDefinitionStore(CreateConfiguration(temp.SqlitePath)),
            new RecordingTopologyWriter(), new NoOpWorkspaceRuntimeTool(), new NoOpSkillPackageService(), publisher,
            new NoOpContinuationStore(), new NoOpConversationAssetStore());
        var settings = new GatewaySettingsStore(state, new KautukaLogLevelSwitch(LogLevel.Warning), publisher,
            new NoOpUpdateServiceGrpcService(), CreateConfiguration(temp.SqlitePath), new StaticPlatformConfigurationProvider(CreatePlatformConfiguration()));
        var profiles = new ConnectorAuthCatalog([GoogleMailConnectorTests.BrokerProfile(), MicrosoftMailConnectorTests.Profile("test-client")]);
        var service = new BuiltInConnectorCatalogService(profiles, catalog, settings, NullLogger<BuiltInConnectorCatalogService>.Instance);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.StartAsync(cancellation.Token));
        Assert.Single(publisher.Reasons);
        Assert.False(catalog.TryGetMcpServer("kautuka-m365-mail", out _));
    }

    [Fact]
    public async Task BuiltInConnectorsRetryInitialRejectedPublicationAfterOtherRegistrations()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        GatewayState state = CreateState(temp.SqlitePath);
        var publisher = new RecordingDesiredStatePublisher { RejectFirst = true };
        IConfiguration config = CreateConfiguration(temp.SqlitePath);
        var definitionStore = new SqliteAgentDefinitionStore(config);
        var database = new KautukaDatabase(config);
        var writer = new SqliteTopologyConfigurationWriter(database, new SqlitePlatformConfigurationProvider(database, definitionStore));
        var catalog = new GatewayCatalogStore(state, definitionStore,
            writer, new NoOpWorkspaceRuntimeTool(), new NoOpSkillPackageService(), publisher,
            new NoOpContinuationStore(), new NoOpConversationAssetStore());
        var settings = new GatewaySettingsStore(state, new KautukaLogLevelSwitch(LogLevel.Warning), publisher,
            new NoOpUpdateServiceGrpcService(), CreateConfiguration(temp.SqlitePath), new StaticPlatformConfigurationProvider(CreatePlatformConfiguration()));
        var profiles = new ConnectorAuthCatalog([GoogleMailConnectorTests.BrokerProfile(), MicrosoftMailConnectorTests.Profile("test-client")]);
        var service = new BuiltInConnectorCatalogService(profiles, catalog, settings, NullLogger<BuiltInConnectorCatalogService>.Instance);
        await service.StartAsync(TestContext.Current.CancellationToken);
        Assert.Equal(3, publisher.Reasons.Count(reason => reason == "connector-save"));
        Assert.True(catalog.TryGetMcpServer("kautuka-google-mail", out _));
        Assert.True(catalog.TryGetMcpServer("kautuka-m365-mail", out _));
        Assert.Single(catalog.ListMcpServers(), server => server.Id == "kautuka-google-mail");
        Assert.Single(catalog.ListMcpServers(), server => server.Id == "kautuka-m365-mail");
        Assert.All(catalog.ListMcpServers().Where(server => server.Id is "kautuka-google-mail" or "kautuka-m365-mail"), server => Assert.False(server.IsInternalSystemConnector));
        GatewayState reloaded = CreateState(temp.SqlitePath);
        Assert.Contains(reloaded.McpServers.Values, server => server.Id == "kautuka-google-mail");
        Assert.Contains(reloaded.McpServers.Values, server => server.Id == "kautuka-m365-mail");
    }

    [Fact]
    public async Task SaveSystemMcpServerAsyncDoesNotMarkConnectorAsInternalSystem()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        GatewayState state = CreateState(temp.SqlitePath);
        var topologyWriter = new RecordingTopologyWriter();
        var workspaceTool = new NoOpWorkspaceRuntimeTool();
        var publisher = new RecordingDesiredStatePublisher();
        var store = new GatewayCatalogStore(
            state,
            new SqliteAgentDefinitionStore(CreateConfiguration(temp.SqlitePath)),
            topologyWriter,
            workspaceTool,
            new NoOpSkillPackageService(),
            publisher,
            new NoOpContinuationStore(),
            new NoOpConversationAssetStore());

        GatewayMcpServer saved = await store.SaveSystemMcpServerAsync(
            "kautuka-web-tools",
            new GatewayConnectorUpsertRequest
            {
                Name = "Kautuka Web Tools",
                Description = "Built-in web fetch tools.",
                PresetId = "kautuka-web-tools",
                Transport = "container",
                ContainerImage = "docker.io/example/image:latest",
                ContainerCommand = "python",
                ContainerArgs = [],
                BundlePath = "/var/lib/kautuka/mcpb-bundles/kautuka-web-tools/example.mcpb",
                ServerType = "uv",
                Enabled = false,
            },
            TestContext.Current.CancellationToken).ConfigureAwait(true);

        Assert.False(saved.IsInternalSystemConnector);
        Assert.False(saved.Enabled);
        Assert.Contains("connector-save", publisher.Reasons);
        Assert.True(store.TryGetMcpServer("kautuka-web-tools", out GatewayMcpServer? persisted));
        Assert.NotNull(persisted);
        Assert.False(persisted!.IsInternalSystemConnector);
    }

    [Fact]
    public void BlankWorkspaceRootResolvesUnderProdVisibleRootByDefaultOutsideDevelopment()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        IConfiguration configuration = CreateConfiguration(
            temp.SqlitePath,
            new Dictionary<string, string?>
            {
                ["DOTNET_ENVIRONMENT"] = "Production",
                ["Kautuka:Workspace:BaseRoot"] = null,
            });
        GatewayState state = CreateState(temp.SqlitePath, configuration);
        var publisher = new RecordingDesiredStatePublisher();
        var store = new GatewaySettingsStore(
            state,
            new KautukaLogLevelSwitch(LogLevel.Warning),
            publisher,
            new NoOpUpdateServiceGrpcService(),
            configuration,
            new StaticPlatformConfigurationProvider(CreatePlatformConfiguration()));

        using JsonDocument body = JsonDocument.Parse(
            """
            {
              "kautuka": {
                "workspace": { "baseRoot": "" }
              }
            }
            """);

        store.Save(body.RootElement);

        Assert.Contains("system-settings-save", publisher.Reasons);
        Assert.Equal(Path.GetFullPath("/var/lib/kautuka/workspaces"), state.SystemSettings.WorkspaceBaseRoot);
    }

    private static GatewayState CreateState(string sqlitePath, IConfiguration? configuration = null)
    {
        configuration ??= CreateConfiguration(sqlitePath);

        var database = new KautukaDatabase(configuration);
        database.EnsureReady();

        return GatewayState.FromDatabase(
            database,
            NullLogger<GatewayState>.Instance,
            new GatewayMemoryStore(),
            new SqliteAgentDefinitionStore(configuration),
            configuration,
            new NoOpWorkspaceRuntimeTool());
    }

    private static IConfiguration CreateConfiguration(
        string sqlitePath,
        IReadOnlyDictionary<string, string?>? additionalSettings = null)
    {
        Dictionary<string, string?> settings = new()
        {
            ["Kautuka:ContainerStateRoot"] = Path.GetDirectoryName(sqlitePath) ?? throw new InvalidOperationException("Expected sqlite path to include a parent directory."),
            ["Kautuka:Workspace:BaseRoot"] = Path.Combine(Path.GetDirectoryName(sqlitePath)!, "workspaces"),
            ["DOTNET_ENVIRONMENT"] = "Development",
        };

        if (additionalSettings is not null)
        {
            foreach ((string key, string? value) in additionalSettings)
            {
                if (value is null)
                {
                    settings.Remove(key);
                }
                else
                {
                    settings[key] = value;
                }
            }
        }

        return new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();
    }

    private static PlatformConfiguration CreatePlatformConfiguration(
        IReadOnlyList<McpServerDefinition>? mcpServers = null,
        IReadOnlyDictionary<string, string>? sandboxEnvironment = null)
        => new()
        {
            Kautuka = new InfrastructureDefinition
            {
                Workspace = new WorkspaceDefinition
                {
                    BaseRoot = Path.Combine(Path.GetTempPath(), "kautuka-desired-state-tests"),
                },
                Sandbox = new SandboxRuntimeDefinition
                {
                    Image = "kautuka-base:latest",
                    DefaultCpus = 2,
                    DefaultMemory = "2g",
                    DefaultTimeout = 120,
                    ContainerEnvironment = sandboxEnvironment ?? new Dictionary<string, string>(),
                },
            },
            Agents = [],
            McpServers = mcpServers is null
                ? []
                : [.. mcpServers],
        };

    private sealed class RecordingDesiredStatePublisher : IWorkspaceDesiredStatePublisher
    {
        public List<string> Reasons { get; } = [];
        public bool RejectFirst { get; init; }
        public Action? OnPublish { get; init; }

        public DesiredStatePublishResult TryPublishCurrent(string reason)
        {
            Reasons.Add(reason);
            OnPublish?.Invoke();
            return RejectFirst && Reasons.Count == 1 ? DesiredStatePublishResult.Failed : DesiredStatePublishResult.Succeeded;
        }
    }

    private sealed class FailingUserCommandRepository : IGatewayUserCommandRepository
    {
        public bool TryCreateFirstAdmin(GatewayUser user) => throw new InvalidOperationException("Simulated authoritative write failure.");

        public void Upsert(GatewayUser user, bool passwordless = false) => throw new InvalidOperationException("Simulated authoritative write failure.");

        public bool TryCreateSocialAdmin(GatewayUser user, ExternalLoginLink link) => throw new InvalidOperationException("Simulated authoritative write failure.");

        public bool TryInsertExternalLogin(ExternalLoginLink link) => throw new InvalidOperationException("Simulated authoritative write failure.");

        public void DeleteExternalLogin(string provider, string subject) => throw new InvalidOperationException("Simulated authoritative write failure.");

        public void SetPasswordless(string userId, bool passwordless) => throw new InvalidOperationException("Simulated authoritative write failure.");
    }

    private sealed class NoOpTokenStore : IGatewayTokenStore
    {
        public string IssueAccessToken(string userId) => string.Empty;
        public string IssueRefreshToken(string userId) => string.Empty;
        public bool TryResolveAccessToken(string token, out string? userId) { userId = null; return false; }
        public bool TryResolveRefreshToken(string token, out string? userId) { userId = null; return false; }
        public void RevokeRefreshToken(string token) { }
        public bool TryRotateRefreshToken(string token, out string? userId, out string? replacementToken) { userId = null; replacementToken = null; return false; }
        public void RevokeBrowserSessions(string userId) { }
        public void RevokeUserSessions(string userId) { }
    }

    private sealed class StaticPlatformConfigurationProvider(PlatformConfiguration config) : IPlatformConfigurationProvider
    {
        public PlatformConfiguration GetCurrent() => config;
    }

    private sealed class NoOpUpdateServiceGrpcService : IUpdateServiceGrpcService
    {
        public Task<UpdateServiceBoolResponse> PingAsync(UpdateServicePingRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new UpdateServiceBoolResponse { Ok = true, Message = request.Message });

        public Task<CatalogSnapshotResponse> GetCatalogSnapshotAsync(UpdateServicePingRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new CatalogSnapshotResponse { Ok = true, Message = request.Message });

        public Task<UpdateStatusResponse> GetUpdateStatusAsync(UpdateServicePingRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new UpdateStatusResponse { Ok = true, Message = "ok", WorkflowState = "Current" });

        public Task<UpdateStatusResponse> SetUpdatePolicyAsync(UpdatePolicyRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new UpdateStatusResponse { Ok = true, Message = "ok", WorkflowState = "Current" });

        public Task<UpdateStatusResponse> RefreshUpdateDiscoveryAsync(UpdateServicePingRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new UpdateStatusResponse { Ok = true, Message = "ok", WorkflowState = "Current" });

        public Task<UpdateStatusResponse> ApplyUpdateAsync(UpdateServicePingRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new UpdateStatusResponse { Ok = true, Message = "ok", WorkflowState = "Applying" });

        public Task<UpdateStatusResponse> RevertUpdateAsync(UpdateServicePingRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new UpdateStatusResponse { Ok = true, Message = "ok", WorkflowState = "Applying" });
    }

    private sealed class RecordingUpdateServiceGrpcService : IUpdateServiceGrpcService
    {
        public string EffectiveReleaseChannel { get; set; } = string.Empty;
        public bool StatusOk { get; set; } = true;
        public bool StatusUnavailable { get; set; }
        public int SetPolicyCalls { get; private set; }

        public string? LastReleaseChannel { get; private set; }

        public Task<UpdateServiceBoolResponse> PingAsync(UpdateServicePingRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new UpdateServiceBoolResponse { Ok = true, Message = request.Message });

        public Task<CatalogSnapshotResponse> GetCatalogSnapshotAsync(UpdateServicePingRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new CatalogSnapshotResponse { Ok = true, Message = request.Message });

        public Task<UpdateStatusResponse> GetUpdateStatusAsync(UpdateServicePingRequest request, CancellationToken cancellationToken = default)
            => StatusUnavailable
                ? Task.FromException<UpdateStatusResponse>(new InvalidOperationException("UpdateService certificates are unavailable."))
                : Task.FromResult(new UpdateStatusResponse { Ok = StatusOk, Message = "ok", WorkflowState = "Current", EffectiveReleaseChannel = EffectiveReleaseChannel });

        public Task<UpdateStatusResponse> SetUpdatePolicyAsync(UpdatePolicyRequest request, CancellationToken cancellationToken = default)
        {
            SetPolicyCalls++;
            LastReleaseChannel = request.ReleaseChannel;
            EffectiveReleaseChannel = request.ReleaseChannel;
            return Task.FromResult(new UpdateStatusResponse
            {
                Ok = true,
                Message = "ok",
                WorkflowState = "Current",
                EffectiveReleaseChannel = request.ReleaseChannel,
            });
        }

        public Task<UpdateStatusResponse> RefreshUpdateDiscoveryAsync(UpdateServicePingRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new UpdateStatusResponse { Ok = true, Message = "ok", WorkflowState = "Current" });

        public Task<UpdateStatusResponse> ApplyUpdateAsync(UpdateServicePingRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new UpdateStatusResponse { Ok = true, Message = "ok", WorkflowState = "Applying" });

        public Task<UpdateStatusResponse> RevertUpdateAsync(UpdateServicePingRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new UpdateStatusResponse { Ok = true, Message = "ok", WorkflowState = "Applying" });
    }

    private sealed class StaticGatewayUserStore : IGatewayUserStore
    {
        public bool TryGetUserById(string userId, out GatewayUser? user)
        {
            user = null;
            return false;
        }

        public bool TryGetUserByUsername(string username, out GatewayUser? user)
        {
            user = null;
            return false;
        }

        public IReadOnlyList<GatewayUserListItem> ListUsers() => [];
        public bool CanSetup => false;
        public GatewayUserListItem? CreateFirstAdmin(string username, string password, out string? error) { error = "not used"; return null; }
        public GatewayUserListItem? InviteUser(JsonElement body, out string? error) { error = "not used"; return null; }
        public bool UpdateRole(string userId, GatewayUserRoleUpdateRequest request, out string? error) { error = "not used"; return false; }
        public bool UpdateIsActive(string userId, bool isActive, out string? error) { error = "not used"; return false; }
        public bool UpdateImportPermissions(string userId, GatewayUserImportPermissionsUpdateRequest request) => false;
        public bool UpdateProfile(string userId, string? email, string? displayName) => false;
        public bool UpdatePassword(string userId, string currentPassword, string newPassword, out string? error) { error = "not used"; return false; }


        public bool TryClearExternalLogin(string userId, string provider, string actorId, out string? error)
        {
            error = null;
            return false;
        }

        public string[] ExternalProvidersFor(string userId) => [];
    }

    private sealed class RecordingTopologyWriter : ITopologyConfigurationWriter
    {
        public List<AgentRegistryEntry> SavedAgents { get; } = [];
        public List<string> DeletedAgents { get; } = [];

        public PlatformConfiguration SaveProvider(ProviderDefinition provider) => new();
        public PlatformConfiguration DeleteProvider(string providerId) => new();
        public PlatformConfiguration SaveModel(ModelDefinition model) => new();
        public PlatformConfiguration DeleteModel(string modelId) => new();

        public PlatformConfiguration SaveAgent(AgentRegistryEntry agent)
        {
            SavedAgents.Add(agent);
            return new();
        }

        public PlatformConfiguration DeleteAgent(string agentId)
        {
            DeletedAgents.Add(agentId);
            return new();
        }

        public PlatformConfiguration SaveMcpServer(McpServerDefinition server) => new();
        public PlatformConfiguration DeleteMcpServer(string serverId) => new();
        public PlatformConfiguration SaveSkill(SkillDefinition skill) => new();
        public PlatformConfiguration DeleteSkill(string skillId) => new();
    }

    private sealed class ThrowingAtomicAgentDefinitionStore(IAgentDefinitionStore innerStore, string failingStorageLocatorKey) : IAtomicAgentDefinitionStore, IAgentRuntimeSessionRepository, IAgentRuntimeRunRepository, IAgentMemoryFactRepository, IAgentContinuationCheckpointRepository
    {
        public bool SupportsAtomicRegistryTransactions => true;

        public string GetStorageLocatorKey(string agentId) => innerStore.GetStorageLocatorKey(agentId);

        public long SaveDefinition(string storageLocatorKey, AgentDefinition definition, AgentDefinitionSnapshotMetadata? snapshotMetadata = null)
            => innerStore.SaveDefinition(storageLocatorKey, definition, snapshotMetadata);

        public long SaveDefinitionAndRegistryAtomically(AgentRegistryEntry registryEntry, AgentDefinition definition, AgentDefinitionSnapshotMetadata? snapshotMetadata = null)
            => throw new NotSupportedException();

        public AgentDefinition? TryLoadLatestDefinition(string storageLocatorKey) => innerStore.TryLoadLatestDefinition(storageLocatorKey);

        public AgentDefinition? TryLoadLatestDefinition(string storageLocatorKey, out long revision)
            => innerStore.TryLoadLatestDefinition(storageLocatorKey, out revision);

        public IReadOnlyList<AgentDefinitionRevision> ListDefinitionRevisions(string storageLocatorKey)
            => innerStore.ListDefinitionRevisions(storageLocatorKey);

        public IReadOnlyList<AgentDefinitionSettingSnapshot> ListDefinitionSettings(string storageLocatorKey, long revision)
            => innerStore.ListDefinitionSettings(storageLocatorKey, revision);

        public IReadOnlyList<AgentDefinitionSettingSnapshot> ListAllDefinitionSettings(string storageLocatorKey)
            => innerStore.ListAllDefinitionSettings(storageLocatorKey);

        public IReadOnlyList<GatewaySession> ListRuntimeSessions(string storageLocatorKey)
            => ((IAgentRuntimeSessionRepository)innerStore).ListRuntimeSessions(storageLocatorKey);

        public void CreateRuntimeSession(string storageLocatorKey, GatewaySession session)
            => ((IAgentRuntimeSessionRepository)innerStore).CreateRuntimeSession(storageLocatorKey, session);

        public void UpdateRuntimeSession(string storageLocatorKey, GatewaySession session)
            => ((IAgentRuntimeSessionRepository)innerStore).UpdateRuntimeSession(storageLocatorKey, session);

        public bool DeleteRuntimeSession(string storageLocatorKey, string sessionId)
            => ((IAgentRuntimeSessionRepository)innerStore).DeleteRuntimeSession(storageLocatorKey, sessionId);

        public void AppendRuntimeSessionMessages(string storageLocatorKey, GatewaySession session, IReadOnlyList<GatewayMessage> appendedMessages)
            => ((IAgentRuntimeSessionRepository)innerStore).AppendRuntimeSessionMessages(storageLocatorKey, session, appendedMessages);

        public IReadOnlyList<GatewayRun> ListRuntimeRuns(string storageLocatorKey)
            => ((IAgentRuntimeRunRepository)innerStore).ListRuntimeRuns(storageLocatorKey);

        public void CreateRuntimeRun(string storageLocatorKey, GatewayRun run)
            => ((IAgentRuntimeRunRepository)innerStore).CreateRuntimeRun(storageLocatorKey, run);

        public void UpdateRuntimeRun(string storageLocatorKey, GatewayRun run)
            => ((IAgentRuntimeRunRepository)innerStore).UpdateRuntimeRun(storageLocatorKey, run);

        public bool WasExtractionApplied(string storageLocatorKey, string jobId)
            => ((IAgentMemoryFactRepository)innerStore).WasExtractionApplied(storageLocatorKey, jobId);

        public IReadOnlyList<GatewayMemoryFact> ListMemoryFacts(string storageLocatorKey)
            => ((IAgentMemoryFactRepository)innerStore).ListMemoryFacts(storageLocatorKey);

        public IReadOnlyList<GatewayMemoryFact> UpsertMemoryFacts(string storageLocatorKey, IReadOnlyList<GatewayMemoryFact> facts, string? queuedAt = null, bool explicitCommand = false, string? extractionJobId = null)
            => ((IAgentMemoryFactRepository)innerStore).UpsertMemoryFacts(storageLocatorKey, facts, queuedAt, explicitCommand, extractionJobId);

        public bool IsPrivateChat(string locator, string agent, string owner, string session)
            => ((IAgentMemoryFactRepository)innerStore).IsPrivateChat(locator, agent, owner, session);
        public string[] ListSharedChats(string locator, string agent, string owner)
            => ((IAgentMemoryFactRepository)innerStore).ListSharedChats(locator, agent, owner);
        public bool SetHistorySharing(string locator, string agent, string owner, string session, bool shared)
            => ((IAgentMemoryFactRepository)innerStore).SetHistorySharing(locator, agent, owner, session, shared);

        public (IReadOnlyList<Kautuka.Gateway.Infrastructure.AI.InjectedMemoryFact> Chats, IReadOnlyList<GatewayMemoryFact> Notes) SearchShared(
            string locator, string agent, string owner, string session, string query, bool automatic, string? originalQuestion,
            string factQuery, double confidence, int noteLimit, bool selfOnly)
            => ((IAgentMemoryFactRepository)innerStore).SearchShared(locator, agent, owner, session, query, automatic, originalQuestion,
                factQuery, confidence, noteLimit, selfOnly);

        public IReadOnlyList<Kautuka.Gateway.Infrastructure.AI.InjectedMemoryFact> SearchHistory(string locator, string agent, string owner, string session, string query, bool automatic, bool sharedOnly = false, string? originalQuestion = null)
            => ((IAgentMemoryFactRepository)innerStore).SearchHistory(locator, agent, owner, session, query, automatic, sharedOnly, originalQuestion);

        public IReadOnlyList<GatewayMemoryFact> Search(string locator, string targetId, string owner, string query, double confidence, int limit, IReadOnlyList<string> hitIds, bool extractedOnly = false, bool selfOnly = false, bool includeSourceQuotes = false, bool sharedOnly = false)
            => ((IAgentMemoryFactRepository)innerStore).Search(locator, targetId, owner, query, confidence, limit, hitIds, extractedOnly, selfOnly, includeSourceQuotes, sharedOnly);

        public IReadOnlyList<Kautuka.Gateway.Infrastructure.AI.InjectedMemoryFact> SearchSavedFacts(string locator, string agent, string owner,
            string session, string query, string originalQuestion, double confidence, int limit, bool selfOnly)
            => ((IAgentMemoryFactRepository)innerStore).SearchSavedFacts(locator, agent, owner, session, query, originalQuestion, confidence, limit, selfOnly);

        public IReadOnlyList<Kautuka.Gateway.Infrastructure.AI.InjectedMemoryFact> PriorVersions(string locator, string agent, string owner, IReadOnlyList<string> activeIds, double confidence, int limit)
            => ((IAgentMemoryFactRepository)innerStore).PriorVersions(locator, agent, owner, activeIds, confidence, limit);

        public SkippedMemoryExtraction[] ListSkippedExtractions(string locator, string owner)
            => ((IAgentMemoryFactRepository)innerStore).ListSkippedExtractions(locator, owner);

        public bool DeleteMemoryFact(string storageLocatorKey, string factId)
            => ((IAgentMemoryFactRepository)innerStore).DeleteMemoryFact(storageLocatorKey, factId);

        public void CreateContinuationCheckpoint(string storageLocatorKey, GatewayContinuationCheckpoint checkpoint)
            => ((IAgentContinuationCheckpointRepository)innerStore).CreateContinuationCheckpoint(storageLocatorKey, checkpoint);

        public int GetNextContinuationCheckpointIndex(string storageLocatorKey, string continuationRunId)
            => ((IAgentContinuationCheckpointRepository)innerStore).GetNextContinuationCheckpointIndex(storageLocatorKey, continuationRunId);

        public GatewayContinuationCheckpoint? GetContinuationCheckpointById(string storageLocatorKey, string checkpointId)
            => ((IAgentContinuationCheckpointRepository)innerStore).GetContinuationCheckpointById(storageLocatorKey, checkpointId);

        public GatewayContinuationCheckpoint? GetContinuationCheckpointByResumeTokenHash(string storageLocatorKey, string resumeTokenHash)
            => ((IAgentContinuationCheckpointRepository)innerStore).GetContinuationCheckpointByResumeTokenHash(storageLocatorKey, resumeTokenHash);

        public void DeleteContinuationCheckpointsBySessions(string storageLocatorKey, IReadOnlyCollection<string> sessionIds)
            => ((IAgentContinuationCheckpointRepository)innerStore).DeleteContinuationCheckpointsBySessions(storageLocatorKey, sessionIds);

        public NaradPersistedEvent AppendNaradAuthorityEvent(string rootStorageLocatorKey, string sourceStorageLocatorKey, NaradAuthorityEventDraft draft)
            => innerStore.AppendNaradAuthorityEvent(rootStorageLocatorKey, sourceStorageLocatorKey, draft);

        public void MirrorNaradAuthorityEvent(string sourceStorageLocatorKey, NaradPersistedEvent persistedEvent)
            => innerStore.MirrorNaradAuthorityEvent(sourceStorageLocatorKey, persistedEvent);

        public IReadOnlyList<NaradPersistedEvent> ListNaradSessionHistory(string storageLocatorKey, string sessionId)
            => innerStore.ListNaradSessionHistory(storageLocatorKey, sessionId);

        public IReadOnlyList<NaradPersistedEvent> ListNaradRootHistory(string storageLocatorKey, string rootRunId)
            => innerStore.ListNaradRootHistory(storageLocatorKey, rootRunId);

        public string? FindNaradRootStorageLocatorKey(string rootRunId)
            => innerStore.FindNaradRootStorageLocatorKey(rootRunId);

        public IReadOnlyList<NaradPersistedEvent> ListNaradSessionHistory(string storageLocatorKey, string sessionId, long afterSessionSequence, int limit)
            => innerStore.ListNaradSessionHistory(storageLocatorKey, sessionId, afterSessionSequence, limit);

        public IReadOnlyList<NaradPersistedEvent> ListNaradSessionHistoryFull(string storageLocatorKey, string sessionId)
            => innerStore.ListNaradSessionHistoryFull(storageLocatorKey, sessionId);

        public IReadOnlyList<NaradPersistedEvent> ListNaradRootHistory(string storageLocatorKey, string rootRunId, long afterRootSequence, int limit)
            => innerStore.ListNaradRootHistory(storageLocatorKey, rootRunId, afterRootSequence, limit);

        public IReadOnlyList<NaradPersistedEvent> ListNaradRootHistoryFull(string storageLocatorKey, string rootRunId)
            => innerStore.ListNaradRootHistoryFull(storageLocatorKey, rootRunId);

        public long ReadNaradSessionProjectionRevision(string storageLocatorKey, string sessionId)
            => innerStore.ReadNaradSessionProjectionRevision(storageLocatorKey, sessionId);

        public bool IsNaradRootRunAdmissionClosed(string storageLocatorKey, string rootRunId)
            => innerStore.IsNaradRootRunAdmissionClosed(storageLocatorKey, rootRunId);

        public IReadOnlyList<string> ListNaradRootRunIdsForSession(string storageLocatorKey, string sessionId)
            => innerStore.ListNaradRootRunIdsForSession(storageLocatorKey, sessionId);

        public IReadOnlyList<string> ListInterruptedNaradRootRuns(string startedBefore)
            => innerStore.ListInterruptedNaradRootRuns(startedBefore);

        public IReadOnlyList<NaradRuntimeEventOutboxEntry> ListPendingNaradEventOutbox(string rootStorageLocatorKey, int limit)
            => innerStore.ListPendingNaradEventOutbox(rootStorageLocatorKey, limit);

        public IReadOnlyList<NaradRuntimeEventOutboxEntry> ClaimNaradEventOutbox(string rootStorageLocatorKey, string leaseOwner, TimeSpan leaseDuration, int limit)
            => innerStore.ClaimNaradEventOutbox(rootStorageLocatorKey, leaseOwner, leaseDuration, limit);

        public void MarkNaradEventPublished(string rootStorageLocatorKey, string eventId, string leaseOwner)
            => innerStore.MarkNaradEventPublished(rootStorageLocatorKey, eventId, leaseOwner);

        public void MarkNaradEventMirrored(string rootStorageLocatorKey, string eventId, string leaseOwner)
            => innerStore.MarkNaradEventMirrored(rootStorageLocatorKey, eventId, leaseOwner);

        public void RecordNaradEventOutboxFailure(string rootStorageLocatorKey, string eventId, string leaseOwner, string safeError)
            => innerStore.RecordNaradEventOutboxFailure(rootStorageLocatorKey, eventId, leaseOwner, safeError);

        public IReadOnlyList<NaradRuntimeEventOutboxDeadLetter> ListNaradEventOutboxDeadLetters(string rootStorageLocatorKey, int limit)
            => innerStore.ListNaradEventOutboxDeadLetters(rootStorageLocatorKey, limit);

        public bool RetryNaradEventOutboxDeadLetter(string rootStorageLocatorKey, string eventId)
            => innerStore.RetryNaradEventOutboxDeadLetter(rootStorageLocatorKey, eventId);

        public bool DismissNaradEventOutboxDeadLetter(string rootStorageLocatorKey, string eventId)
            => innerStore.DismissNaradEventOutboxDeadLetter(rootStorageLocatorKey, eventId);

        public IReadOnlyList<string> ListNaradEventOutboxStorageLocatorKeys()
            => innerStore.ListNaradEventOutboxStorageLocatorKeys();

        public string? FindNaradRootRunIdForRun(string storageLocatorKey, string runId)
            => innerStore.FindNaradRootRunIdForRun(storageLocatorKey, runId);

        public void UpsertMemoryEmbeddings(string storageLocatorKey, IReadOnlyList<AgentMemoryEmbeddingRecord> embeddings)
            => innerStore.UpsertMemoryEmbeddings(storageLocatorKey, embeddings);

        public void DeleteMemoryEmbedding(string storageLocatorKey, string factId)
            => innerStore.DeleteMemoryEmbedding(storageLocatorKey, factId);

        public IReadOnlyDictionary<string, AgentMemoryEmbeddingState> ListMemoryEmbeddingStates(string storageLocatorKey)
            => innerStore.ListMemoryEmbeddingStates(storageLocatorKey);

        public IReadOnlyList<AgentMemorySearchHit> SearchMemoryEmbeddings(string storageLocatorKey, string modelKey, ReadOnlySpan<float> queryVector, int limit, string? ownerUserId = null)
            => innerStore.SearchMemoryEmbeddings(storageLocatorKey, modelKey, queryVector, limit, ownerUserId);

        public bool DeleteStore(string storageLocatorKey) => innerStore.DeleteStore(storageLocatorKey);

        public bool DeleteStoreAndRegistryAtomically(string agentId, string storageLocatorKey)
        {
            if (string.Equals(storageLocatorKey, failingStorageLocatorKey, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Simulated atomic delete failure.");
            }

            return innerStore.DeleteStore(storageLocatorKey);
        }
    }

    private sealed class NoOpContinuationStore : IGatewayContinuationStore
    {
        public void CreateCheckpoint(GatewayContinuationCheckpoint checkpoint)
        {
        }

        public int GetNextCheckpointIndex(string continuationRunId) => 0;

        public GatewayContinuationCheckpoint? GetById(string checkpointId) => null;

        public GatewayContinuationCheckpoint? GetByResumeTokenHash(string resumeTokenHash) => null;

        public void DeleteBySessions(IReadOnlyCollection<string> sessionIds)
        {
        }
    }

    private sealed class NoOpConversationAssetStore : IConversationAssetStore
    {
        public Task<GatewayConversationAsset> CreateUploadAsync(string sessionId, string? userId, AssetUploadCommand command, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public IReadOnlyDictionary<string, IReadOnlyList<GatewayConversationAsset>> ListAssetsByMessage(string sessionId, IReadOnlyList<string> messageIds)
            => new Dictionary<string, IReadOnlyList<GatewayConversationAsset>>();

        public IReadOnlyList<GatewayConversationAsset> ListSessionAssets(string sessionId, string? userId, IReadOnlyList<string>? assetIds = null)
            => [];

        public IReadOnlyList<StoredConversationAsset> GetAssetsByIds(string sessionId, IReadOnlyList<string> assetIds, string? userId)
            => [];

        public bool HasRetainedWorkspaceReference(string agentId, string relativePath, string ownerUserId)
            => false;

        public IReadOnlyList<WorkspaceAttachmentReferenceSummary> ListRetainedWorkspaceAttachmentReferences(string agentId)
            => [];

        public IReadOnlyList<WorkspaceAttachmentFileSummary> ListUnreferencedWorkspaceAttachmentFiles(string agentId)
            => [];

        public string? FindLatestAssetIdByFileName(string sessionId, string fileName, string? userId) => null;

        public (string SessionId, string AssetId)? FindLatestAssetReferenceByFileName(string fileName, string? userId) => null;

        public void BindAssetsToMessage(string sessionId, string messageId, IReadOnlyList<string> assetIds, string? userId)
        {
        }

        public bool TryOpenAsset(string sessionId, string assetId, string? userId, out AssetDownloadResult? result)
        {
            result = null;
            return false;
        }

        public void DeleteSessionAssets(IReadOnlyList<string> sessionIds)
        {
        }
    }

    private sealed class NoOpWorkspaceRuntimeTool : IWorkspaceRuntimeTool
    {
        public WorkspaceRuntimeContext DescribeAgentWorkspace(string agentId, string? userId = null) => CreateContext(agentId, userId);
        public WorkspaceRuntimeContext RebuildAgentWorkspace(string agentId, string? userId = null) => CreateContext(agentId, userId);
        public bool DeleteAgentWorkspace(string agentId) => true;
        public Task<WorkspaceSandboxSession> SpawnAgentSandboxAsync(string agentId, string? userId = null, CancellationToken cancellationToken = default) => Task.FromResult(CreateSession(agentId, userId));
        public Task<WorkspaceCommandResult> RunAgentShellAsync(string agentId, string command, string? userId = null, int? timeoutSeconds = null, CancellationToken cancellationToken = default) => Task.FromResult(new WorkspaceCommandResult("completed", 0, string.Empty, string.Empty));
        public Task<WorkspaceSandboxSession> InspectAgentSandboxAsync(string agentId, string? userId = null, CancellationToken cancellationToken = default) => Task.FromResult(CreateSession(agentId, userId));
        public Task CloseAgentSandboxAsync(string agentId, string? userId = null, CancellationToken cancellationToken = default) => Task.CompletedTask;

        private static WorkspaceRuntimeContext CreateContext(string agentId, string? userId)
            => new("agent", agentId, userId, Path.GetTempPath(), "/workspace", "/runtime-workspace", "kautuka-base:latest", 120, [], new Dictionary<string, string>());

        private static WorkspaceSandboxSession CreateSession(string agentId, string? userId)
            => new($"agent-{agentId}", false, "agent", agentId, userId);
    }

    private sealed class CountingWorkspaceRuntimeTool : IWorkspaceRuntimeTool
    {
        public int RebuildCalls { get; private set; }

        public WorkspaceRuntimeContext DescribeAgentWorkspace(string agentId, string? userId = null) => CreateContext(agentId, userId);

        public WorkspaceRuntimeContext RebuildAgentWorkspace(string agentId, string? userId = null)
        {
            RebuildCalls++;
            return CreateContext(agentId, userId);
        }

        public bool DeleteAgentWorkspace(string agentId) => true;

        public Task<WorkspaceSandboxSession> SpawnAgentSandboxAsync(string agentId, string? userId = null, CancellationToken cancellationToken = default)
            => Task.FromResult(CreateSession(agentId, userId));

        public Task<WorkspaceCommandResult> RunAgentShellAsync(string agentId, string command, string? userId = null, int? timeoutSeconds = null, CancellationToken cancellationToken = default)
            => Task.FromResult(new WorkspaceCommandResult("completed", 0, string.Empty, string.Empty));

        public Task<WorkspaceSandboxSession> InspectAgentSandboxAsync(string agentId, string? userId = null, CancellationToken cancellationToken = default)
            => Task.FromResult(CreateSession(agentId, userId));

        public Task CloseAgentSandboxAsync(string agentId, string? userId = null, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        private static WorkspaceRuntimeContext CreateContext(string agentId, string? userId)
            => new("agent", agentId, userId, Path.GetTempPath(), "/workspace", "/runtime-workspace", "kautuka-base:latest", 120, [], new Dictionary<string, string>());

        private static WorkspaceSandboxSession CreateSession(string agentId, string? userId)
            => new($"agent-{agentId}", false, "agent", agentId, userId);
    }

    private sealed class NoOpSkillPackageService : ISkillPackageService
    {
        public Task<SkillPackageImportOutcome> ValidateImportOutcomeAsync(Stream archiveStream, SkillPackageImportRequest request, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<SkillPackageImportOutcome> ImportOutcomeAsync(Stream archiveStream, SkillPackageImportRequest request, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public SkillPackageInspection Inspect(SkillDefinition skill)
            => throw new NotSupportedException();

        public string ReadResourceText(SkillDefinition skill, string resourcePath)
            => throw new NotSupportedException();

        public string StagePackageForWorkspace(SkillDefinition skill, string workspaceHostPath, string containerWorkspacePath)
            => throw new NotSupportedException();

        public string ConfinePackagePath(string skillId, string? requestedPath, string? existingPath)
            => string.IsNullOrWhiteSpace(requestedPath) ? existingPath ?? string.Empty : requestedPath;

        public void DeletePackage(string skillId, string packagePath)
        {
        }
    }

    private sealed class TemporaryGatewayStateDirectory : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "kautuka-workspace-boundary-tests", Guid.NewGuid().ToString("N"));

        public string Root => root;

        public TemporaryGatewayStateDirectory()
        {
            Directory.CreateDirectory(root);
        }

        public string SqlitePath => Path.Combine(root, "gateway.db");

        public void Dispose()
        {
            SqliteTestPoolCleanup.ClearPoolsUnderDirectory(root);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
