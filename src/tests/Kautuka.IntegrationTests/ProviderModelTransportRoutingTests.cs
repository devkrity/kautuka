using System.Net;
using System.Text;
using System.Text.Json.Nodes;

using Kautuka.NetworkAccess.Client;

using Microsoft.Extensions.AI;

namespace Kautuka.IntegrationTests;

public sealed class ProviderModelTransportRoutingTests
{
    [Theory]
    [InlineData("chat")]
    [InlineData("stream")]
    [InlineData("embedding")]
    public async Task RuntimeModelSendsOnlyAfterAnExplicitRetry(string operation)
    {
        var checker = new RetryNetworkChecker();
        using var handler = new RecordingHandler();
        var provider = new OllamaAiClientProvider(defaultBaseUrl: "http://model.example.test",
            transportFactory: _ => new NetworkAccessCheckHandler(checker, handler));
        var settings = new JsonObject();
        using IDisposable scope = NetworkAccessContext.BeginScope("user-a", "agent-a", purpose: "agent-run");
        CancellationToken token = TestContext.Current.CancellationToken;
        using var chat = provider.TryCreate(settings, "model", null)!;
        using var embeddings = provider.TryCreateEmbeddingGenerator(settings, "model", null)!;

        await Assert.ThrowsAsync<NetworkAccessDeniedException>(SendAsync);
        Assert.Equal("agent-a", Assert.Single(checker.Targets).AgentId);
        checker.Allowed = true;
        Assert.Equal(0, handler.RequestCount);
        await SendAsync();
        Assert.Equal(1, handler.RequestCount);

        async Task SendAsync()
        {
            if (operation == "embedding") await embeddings.GenerateAsync(["hello"], cancellationToken: token);
            else if (operation == "stream")
            {
                await foreach (var _ in chat.GetStreamingResponseAsync([new(ChatRole.User, "hello")], cancellationToken: token)) { }
            }
            else await chat.GetResponseAsync([new(ChatRole.User, "hello")], cancellationToken: token);
        }
    }

    [Fact]
    public async Task DiscoveryUsesOptionalTransportForEveryProvider()
    {
        var handlers = new List<RecordingHandler>();
        HttpMessageHandler Create(INetworkAccessChecker? _)
        {
            var handler = new RecordingHandler();
            handlers.Add(handler);
            return handler;
        }
        var settings = new JsonObject { ["base_url"] = "http://example.test" };
        var openai = new OpenAiCompatibleProvider("openai", transportFactory: Create);
        var responses = new OpenAiResponsesCompatibleProvider(transportFactory: Create);
        var ollama = new OllamaAiClientProvider(transportFactory: Create);
        var google = new GoogleAiClientProvider(transportFactory: Create);
        CancellationToken token = TestContext.Current.CancellationToken;
        await openai.DiscoverModelsAsync(settings, "key", true, token);
        await responses.DiscoverModelsAsync(settings, "key", true, token);
        await ollama.DiscoverModelsAsync(settings, null, true, token);
        await google.DiscoverModelsAsync(settings, "key", true, token);
        Assert.Equal(4, handlers.Count);
        Assert.All(handlers, handler => Assert.True(handler.RequestCount > 0));
        Assert.True(handlers[0].Disposed);
        Assert.True(handlers[1].Disposed);
        Assert.True(handlers[2].Disposed);
    }

    [Fact]
    public async Task ExplicitResponsesHandlerRemainsCallerOwned()
    {
        using var explicitHandler = new RecordingHandler();
        var provider = new OpenAiResponsesCompatibleProvider(transportHandler: explicitHandler,
            transportFactory: _ => throw new InvalidOperationException("Unexpected transport factory call."));
        await provider.DiscoverModelsAsync(new JsonObject { ["base_url"] = "http://example.test" }, "key", true, TestContext.Current.CancellationToken);
        Assert.Equal(1, explicitHandler.RequestCount);
        Assert.False(explicitHandler.Disposed);
    }

