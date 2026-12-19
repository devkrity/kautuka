using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Memory;
using Kautuka.Gateway.Domain.Sandbox;
using Kautuka.Gateway.Domain.Stores;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using OpenTelemetry;
using OpenTelemetry.Trace;

namespace Kautuka.IntegrationTests;

public sealed partial class NativeToolApprovalTests
{
    [Fact]
    public async Task SavingRawCaptureChangesNextReplyTelemetryInBothDirections()
    {
        const string captureEnv = "OTEL_INSTRUMENTATION_GENAI_CAPTURE_MESSAGE_CONTENT";
        string? oldValue = Environment.GetEnvironmentVariable(captureEnv);
        Environment.SetEnvironmentVariable(captureEnv, "true");
        try
        {
            var exported = new ConcurrentQueue<Activity>();
            var logs = new ReplyLogCapture();
            int toolRuns = 0;
            AIFunction tool = AIFunctionFactory.Create(ExecuteTelemetryTool, "echo_marker");
            string ExecuteTelemetryTool(string value)
            {
                toolRuns++;
                if (value == "argument-tool-failure")
                {
                    throw new InvalidOperationException("private-tool-error " + value + " private-tool-result");
                }

                return value.Replace("argument", "result", StringComparison.Ordinal);
            }
            await using var fixture = await PersonaSettingsEndpointsTests.PersonaApiFixture.CreateAsync(services =>
            {
                services.AddSingleton(new KautukaAiClientFactory([new FakeProvider(new TelemetryReplyClient())], null!));
                services.AddSingleton<IAgentToolCatalog>(new Catalogue(tool));
                services.AddSingleton<IWorkspaceRuntimeTool>(new Workspace());
                services.AddSingleton<IModelCapabilityService>(new Capabilities());
                services.AddSingleton<IAgentExecutionReadinessService>(new Ready());
                services.AddSingleton<ILoggerProvider>(logs);
                services.AddOpenTelemetry().WithTracing(tracing => tracing.AddProcessor(new ReplyActivityCapture(exported)));
            });
            string token = await fixture.LoginAsBootstrapAdminAsync();
            using JsonDocument provider = await fixture.SendJsonAsync(HttpMethod.Post, "/api/settings/providers/save",
                new { id = "capture-provider", type = "ollama", settings = new { base_url = "http://localhost:11434" } }, token);
            using JsonDocument model = await fixture.SendJsonAsync(HttpMethod.Post, "/api/settings/models/save",
                new { id = "capture-model", providerId = "capture-provider", modelName = "fake", settings = new { } }, token);
            using JsonDocument helper = await fixture.SendJsonAsync(HttpMethod.Put, "/api/settings/agents/capture-helper",
                new { name = "Capture Helper", modelId = "capture-model" }, token);

            var state = fixture.Services.GetRequiredService<GatewayState>();
            // This key was written by older releases and remains valid persisted settings data.
            state.PersistRawSettingsAuthoritatively(new Dictionary<string, string> { ["system.observability.include_binary_content"] = "false" });
            string owner = state.Users["admin"].Id;
            var sessions = fixture.Services.GetRequiredService<IGatewaySessionStore>();
            GatewaySession session = sessions.CreateSession("agent", "capture-helper", owner);
            var chat = fixture.Services.GetRequiredService<IChatGatewayService>();

            foreach ((string marker, bool enabled) in new[] { ("first", false), ("second", true), ("third", false) })
            {
                using JsonDocument settings = await fixture.SendJsonAsync(HttpMethod.Put, "/api/settings/advanced",
                    new { system = new { observability = new { captureMessageContent = enabled, includeBinaryContent = false } } }, token);
                JsonElement observability = settings.RootElement.GetProperty("system").GetProperty("observability");
                Assert.Equal(enabled, observability.GetProperty("captureMessageContent").GetBoolean());
                Assert.False(observability.TryGetProperty("includeBinaryContent", out _));
                Assert.Equal("true", Environment.GetEnvironmentVariable(captureEnv));

                exported.Clear();
                IReadOnlyList<NaradPersistedEvent> events = await RunReplyAsync(marker);

                Assert.DoesNotContain(events, item => item.EventType == NaradEventTypes.RunError);
                Assert.True(events.Any(item => item.EventType == NaradEventTypes.MessageTextDelta
                    && item.EventJson.Contains("reply-" + marker, StringComparison.Ordinal)),
                    $"Expected the reply for {marker}. Observed {string.Join(", ", events.Select(item => item.EventType))} with {toolRuns} tool runs.");
                Assert.All(events.Where(item => item.EventType == NaradEventTypes.ProgressRecorded),
                    item => Assert.DoesNotContain("argument-" + marker, item.EventJson, StringComparison.Ordinal));

                Activity[] modelSpans = exported.Where(span => span.Source.Name == "Experimental.Microsoft.Extensions.AI").ToArray();
                Activity[] agentSpans = exported.Where(span => span.Source.Name == "Experimental.Microsoft.Agents.AI").ToArray();
                var timings = exported.SelectMany(span => span.Events).Where(item => item.Name == "model.turn").ToArray();
                Assert.Equal(2, timings.Length);
                Assert.Contains(timings, item => item.Tags.Any(tag => tag.Key == "first_tool_ms"));
                Assert.Contains(timings, item => item.Tags.Any(tag => tag.Key == "first_text_ms"));
                Assert.All(timings, item => Assert.All(item.Tags, tag => Assert.True(tag.Value is int or long or bool)));
                Assert.NotEmpty(modelSpans);
                Assert.NotEmpty(agentSpans);
                foreach (Activity[] spans in new[] { modelSpans, agentSpans })
                {
                    Assert.Equal(enabled, spans.Any(span => span.GetTagItem("gen_ai.input.messages") is string inputs
                        && inputs.Contains("prompt-" + marker, StringComparison.Ordinal)));
                }

                string telemetry = string.Join("\n", modelSpans.Concat(agentSpans)
                    .SelectMany(span => span.Tags.Select(tag => tag.Value).Append(span.StatusDescription)));
                foreach (string kind in new[] { "prompt", "argument", "result", "reply" })
                {
                    Assert.Equal(enabled, telemetry.Contains(kind + "-" + marker, StringComparison.Ordinal));
                }
                if (!enabled)
                {
                    Assert.DoesNotContain("prompt-second", telemetry, StringComparison.Ordinal);
                    Assert.DoesNotContain("argument-second", telemetry, StringComparison.Ordinal);
                }

                await AssertFailureAsync("tool-failure", "tool.execute", "ExecuteTelemetryTool",
                    "private-tool-error argument-tool-failure private-tool-result", enabled);
                await AssertFailureAsync("failure", "model.call", nameof(TelemetryReplyClient.GetResponseAsync),
                    "private-provider-error prompt-failure private-provider-result", enabled);
            }

            using JsonDocument enableCapture = await fixture.SendJsonAsync(HttpMethod.Put, "/api/settings/advanced",
                new { system = new { observability = new { captureMessageContent = true } } }, token);
            var memoryProcessor = (IMemoryExtractionProcessor)chat;
            foreach (bool originCapture in new[] { false, true })
            {
                exported.Clear();
                logs.Messages.Clear();
                var job = new MemoryExtractionJob("queued-reply", "agent", "capture-helper", session.Id,
                    "queued-memory-private-marker", "assistant", 1, originCapture);
                Assert.False(await memoryProcessor.ProcessMemoryExtractionAsync(job, TestContext.Current.CancellationToken));
                Activity failure = Assert.Single(exported, span => Equals(span.GetTagItem("kautuka.failure.operation"), "memory.extract"));
                Assert.Equal(originCapture, failure.StatusDescription?.Contains("queued-memory-private-marker", StringComparison.Ordinal) == true);
                string log = Assert.Single(logs.Messages, entry => entry.Contains("Gateway failure in memory.extract", StringComparison.Ordinal));
                Assert.Equal(originCapture, log.Contains("queued-memory-private-marker", StringComparison.Ordinal));
            }

            Assert.Equal(6, toolRuns);

            async Task AssertFailureAsync(string marker, string operation, string throwMethod, string message, bool enabled)
            {
                exported.Clear();
                logs.Messages.Clear();
                IReadOnlyList<NaradPersistedEvent> events = await RunReplyAsync(marker);
                if (operation == "model.call")
                {
                    Assert.Contains(events, item => item.EventType == NaradEventTypes.RunError);
                }

                Activity failure = Assert.Single(exported, span =>
                    Equals(span.GetTagItem("kautuka.failure.operation"), operation));
                Assert.Equal(ActivityStatusCode.Error, failure.Status);
                string? exceptionType = operation == "model.call"
                    ? typeof(HttpRequestException).FullName : typeof(InvalidOperationException).FullName;
                Assert.Equal(exceptionType, failure.GetTagItem("error.type"));
                Assert.Equal(operation == "model.call" ? "502" : null, failure.GetTagItem("error.code"));
                Assert.Contains(throwMethod, Assert.IsType<string>(failure.GetTagItem("error.stacktrace")), StringComparison.Ordinal);
                string location = Assert.IsType<string>(failure.GetTagItem("code.location"));
                Assert.Contains(".cs:", location, StringComparison.Ordinal);
                string log = Assert.Single(logs.Messages, entry => entry.Contains("Gateway failure in " + operation, StringComparison.Ordinal));
                Assert.Contains(throwMethod, log, StringComparison.Ordinal);
                Assert.Contains(location, log, StringComparison.Ordinal);
                Assert.Contains(exceptionType!, log, StringComparison.Ordinal);
                Assert.Equal(enabled ? message : null, failure.GetTagItem("error.message"));
                Assert.Equal(enabled ? message : null, failure.StatusDescription);
                Assert.Equal(enabled, log.Contains(message, StringComparison.Ordinal));

                if (!enabled)
                {
                    string visible = string.Join("\n", logs.Messages.Concat(exported.SelectMany(span =>
                        span.Tags.Select(tag => tag.Value ?? "").Append(span.StatusDescription ?? "")
                            .Concat(span.Events.SelectMany(evt => evt.Tags.Select(tag => tag.Value?.ToString() ?? ""))))));
                    foreach (string sensitive in new[] { "prompt-" + marker, "argument-" + marker,
                        "private-tool-error", "private-tool-result", "private-provider-error", "private-provider-result", "result-second" })
                    {
                        Assert.DoesNotContain(sensitive, visible, StringComparison.Ordinal);
                    }
                }
            }

            async Task<IReadOnlyList<NaradPersistedEvent>> RunReplyAsync(string marker)
            {
                using JsonDocument request = JsonDocument.Parse(new JsonObject
                {
                    ["target_id"] = "capture-helper",
                    ["session_id"] = session.Id,
                    ["user_id"] = owner,
                    ["message"] = "prompt-" + marker,
                    ["source"] = "chat",
                }.ToJsonString());
                var events = new List<NaradPersistedEvent>();
                await foreach (NaradPersistedEvent item in chat.StreamChatAsync(request.RootElement, cancellationToken: TestContext.Current.CancellationToken))
                {
                    events.Add(item);
                }

                return events;
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(captureEnv, oldValue);
        }
    }

    private sealed class ReplyActivityCapture(ConcurrentQueue<Activity> activities) : BaseProcessor<Activity>
    {
        public override void OnEnd(Activity data) => activities.Enqueue(data);
    }

    private sealed class ReplyLogCapture : ILoggerProvider
    {
        public ConcurrentQueue<string> Messages { get; } = new();
        public ILogger CreateLogger(string categoryName) => new CaptureLogger(Messages);
        public void Dispose() { }

        private sealed class CaptureLogger(ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
                => messages.Enqueue(formatter(state, exception) + exception);
        }
    }

    private sealed class TelemetryReplyClient : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            ChatMessage[] history = [.. messages];
            string prompt = history.Last(message => message.Role == ChatRole.User).Text;
            if (prompt.Contains("queued-memory-private-marker", StringComparison.Ordinal))
            {
                throw new HttpRequestException("provider error with queued-memory-private-marker");
            }

            string marker = prompt["prompt-".Length..];
            if (marker == "failure")
            {
                throw new HttpRequestException("private-provider-error " + prompt + " private-provider-result",
                    inner: null, System.Net.HttpStatusCode.BadGateway);
            }

            AIContent content = history[^1].Contents.OfType<FunctionResultContent>().Any()
                ? new TextContent("reply-" + marker)
                : new FunctionCallContent("call-" + marker, "echo_marker",
                    new Dictionary<string, object?> { ["value"] = "argument-" + marker });
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, [content])));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ChatResponse response = await GetResponseAsync(messages, options, cancellationToken);
            foreach (ChatResponseUpdate update in response.ToChatResponseUpdates())
            {
                yield return update;
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
