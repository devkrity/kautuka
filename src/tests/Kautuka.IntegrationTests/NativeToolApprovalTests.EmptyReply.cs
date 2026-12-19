using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Assets;
using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Sandbox;
using Kautuka.Gateway.Domain.Stores;
using Kautuka.Gateway.Infrastructure.ModelCapability;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Kautuka.IntegrationTests;

public sealed partial class NativeToolApprovalTests
{
    [Theory]
    [InlineData("empty", "empty_response")]
    [InlineData("whitespace", "empty_response")]
    [InlineData("reasoning", "model_length_limit")]
    [InlineData("missing", "tool_execution_failed")]
    [InlineData("tool", "empty_response")]
    [InlineData("empty-view", "empty_response")]
    [InlineData("provider-timeout", "timed_out")]
    [InlineData("file-timeout", "timed_out")]
    [InlineData("file", null)]
    [InlineData("file-view", null)]
    [InlineData("view", null)]
    [InlineData("text", null)]
    public async Task StreamRequiresAnAnswerOrDeliveredOutput(string scenario, string? failure)
    {
        using var workspace = new ObservationDirectory();
        if (scenario == "file-view")
        {
            string directory = Directory.CreateDirectory(Path.Combine(workspace.Root, "view-files", "sample")).FullName;
            await File.WriteAllTextAsync(Path.Combine(directory, "report.txt"), "Report", TestContext.Current.CancellationToken);
        }
        var client = new EmptyReplyClient(scenario);
        JsonNode toolResult = scenario switch
        {
            "file" or "file-timeout" => new JsonObject
            {
                ["artifacts"] = new JsonArray(new JsonObject { ["fileName"] = "report.txt", ["text"] = "Report" }),
            },
            "file-view" => JsonNode.Parse("""
                {"structured_content":{"view":{"viewId":"sample","blocks":[
                {"type":"file","name":"report.txt","path":"view-files/sample/report.txt","assetId":"forged"}
                ]}}}
                """)!,
            "view" => JsonNode.Parse("""{"structured_content":{"view":{"blocks":[{"type":"text","text":"Report"}]}}}""")!,
            "empty-view" => JsonNode.Parse("""{"structured_content":{"view":{"blocks":[]}}}""")!,
            _ => new JsonObject { ["fileDelivered"] = true },
        };
        var tool = new McpProxyAIFunction("create_report", "Create report", JsonSerializer.SerializeToElement(new { type = "object" }),
            (_, _) => ValueTask.FromResult<object?>(toolResult));
        await using var fixture = await PersonaSettingsEndpointsTests.PersonaApiFixture.CreateAsync(services =>
        {
            services.AddSingleton<IPlatformConfigurationProvider>(new FixedConfiguration());
            services.AddSingleton(new KautukaAiClientFactory([new FakeProvider(client)], null!));
            services.AddSingleton<IAgentToolCatalog>(new Catalogue(tool));
            services.AddSingleton<IWorkspaceRuntimeTool>(new Workspace(workspace.Root));
            services.AddSingleton<IModelCapabilityService>(new ThinkingCapabilities());
            services.AddSingleton<IAgentExecutionReadinessService>(new Ready());
        });
        string token = await fixture.LoginAsBootstrapAdminAsync();
        using var helper = await fixture.SendJsonAsync(HttpMethod.Put, "/api/settings/agents/helper",
            new { name = "Helper", modelId = "model" }, token);
        string owner = fixture.Services.GetRequiredService<GatewayState>().Users["admin"].Id;
        var session = fixture.Services.GetRequiredService<IGatewaySessionStore>().CreateSession("agent", "helper", owner);
        using var request = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            target_id = "helper",
            session_id = session.Id,
            user_id = owner,
            message = "Prepare the report",
            source = "chat",
        }));
        var chat = fixture.Services.GetRequiredService<IChatGatewayService>();
        var events = new List<NaradPersistedEvent>();
        await foreach (var item in chat.StreamChatAsync(request.RootElement, cancellationToken: TestContext.Current.CancellationToken))
            events.Add(item);

        string? root = Assert.Single(events, item => item.EventType == NaradEventTypes.RunStarted).RootRunId;
        Assert.NotNull(root);
        var history = fixture.Services.GetRequiredService<IRuntimeEventHistoryReader>().ReadRootHistory(root);
        foreach (var stream in new IEnumerable<NaradPersistedEvent>[] { events, history })
        {
            var terminal = Assert.Single(stream, item => NaradEventTypes.IsRootRunTerminalEventType(item.EventType));
            Assert.Equal(failure is null ? NaradEventTypes.RunFinished : NaradEventTypes.RunError, terminal.EventType);
            Assert.Equal(failure, NaradPersistedEventReader.String(terminal, "code"));
            Assert.Equal(scenario == "text" ? "Report" : null, NaradPersistedEventReader.String(terminal, "response"));
            Assert.DoesNotContain(stream, item => item.EventType == NaradEventTypes.MessageTextDelta
                && item.EventJson.Contains("internal-only", StringComparison.Ordinal));
            if (scenario == "file-timeout")
                Assert.Contains("A file was delivered before this error", NaradPersistedEventReader.String(terminal, "message"), StringComparison.Ordinal);
            if (scenario == "missing")
            {
                var finished = Assert.Single(stream, item => item.EventType == NaradEventTypes.ToolCallFinished);
                Assert.Equal("error", NaradPersistedEventReader.String(finished, "outcome"));
            }
            if (scenario == "tool") Assert.Contains(stream, item => item.EventType == NaradEventTypes.ToolCallFinished);
        }
        if (scenario == "view")
        {
            // View events belong to the session journal and have no root sequence.
            Assert.Contains(events, item => item.EventType == NaradEventTypes.ViewOpened);
            var store = fixture.Services.GetRequiredService<IAgentDefinitionStore>();
            var replay = store.ListNaradSessionHistoryFull(store.GetStorageLocatorKey("helper"), session.Id);
            Assert.Contains(replay, item => item.EventType == NaradEventTypes.ViewOpened);
        }
        if (scenario is "file" or "file-timeout" or "file-view")
        {
            var assets = fixture.Services.GetRequiredService<IConversationAssetStore>().ListSessionAssets(session.Id, owner);
            Assert.Equal("report.txt", Assert.Single(assets).FileName);
            if (scenario == "file-view")
            {
                var opened = Assert.Single(events, item => item.EventType == NaradEventTypes.ViewOpened);
                JsonElement block = NaradPersistedEventReader.ParseBody(opened).GetProperty("model").GetProperty("blocks")[0];
                Assert.Equal(assets[0].Id, block.GetProperty("assetId").GetString());
            }
        }
    }

    private sealed class ThinkingCapabilities : IModelCapabilityService
    {
        public ValueTask<ModelCapabilityProfile> GetOrProbeAsync(ModelCapabilityKey key, IChatClient rawClient, CancellationToken ct = default)
            => ValueTask.FromResult(ModelCapabilityProfile.CreateNew(key, new(), new() { ReasoningMayBeOnlyOutput = true }));
        public ValueTask RecordObservationAsync(ModelCapabilityKey key, RuntimeObservation observation, CancellationToken ct = default)
            => ValueTask.CompletedTask;
    }

    private sealed class EmptyReplyClient(string scenario) : IChatClient
    {
        private int calls;

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            if (++calls == 1 && scenario == "missing")
                yield return new ChatResponseUpdate { Contents = [new FunctionCallContent("call", "write_ppx", new Dictionary<string, object?>())] };
            else if (calls == 1 && scenario is "file" or "file-timeout" or "file-view" or "view" or "empty-view" or "tool")
                yield return new ChatResponseUpdate { Contents = [new FunctionCallContent("call", "create_report", new Dictionary<string, object?>())] };
            else if (scenario is "provider-timeout" or "file-timeout")
                throw new TaskCanceledException("HTTP deadline.", new TimeoutException());
            else if (scenario == "reasoning")
                yield return new ChatResponseUpdate { Contents = [new TextReasoningContent("internal-only")], FinishReason = ChatFinishReason.Length };
            else if (scenario is "whitespace" or "text")
                yield return new ChatResponseUpdate { Contents = [new TextContent(scenario == "text" ? "Report" : "  ")] };
        }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