    [Theory]
    [InlineData(false, "blank")]
    [InlineData(true, "blank")]
    [InlineData(false, "omitted")]
    [InlineData(true, "omitted")]
    [InlineData(true, "late")]
    [InlineData(true, "blank-then-late")]
    public async Task OpenAiCompatibleServerToolCallIdCanArriveBlankOmittedOrLate(bool streaming, string idMode)
    {
        using var transport = new BlankToolIdHandler(streaming, idMode);
        var provider = new OpenAiCompatibleProvider("openai", "http://model.example.test", transportFactory: _ => transport);
        using var client = new MalformedToolCallChatClient(provider.TryCreate(new JsonObject(), "model", "test-key")!);
        ChatMessage[] prompt = [new(ChatRole.User, "Find the invoice.")];
        var token = TestContext.Current.CancellationToken;
        var calls = new List<FunctionCallContent>();
        if (streaming)
        {
            await foreach (var update in client.GetStreamingResponseAsync(prompt, cancellationToken: token))
            {
                calls.AddRange(update.Contents.OfType<FunctionCallContent>());
            }
        }
        else
        {
            var response = await client.GetResponseAsync(prompt, cancellationToken: token);
            calls.AddRange(response.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>());
        }
        var call = Assert.Single(calls);
        Assert.False(string.IsNullOrWhiteSpace(call.CallId));
        if (idMode is "late" or "blank-then-late")
        {
            Assert.Equal("server-id", call.CallId);
        }
        Assert.Equal("lookup", call.Name);
        Assert.Equal("invoice", call.Arguments?["key"]?.ToString());
    }

    private sealed class BlankToolIdHandler(bool streaming, string idMode) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            const string completion = """
                {"id":"reply","object":"chat.completion","created":1,"model":"model","choices":[{"index":0,"message":{"role":"assistant","tool_calls":[{"id":"","type":"function","function":{"name":"lookup","arguments":"{\"key\":\"invoice\"}"}}]},"finish_reason":"tool_calls"}]}
                """;
            const string stream = """
                data: {"id":"reply","object":"chat.completion.chunk","created":1,"model":"model","choices":[{"index":0,"delta":{"role":"assistant","tool_calls":[{"index":0,"id":"","type":"function","function":{"name":"lookup","arguments":"{\"key\":\"invoice\"}"}}]},"finish_reason":"tool_calls"}]}

                data: [DONE]


                """;
            string body = streaming ? stream : completion;
            if (idMode is "omitted" or "late")
            {
                body = body.Replace("\"id\":\"\",", string.Empty, StringComparison.Ordinal);
            }
            if (idMode is "late" or "blank-then-late")
            {
                const string idUpdate = """
                    data: {"id":"reply","object":"chat.completion.chunk","created":1,"model":"model","choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"id":"server-id"}]}}]}

                    data: [DONE]
                    """;
                body = body.Replace("data: [DONE]", idUpdate, StringComparison.Ordinal);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, streaming ? "text/event-stream" : "application/json"),
            });
        }
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        internal int RequestCount { get; private set; }
        internal bool Disposed { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            string body = request.RequestUri?.AbsolutePath switch
            {
                "/api/chat" => """{"model":"model","created_at":"2026-01-01T00:00:00Z","message":{"role":"assistant","content":"ready"},"done":true}""",
                "/api/embed" => """{"model":"model","embeddings":[[1.0]]}""",
                _ => """{"data":[],"models":[]}""",
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) Disposed = true;
            base.Dispose(disposing);
        }
    }

}

internal sealed class RetryNetworkChecker : INetworkAccessChecker
{
    public bool Allowed { get; set; }
    public List<OutboundTarget> Targets { get; } = [];

    public Task<NetworkAccessCheckResult> CheckAsync(OutboundTarget target, CancellationToken cancellationToken = default)
    {
        Targets.Add(target);
        return Task.FromResult(Allowed ? NetworkAccessCheckResult.CreateAllowed("rule_user")
            : NetworkAccessCheckResult.CreateDenied("no_rule", "pending-request"));
    }
}
