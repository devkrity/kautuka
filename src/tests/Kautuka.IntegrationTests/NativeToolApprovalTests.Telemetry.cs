using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Execution;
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
            AIFunction tool = AIFunctionFactory.Create((string value) =>
            {
                toolRuns++;
                if (value == "argument-tool-failure")
                {
                    throw new InvalidOperationException("private-tool-error");
                }

                return value.Replace("argument", "result", StringComparison.Ordinal);
            }, "echo_marker");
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
            }

            exported.Clear();
            await RunReplyAsync("tool-failure");
            Activity toolError = Assert.Single(exported, span => span.Status == ActivityStatusCode.Error
                && Equals(span.GetTagItem("gen_ai.operation.name"), "execute_tool"));
            Assert.Null(toolError.StatusDescription);
            Assert.Null(toolError.GetTagItem("gen_ai.tool.call.arguments"));
            Assert.Null(toolError.GetTagItem("gen_ai.tool.call.result"));
            Assert.DoesNotContain(logs.Messages, log => log.Contains("private-tool-error", StringComparison.Ordinal));

            exported.Clear();
            IReadOnlyList<NaradPersistedEvent> failed = await RunReplyAsync("failure");
            Assert.Contains(failed, item => item.EventType == NaradEventTypes.RunError);
            Activity[] errors = exported.Where(span => span.Status == ActivityStatusCode.Error).ToArray();
            Assert.Contains(errors, span => span.Source.Name == "Experimental.Microsoft.Extensions.AI");
            Assert.All(errors, span => Assert.Null(span.StatusDescription));
            Assert.DoesNotContain(logs.Messages, log => log.Contains("private-provider-error", StringComparison.Ordinal));
            Assert.DoesNotContain(logs.Messages, log => log.Contains("argument-first", StringComparison.Ordinal));
            Assert.Equal(4, toolRuns);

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
            string marker = prompt["prompt-".Length..];
            if (marker == "failure")
            {
                throw new InvalidOperationException("private-provider-error");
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
