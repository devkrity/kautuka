using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Kautuka.IntegrationTests;

public sealed class MafSessionJsonTests
{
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
