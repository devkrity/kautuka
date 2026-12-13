using Kautuka.Gateway.Domain.Memory;
using Kautuka.Gateway.Domain.Sandbox;
using Kautuka.Gateway.Domain.Sessions;
using Kautuka.Gateway.Domain.Stores;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kautuka.IntegrationTests;

public sealed class GatewaySessionStoreCompactionEstimateTests
{
    [Fact]
    public async Task EstimatesTrackSavedHistoryIndependentlyOfTheFullTranscript()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        GatewayState state = CreateState(temp.SqlitePath);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kautuka:ContainerStateRoot"] = Path.GetDirectoryName(temp.SqlitePath),
        }).Build();
        var maf = new MafSessionStore(new KautukaDatabase(config));
        var store = CreateStore(state, maf);
        var session = AppendTranscript(store, store.CreateSession("agent", "ops-agent", "user-123"), pairCount: 12);
        int? raw = session.RawTranscriptEstimatedTokens;
        var compacted = store.CompactSession(session.Id, "manual", "Legacy summary")!;
        int baseline = compacted.EstimatedContextTokens!.Value;
        Assert.Equal(raw, compacted.RawTranscriptEstimatedTokens);
        Assert.True(raw > baseline);

        var ct = TestContext.Current.CancellationToken;
        string text = new string('x', 6000);
        var history = new System.Text.Json.Nodes.JsonObject
        {
            ["stateBag"] = new System.Text.Json.Nodes.JsonObject
            {
                ["InMemoryChatHistoryProvider"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["messages"] = System.Text.Json.JsonSerializer.SerializeToNode(new Microsoft.Extensions.AI.ChatMessage[]
                { new(Microsoft.Extensions.AI.ChatRole.User, text) }, KautukaJsonContext.Default.ChatMessageArray),
                },
            }
        };
        await maf.SaveAsync(session.Id, session.TargetId, "agent",
            System.Text.Json.JsonSerializer.SerializeToElement(history, KautukaJsonContext.Default.JsonObject), ct);
        var grew = store.CompactSession(session.Id, "manual", "Legacy summary")!;
        Assert.True(grew.EstimatedContextTokens > baseline + 1400);
        Assert.Equal(raw, grew.RawTranscriptEstimatedTokens);
    }

    private static GatewaySession AppendTranscript(GatewaySessionStore store, GatewaySession session, int pairCount)
    {
        GatewaySession current = session;
        for (int index = 0; index < pairCount; index++)
        {
            current = store.AppendMessages(
                current.Id,
                new GatewayMessage(
                    $"msg-user-{index}",
                    "user",
                    $"User request {index} with a detailed file path /workspace/src/File{index}.cs and a command dotnet test --filter Case{index}.",
                    DateTimeOffset.UtcNow.AddMinutes(index).ToString("O"),
                false,
                null,
                null),
                new GatewayMessage(
                    $"msg-assistant-{index}",
                    "assistant",
                    $"Assistant response {index} with tool output, next action, and a concrete decision that should survive compaction.",
                    DateTimeOffset.UtcNow.AddMinutes(index).AddSeconds(30).ToString("O"),
                    false,
                    null,
                    null,
                    ToolCalls: [new GatewayToolCall($"call-{index}", "run_shell", "ops-agent", "{\"command\":\"echo test\"}", "ok", "done", "superexec")]));
        }

        return current;
    }

    private static GatewaySessionStore CreateStore(GatewayState state, MafSessionStore maf)
        => new(
            state,
            new NoOpGatewayContinuationStore(),
            new NoOpConversationAssetStore(),
            new NoOpAgentMemoryEmbeddingQueue(),
            new SessionTitleService(),
            NullLogger<GatewaySessionStore>.Instance,
            new StaticPlatformConfigurationProvider(new PlatformConfiguration
            {
                Memory = new MemorySettings
                {
                    InjectionTokenBudget = 1024,
                },
            }), mafSessions: maf);

    private static GatewayState CreateState(string sqlitePath)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Kautuka:ContainerStateRoot"] = Path.GetDirectoryName(sqlitePath) ?? throw new InvalidOperationException("Expected sqlite path to include a parent directory."),
            })
            .Build();

        var database = new KautukaDatabase(config);
        database.EnsureReady();

        return GatewayState.FromDatabase(
            database,
            NullLogger<GatewayState>.Instance,
            new GatewayMemoryStore(),
            new SqliteAgentDefinitionStore(config),
            config,
            new NoOpWorkspaceRuntimeTool());
    }

    private sealed class StaticPlatformConfigurationProvider(PlatformConfiguration config) : IPlatformConfigurationProvider
    {
        public PlatformConfiguration GetCurrent() => config;
    }

    private sealed class NoOpWorkspaceRuntimeTool : IWorkspaceRuntimeTool
    {
        public WorkspaceRuntimeContext DescribeAgentWorkspace(string agentId, string? userId = null) => CreateContext("agent", agentId, userId);

        public WorkspaceRuntimeContext RebuildAgentWorkspace(string agentId, string? userId = null) => CreateContext("agent", agentId, userId);

        public bool DeleteAgentWorkspace(string agentId) => true;

        public Task<WorkspaceSandboxSession> SpawnAgentSandboxAsync(string agentId, string? userId = null, CancellationToken cancellationToken = default) => Task.FromResult(CreateSession("agent", agentId, userId));

        public Task<WorkspaceCommandResult> RunAgentShellAsync(string agentId, string command, string? userId = null, int? timeoutSeconds = null, CancellationToken cancellationToken = default) => Task.FromResult(new WorkspaceCommandResult("completed", 0, string.Empty, string.Empty));

        public Task<WorkspaceSandboxSession> InspectAgentSandboxAsync(string agentId, string? userId = null, CancellationToken cancellationToken = default) => Task.FromResult(CreateSession("agent", agentId, userId));

        public Task CloseAgentSandboxAsync(string agentId, string? userId = null, CancellationToken cancellationToken = default) => Task.CompletedTask;

        private static WorkspaceRuntimeContext CreateContext(string scopeType, string scopeId, string? userId)
            => new(scopeType, scopeId, userId, Path.GetTempPath(), "/workspace", "/workspace", "kautuka-base:latest", 120, [], new Dictionary<string, string>());

        private static WorkspaceSandboxSession CreateSession(string scopeType, string scopeId, string? userId)
            => new($"{scopeType}-{scopeId}", false, scopeType, scopeId, userId);
    }

    private sealed class TemporaryGatewayStateDirectory : IDisposable
    {
        private readonly string directoryPath;

        public TemporaryGatewayStateDirectory()
        {
            directoryPath = Path.Combine(Path.GetTempPath(), "kautuka-session-store-compaction-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directoryPath);
        }

        public string SqlitePath => Path.Combine(directoryPath, "kautuka.db");

        public void Dispose()
        {
            try
            {
                Directory.Delete(directoryPath, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
