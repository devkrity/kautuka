using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Runtime;
using Kautuka.Gateway.Domain.Sandbox;
using Kautuka.Gateway.Domain.Skills;
using Kautuka.Gateway.Domain.Usage;
using Kautuka.Gateway.Infrastructure.AI.ProviderPathPolicy;
using Kautuka.Gateway.Infrastructure.ModelCapability;
using Kautuka.Gateway.Infrastructure.ProviderPathPolicy;

using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kautuka.IntegrationTests;

public sealed class AutomaticFallbackApprovalTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task AutomaticFallbackCannotExecuteBeforeApproval(bool streaming, bool reasoningOnly)
    {
        string root = Path.Combine(Path.GetTempPath(), "kautuka-fallback-approval", Guid.NewGuid().ToString("N"));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kautuka:ContainerStateRoot"] = root,
        }).Build();
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();
        var definitions = new SqliteAgentDefinitionStore(configuration, database);
        var storedConfiguration = new SqlitePlatformConfigurationProvider(database, definitions);
        var store = new SqliteProviderPathObservationStore(database);
        var resolver = new ProviderPathPolicyResolver(store, storedConfiguration);
        var key = new ProviderPathKey("OLLAMA", "http://localhost:11434/", "IChatClient", "test");
        var scripted = new ScriptedClient(reasoningOnly);
        int invocations = 0;
        var tool = new ApprovalRequiredAIFunction(AIFunctionFactory.Create(() => { invocations++; return "counted"; }, "count"));
        using var services = new ServiceCollection().BuildServiceProvider();
        var runtimeConfiguration = new FixedConfiguration();
        var factory = new AgentRuntimeFactory(runtimeConfiguration,
            new KautukaAiClientFactory([new FakeProvider(scripted)], null!), new Workspace(), new Catalogue(tool),
            new SourceAwareMemoryContextBuilder(new DefaultMemoryFactFormatter()), new ChatClientMemoryDecorator(),
            new Skills(), new ProviderPathTelemetryChatClientDecorator(store, resolver, new GatewayUsageCaptureAccessor(), NullLogger<ProviderPathTelemetryChatClient>.Instance),
            new Persona(), new SamplingPolicyResolver(), new MafSessionStore(database), new Capabilities(), new InvocationSettings(),
            services, NullLogger<AgentRuntimeFactory>.Instance);

        try
        {
            // Every request enters through the real runtime factory, decorator, resolver and MAF loop.
            // Observations are recorded by the client, never seeded or assigned by this test.
            for (int attempt = 0; attempt < 5; attempt++)
            {
                AgentRuntime native = await BuildAsync(factory);
                Assert.Equal(ToolCompatibilityMode.Native, (await resolver.ResolveAsync(native.PathKey, TestContext.Current.CancellationToken)).ToolMode);
                await InvokeAsync(native, streaming);
                key = native.PathKey;
            }
            Assert.Equal(5, (await store.GetAsync(key, TestContext.Current.CancellationToken))!.NativeToolFailureCount);
            Assert.Equal(0, invocations);

            AgentRuntime fallback = await BuildAsync(factory);

            IReadOnlyList<AIContent> result = await InvokeAsync(fallback, streaming);
            Assert.Equal(ToolCompatibilityMode.PromptedJson, (await store.GetEffectiveModeAsync(key, TestContext.Current.CancellationToken))!.ToolMode);
            Assert.True(scripted.SawFallback);
            Assert.Equal(0, invocations);

            if (reasoningOnly)
            {
                Assert.Empty(result.OfType<ToolApprovalRequestContent>());
                return;
            }
            ToolApprovalRequestContent pending = Assert.Single(result.OfType<ToolApprovalRequestContent>());
            var denied = new ChatMessage(ChatRole.Tool, [new ToolApprovalResponseContent(pending.RequestId, false, pending.ToolCall)]);
            await InvokeAsync(fallback, streaming, [denied]);
            Assert.Equal(0, invocations);

            AgentRuntime approvedRun = await BuildAsync(factory);
            scripted.RequestAgain();
            pending = Assert.Single((await InvokeAsync(approvedRun, streaming)).OfType<ToolApprovalRequestContent>());
            var approved = new ChatMessage(ChatRole.Tool, [new ToolApprovalResponseContent(pending.RequestId, true, pending.ToolCall)]);
            await InvokeAsync(approvedRun, streaming, [approved]);
            Assert.Equal(1, invocations);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<AgentRuntime> BuildAsync(AgentRuntimeFactory factory)
    {
        AgentRuntimeResult result = await factory.BuildAsync("helper", "", "member", null, [], false, false, null, null, TestContext.Current.CancellationToken);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        return result.Runtime;
    }

    private static async Task<IReadOnlyList<AIContent>> InvokeAsync(AgentRuntime runtime, bool streaming, IEnumerable<ChatMessage>? messages = null)
    {
        messages ??= [new ChatMessage(ChatRole.User, "Please count")];
        if (!streaming)
        {
            AgentResponse result = await runtime.Agent.RunAsync(messages, runtime.Session, cancellationToken: TestContext.Current.CancellationToken);
            return result.Messages.SelectMany(message => message.Contents).ToArray();
        }
        var contents = new List<AIContent>();
        await foreach (AgentResponseUpdate update in runtime.Agent.RunStreamingAsync(messages, runtime.Session, cancellationToken: TestContext.Current.CancellationToken))
            contents.AddRange(update.Contents);
        return contents;
    }

    private sealed class ScriptedClient(bool reasoningOnly) : IChatClient
    {
        private bool requested;
        public bool SawFallback { get; private set; }
        public void RequestAgain() => requested = false;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            if (options?.Tools is { Count: > 0 }) return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "Native tool calling failed.")));
            SawFallback = true;
            string json = "{\"tool\":\"count\",\"arguments\":{}}";
            AIContent content = requested ? new TextContent("Finished.") : reasoningOnly ? new TextReasoningContent(json) : new TextContent(json);
            requested = true;
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, [content])));
        }
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ChatResponse response = await GetResponseAsync(messages, options, cancellationToken);
            foreach (ChatResponseUpdate update in response.ToChatResponseUpdates()) yield return update;
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class FakeProvider(IChatClient client) : IAiClientProvider
    {
        public string ProviderType => "ollama";
        public IChatClient TryCreate(JsonObject settings, string modelName, string? apiKey) => client;
    }
    private sealed class FixedConfiguration : IPlatformConfigurationProvider
    {
        public PlatformConfiguration GetCurrent() => new()
        {
            Agents = [new AgentDefinition { Id = "helper", Name = "Helper", ModelId = "model" }],
            Models = [new ModelDefinition { Id = "model", ProviderId = "provider", ModelName = "test" }],
            Providers = [new ProviderDefinition { Id = "provider", Type = "ollama", Settings = new() { ["base_url"] = "http://localhost:11434/" } }],
        };
    }
    private sealed class Catalogue(AIFunction tool) : IAgentToolCatalog
    {
        public ValueTask<IReadOnlyList<AIFunction>> BuildToolsAsync(AgentToolContext context, CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<AIFunction>>([tool]);
        public ValueTask<AgentRunToolSet> BuildRunToolsAsync(AgentToolContext context, AgentToolSurfaceCatalogue? pinned, CancellationToken ct) => ValueTask.FromResult(new AgentRunToolSet([tool], new(), "test"));
        public ValueTask<AIFunction> BuildPinnedToolAsync(AgentToolContext context, AgentToolSurfaceCatalogue pinned, string expectedHash, string toolName, string? connectorId, CancellationToken ct) => ValueTask.FromResult(tool);
    }
    private sealed class Persona : IPersonaSettingsReader { public JsonObject ResolveProfile(string agentId) => new(); }
    private sealed class Skills : IEffectiveSkillManifestResolver
    {
        public IReadOnlyList<EffectiveSkillManifestEntry> Resolve(PlatformConfiguration configuration, AgentDefinition agentDefinition, string? actingUserId) => [];
    }
    private sealed class InvocationSettings : IToolInvocationSettingsResolver
    {
        public ResolvedToolInvocationSettings ResolveForAgent(string? agentId) => new(true, false, 1);
        public ResolvedToolInvocationSettings Resolve(AgentRuntimeDefinition? agentRuntime) => new(true, false, 1);
    }
    private sealed class Capabilities : IModelCapabilityService
    {
        public ValueTask<ModelCapabilityProfile> GetOrProbeAsync(ModelCapabilityKey key, IChatClient rawClient, CancellationToken ct = default)
            => ValueTask.FromResult(ModelCapabilityProfile.CreateNew(key, new(), new()));
        public ValueTask RecordObservationAsync(ModelCapabilityKey key, RuntimeObservation observation, CancellationToken ct = default) => ValueTask.CompletedTask;
    }
    private sealed class Workspace : IWorkspaceRuntimeTool
    {
        public WorkspaceRuntimeContext DescribeAgentWorkspace(string agentId, string? userId = null) => new("agent", agentId, userId, "/workspace", "/workspace", "/workspace", "test", 120, [], new Dictionary<string, string>());
        public WorkspaceRuntimeContext RebuildAgentWorkspace(string agentId, string? userId = null) => DescribeAgentWorkspace(agentId, userId);
        public bool DeleteAgentWorkspace(string agentId) => throw new NotSupportedException();
        public Task<WorkspaceSandboxSession> SpawnAgentSandboxAsync(string agentId, string? userId = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<WorkspaceSandboxSession> InspectAgentSandboxAsync(string agentId, string? userId = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<WorkspaceCommandResult> RunAgentShellAsync(string agentId, string command, string? userId = null, int? timeoutSeconds = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task CloseAgentSandboxAsync(string agentId, string? userId = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
