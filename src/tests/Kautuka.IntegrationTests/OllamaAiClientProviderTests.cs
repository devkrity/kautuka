using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Kautuka.Gateway.Domain.Execution;
using Kautuka.NetworkAccess.Client;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;

using OllamaSharp;

namespace Kautuka.IntegrationTests;

public sealed class OllamaAiClientProviderTests
{
    [Theory]
    [InlineData("muse-glimmer:latest", """{"capabilities":["completion","vision"]}""", true)]
    [InlineData("arbitrary:tag", """{"capabilities":["vision"]}""", true)]
    [InlineData("gemma4:12b", """{"capabilities":["tools"]}""", false)]
    [InlineData("gemma4:12b", "{}", false)]
    [InlineData("gemma4:12b", """{"capabilities":"vision"}""", false)]
    [InlineData("other", "invalid", false)]
    public async Task VisionComesFromShowInsteadOfTheModelName(string model, string payload, bool expected)
    {
        var handler = new CapturingHandler(payload);
        var provider = new OllamaAiClientProvider(defaultBaseUrl: "http://localhost:11434", transportFactory: _ => handler);
        Assert.Equal(expected, await provider.SupportsImageInputAsync(new JsonObject(), model, TestContext.Current.CancellationToken));
        Assert.Equal("/api/show", handler.RequestPath);
        Assert.Contains(model, handler.LastRequestBody!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{\"error\":\"model 'test' not found\"}", "ollama_model_missing", "model 'test'")]
    [InlineData("{\"error\":\"model 'private-value' not found\"}", "ollama_not_found", "provider address")]
    [InlineData("<html>private-value</html>", "ollama_not_found", "provider address")]
    public async Task ChatNotFoundDistinguishesMissingModelFromProxy(string body, string code, string expected)
    {
        var address = new Uri("http://localhost:11434");
        var checker = new FixtureChecker(address);
        var provider = new OllamaAiClientProvider(defaultBaseUrl: address.AbsoluteUri, checker: checker,
            transportFactory: _ => new NetworkAccessCheckHandler(checker, new CapturingHandler(body, HttpStatusCode.NotFound)));
        using var client = provider.TryCreate(new JsonObject(), "test", null)!;
        var error = await Assert.ThrowsAsync<ModelToolCallException>(async () =>
        {
            await foreach (var _ in client.GetStreamingResponseAsync("hello", cancellationToken: TestContext.Current.CancellationToken)) { }
        });
        Assert.Equal(code, error.Code);
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("private-value", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("invalid arguments in call to tool private-value", "invalid_tool_arguments")]
    [InlineData("unexpected failure private-value", "provider_stream_error")]
    public async Task TerminalErrorFrameSurvivesStreamingWithoutLeakingPayload(string diagnostic, string code)
    {
        var address = new Uri("http://localhost:11434");
        var checker = new FixtureChecker(address);
        var frames = """
            {"model":"test","message":{"role":"assistant","thinking":"working"},"done":false}
            """ + "\n" + new JsonObject { ["error"] = diagnostic }.ToJsonString() + "\n";
        var provider = new OllamaAiClientProvider(defaultBaseUrl: address.AbsoluteUri, checker: checker,
            transportFactory: _ => new NetworkAccessCheckHandler(checker, new CapturingHandler(frames)));
        using var client = provider.TryCreate(new JsonObject(), "test", null)!;
        var error = await Assert.ThrowsAsync<ModelToolCallException>(async () =>
        {
            await foreach (var _ in client.GetStreamingResponseAsync("hello", cancellationToken: TestContext.Current.CancellationToken)) { }
        });
        Assert.Equal(code, error.Code);
        Assert.DoesNotContain("private-value", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StopInterruptsSilentResponseBodyWithoutClosingConcurrentChat()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using WebApplication server = builder.Build();
        int requests = 0;
        server.MapPost("/api/chat", async (HttpContext context) =>
        {
            int number = Interlocked.Increment(ref requests);
            await context.Request.Body.CopyToAsync(Stream.Null, context.RequestAborted);
            context.Response.ContentType = "application/x-ndjson";
            await context.Response.WriteAsync(
                """{"model":"test","created_at":"2026-01-01T00:00:00Z","message":{"role":"assistant","content":"first"},"done":false}""" + "\n",
                context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);
            try
            {
                await release.Task.WaitAsync(context.RequestAborted);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                if (number == 1) disconnected.TrySetResult();
                return;
            }
            await context.Response.WriteAsync(
                """{"model":"test","created_at":"2026-01-01T00:00:01Z","message":{"role":"assistant","content":"last"},"done":true}""" + "\n",
                context.RequestAborted);
        });
        await server.StartAsync(timeout.Token);
        var address = new Uri(server.Urls.Single());
        var provider = new OllamaAiClientProvider(defaultBaseUrl: address.AbsoluteUri, checker: new FixtureChecker(address));
        using IChatClient client = provider.TryCreate(new JsonObject(), "test", null)!;
        async Task<string> ReadAsync(TaskCompletionSource started, CancellationToken token)
        {
            var buffer = new StringBuilder();
            await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(
                               [new(ChatRole.User, "hello")], cancellationToken: token))
            {
                buffer.Append(update.Text);
                if (buffer.Length > 0) started.TrySetResult();
            }
            return buffer.ToString();
        }

        Task<string> stopped = ReadAsync(received, stop.Token);
        try
        {
            await received.Task.WaitAsync(timeout.Token);
            Task<string> other = ReadAsync(secondReceived, timeout.Token);
            await secondReceived.Task.WaitAsync(timeout.Token);
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stopped.WaitAsync(TimeSpan.FromSeconds(4), timeout.Token));
            await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(4), timeout.Token);
            Assert.False(other.IsCompleted);
            release.TrySetResult();
            Assert.Equal("firstlast", await other.WaitAsync(timeout.Token));
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [Fact]
    public void StreamingRejectsUncheckedTransport()
    {
        var provider = new OllamaAiClientProvider(defaultBaseUrl: "http://localhost:11434",
            transportFactory: _ => new CapturingHandler(string.Empty));
        Assert.Throws<InvalidOperationException>(() => provider.TryCreate(new JsonObject(), "test", null));
    }

    [Fact]
    public void TryCreateUsesNativeOllamaApiClient()
    {
        var provider = new OllamaAiClientProvider(defaultBaseUrl: "http://localhost:11434");
        IChatClient? client = provider.TryCreate(new JsonObject(), "gemma4:12b", apiKey: null);

        Assert.NotNull(client);
        Assert.IsType<OllamaApiClient>(client.GetService<OllamaApiClient>());
    }

    [Fact]
    public void TryCreateEmbeddingGeneratorReturnsNativeOllamaApiClient()
    {
        var provider = new OllamaAiClientProvider(defaultBaseUrl: "http://localhost:11434");
        IEmbeddingGenerator<string, Embedding<float>>? client =
            provider.TryCreateEmbeddingGenerator(new JsonObject(), "gemma4:12b", apiKey: null);

        Assert.NotNull(client);
        Assert.IsType<OllamaApiClient>(client);
    }

    [Fact]
    public void TryCreateRequiresBaseUrl()
    {
        var provider = new OllamaAiClientProvider(defaultBaseUrl: null);
        Assert.Null(provider.TryCreate(new JsonObject(), "gemma4:12b", apiKey: null));
    }

    /// <summary>
    /// Regression for nested AAAT / tool continuation: OllamaSharp maps
    /// <see cref="FunctionResultContent"/> through internal
    /// <c>OllamaFunctionResultContent</c>. Our incomplete public AOT mirror omitted that
    /// type and threw at Path <c>$.Messages</c> after invoke_agent_roller approval.
    /// </summary>
    [Fact]
    public async Task ChatRequestWithFunctionResultSerializesAgainstProviderClientOptions()
    {
        var handler = new CapturingHandler(
            """
            {"model":"gemma4:12b","created_at":"2026-01-01T00:00:00Z","message":{"role":"assistant","content":"rolled 7"},"done":true}
            """);
#pragma warning disable CA2000
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://ollama.test/") };
#pragma warning restore CA2000

        // Same construction path as OllamaAiClientProvider (built-in OllamaSharp context).
        var client = new OllamaApiClient(
            http,
            "gemma4:12b",
            ResolveOllamaSharpJsonContextForTest());

        ChatMessage[] messages =
        [
            new(ChatRole.User, "roll a d222"),
            new(ChatRole.Assistant,
            [
                new FunctionCallContent(
                    "call-1",
                    "invoke_agent_roller",
                    new Dictionary<string, object?> { ["message"] = "roll a d222" }),
            ]),
            new(ChatRole.Tool,
            [
                new FunctionResultContent("call-1", """{"roll":7}"""),
            ]),
        ];

        // This is the wire path that previously threw JsonTypeInfo for OllamaFunctionResultContent.
        ChatResponse response = await ((IChatClient)client).GetResponseAsync(
            messages,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Contains("rolled", response.Text, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(handler.LastRequestBody);
        Assert.Contains("\"role\":\"tool\"", handler.LastRequestBody, StringComparison.Ordinal);
        Assert.Contains("CallId", handler.LastRequestBody, StringComparison.Ordinal);
    }

    /// <summary>
    /// Proves the incomplete public mirror still fails the tool-result path — so the
    /// provider must not use it as the primary TypeInfoResolver.
    /// </summary>
    [Fact]
    public async Task IncompletePublicAotMirrorCannotSerializeFunctionResults()
    {
        var handler = new CapturingHandler(
            """
            {"model":"x","created_at":"2026-01-01T00:00:00Z","message":{"role":"assistant","content":"ok"},"done":true}
            """);
#pragma warning disable CA2000
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://ollama.test/") };
#pragma warning restore CA2000

        var client = new OllamaApiClient(http, "x", OllamaSharpAotJsonContext.Default);

        ChatMessage[] messages =
        [
            new(ChatRole.Tool, [new FunctionResultContent("call-1", """{"roll":7}""")]),
        ];

        NotSupportedException ex = await Assert.ThrowsAsync<NotSupportedException>(async () =>
            await ((IChatClient)client).GetResponseAsync(
                messages,
                cancellationToken: TestContext.Current.CancellationToken));

        Assert.Contains("OllamaFunctionResultContent", ex.Message, StringComparison.Ordinal);
    }

    private static JsonSerializerContext ResolveOllamaSharpJsonContextForTest()
    {
        Type contextType = Type.GetType("OllamaSharp.Models.JsonSourceGenerationContext, OllamaSharp", throwOnError: true)!;
        return (JsonSerializerContext)contextType
            .GetProperty("Default", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!
            .GetValue(null)!;
    }

    internal sealed class FixtureChecker(Uri address) : INetworkAccessChecker
    {
        public Task<NetworkAccessCheckResult> CheckAsync(OutboundTarget target, CancellationToken cancellationToken = default)
            => Task.FromResult(target.Host == address.IdnHost && target.Port == address.Port && target.Scheme == address.Scheme
                ? NetworkAccessCheckResult.CreateAllowed("fixture")
                : NetworkAccessCheckResult.CreateDenied("fixture"));
    }

    internal sealed class CapturingHandler(string responseBody, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public string? RequestPath { get; private set; }
        public string? LastRequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestPath = request.RequestUri?.AbsolutePath;
            if (request.Content is not null)
            {
                LastRequestBody = await request.Content.ReadAsStringAsync(cancellationToken);
            }

            var response = new HttpResponseMessage(status)
            {
                Content = new StringContent(responseBody, Encoding.UTF8, "application/x-ndjson"),
            };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/x-ndjson");
            return response;
        }
    }
}
