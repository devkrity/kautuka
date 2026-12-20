using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

using Kautuka.Gateway.Domain.Execution;

using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kautuka.IntegrationTests;

public sealed class MafSessionJsonTests
{
    [Fact]
    public void ReplayKeepsOwnerMessagesAndToolPairsButRemovesDuplicateDeliveryBytesAndDiagnosticEcho()
    {
        using var original = JsonDocument.Parse("""
            {"stateBag":{"other":{"data":"retained"},"InMemoryChatHistoryProvider":{"messages":[
             {"role":"user","contents":[{"$type":"text","text":"same request"}]},
             {"role":"assistant","messageId":"call-1","contents":[{"$type":"functionCall","callId":"C","name":"example"}]},
             {"role":"tool","contents":[{"$type":"functionResult","callId":"C","result":{"content":[{"type":"resource","fileName":"example.dat","contentBase64":"QUJD"}]}}]},
             {"role":"assistant","messageId":"call-1","contents":[{"$type":"functionCall","callId":"C","name":"example"}]},
             {"role":"assistant","contents":[{"$type":"reasoning","text":"synthetic diagnostic"},{"$type":"text","text":"synthetic\ndiagnostic"}]},
             {"role":"assistant","contents":[{"$type":"text","text":"Actual answer."}]},
             {"role":"user","contents":[{"$type":"text","text":"same request"}]},
             {"role":"assistant","contents":[{"$type":"reasoning","text":"signed","protectedData":"preserve"},{"$type":"functionCall","callId":"pending","name":"another"}]}
            ]}}}
            """);
        JsonElement replay = MafSessionJson.PrepareHistoryForReplay(original.RootElement);
        Assert.True(MafSessionStore.TryGetHistory(replay, out var messages));
        Assert.Equal(6, messages.GetArrayLength());
        Assert.Equal("user", messages[0].GetProperty("role").GetString());
        Assert.Equal("user", messages[4].GetProperty("role").GetString());
        Assert.Contains("Actual answer.", replay.GetRawText(), StringComparison.Ordinal);
        Assert.Contains("example.dat", replay.GetRawText(), StringComparison.Ordinal);
        Assert.Contains("protectedData", replay.GetRawText(), StringComparison.Ordinal);
        Assert.Contains("pending", replay.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("contentBase64", replay.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("diagnostic", replay.GetRawText(), StringComparison.Ordinal);
        Assert.Contains("contentBase64", original.RootElement.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public void MafHistorySerializerOnlyResolvesAttributionThroughReflection()
    {
        JsonSerializerOptions options = AgentAbstractionsJsonUtilities.DefaultOptions;

        Assert.True(options.IsReadOnly);
        if (JsonSerializer.IsReflectionEnabledByDefault)
        {
            JsonTypeInfo attribution = options.GetTypeInfo(typeof(AgentRequestMessageSourceAttribution));
            Assert.IsType<DefaultJsonTypeInfoResolver>(attribution.OriginatingResolver);
        }
        else
        {
            Assert.False(options.TryGetTypeInfo(typeof(AgentRequestMessageSourceAttribution), out _));
        }
    }

    [Fact]
    public async Task StripAgentRequestMessageAttributionsRemovesAttributionBeforeSerialize()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        using var client = new NoOpChatClient();
        var configuredHistory = new InMemoryChatHistoryProvider(new InMemoryChatHistoryProviderOptions { StateKey = "trial-history" });
        AIAgent agent = new ChatClientAgent(client, new ChatClientAgentOptions { ChatHistoryProvider = configuredHistory })
            .AsBuilder().UseOpenTelemetry().Build(services);

        AgentSession session = await agent.CreateSessionAsync(TestContext.Current.CancellationToken);
        var history = Assert.IsType<InMemoryChatHistoryProvider>(agent.GetService<InMemoryChatHistoryProvider>());
        Assert.Same(configuredHistory, history);
        Assert.Empty(history.GetMessages(session));
        ChatMessage tagged = new ChatMessage(ChatRole.User, "roll a d999")
            .WithAgentRequestMessageSource(AgentRequestMessageSourceType.External, "test-user");
        history.SetMessages(session, [tagged]);

        Assert.True(tagged.AdditionalProperties?.ContainsKey(AgentRequestMessageSourceAttribution.AdditionalPropertiesKey) == true);

        MafSessionJson.StripAgentRequestMessageAttributions(history.GetMessages(session));

        Assert.False(tagged.AdditionalProperties?.ContainsKey(AgentRequestMessageSourceAttribution.AdditionalPropertiesKey) == true);

        JsonElement serialized = await agent.SerializeSessionAsync(session, cancellationToken: TestContext.Current.CancellationToken);
        string json = serialized.GetRawText();
        Assert.Contains("roll a d999", json, StringComparison.Ordinal);
        Assert.DoesNotContain("_attribution", json, StringComparison.Ordinal);
        AgentSession restored = await agent.DeserializeSessionAsync(serialized, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("roll a d999", Assert.Single(history.GetMessages(restored)).Text);
    }

    [Theory]
    [InlineData("InMemoryChatHistoryProvider")]
    [InlineData("configured-history")]
    public async Task ParentContinuationRebuildsTheExactCallerToolCallFromSavedHistory(string stateKey)
    {
        using var client = new NoOpChatClient();
        var agent = new ChatClientAgent(client, new ChatClientAgentOptions
        {
            ChatHistoryProvider = new InMemoryChatHistoryProvider(new InMemoryChatHistoryProviderOptions { StateKey = stateKey }),
        });
        string snapshot = $$$$"""
            {"stateBag":{"{{{{stateKey}}}}":{"messages":[{"role":"assistant","contents":[
                {"$type":"functionCall","callId":"other-call","name":"invoke_agent_roller","arguments":{"message":"roll a d100"}},
                {"$type":"functionCall","callId":"caller-call","name":"invoke_agent_roller","arguments":{"message":"roll a d222"}},
                {"$type":"functionCall","callId":"no-args","name":"invoke_agent_roller"}
            ]}]}}}
            """;
        CancellationToken ct = TestContext.Current.CancellationToken;

        FunctionCallContent? callerCall = await AgentChatService.ReadCallerToolCallAsync(agent, snapshot, "caller-call", ct);
        Assert.Null(await AgentChatService.ReadCallerToolCallAsync(agent, snapshot, "CALLER-CALL", ct));
        Assert.Null(Assert.IsType<FunctionCallContent>(
            await AgentChatService.ReadCallerToolCallAsync(agent, snapshot, "no-args", ct)).Arguments);

        var response = new ToolApprovalResponseInfo("child-approval", "caller-call", "invoke_agent_roller",
            ArgumentsJson: null, Approved: true, Reason: null, ResultJson: """{"result":"73"}""");
        IList<ChatMessage> messages = AgentChatService.BuildApprovalTurnMessages(
            "caller-session", "user-1", string.Empty, response, NullLogger.Instance, callerToolCall: callerCall);

        Assert.Collection(messages,
            message =>
            {
                Assert.Equal(ChatRole.Assistant, message.Role);
                var call = Assert.IsType<FunctionCallContent>(Assert.Single(message.Contents));
                Assert.Equal("caller-call", call.CallId);
                Assert.Equal("roll a d222", Assert.IsType<JsonElement>(call.Arguments!["message"]).GetString());
            },
            message =>
            {
                Assert.Equal(ChatRole.Tool, message.Role);
                Assert.Equal("caller-call", Assert.IsType<FunctionResultContent>(Assert.Single(message.Contents)).CallId);
            });
    }

    private sealed class NoOpChatClient : IChatClient
    {
        public void Dispose()
        {
        }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
            => Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, "ok")]));

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
            => Empty();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        private static async IAsyncEnumerable<ChatResponseUpdate> Empty()
        {
            await Task.CompletedTask;
            yield break;
        }
    }
}
