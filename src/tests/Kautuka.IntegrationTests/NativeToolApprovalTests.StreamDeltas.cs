using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;

using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Sandbox;
using Kautuka.Gateway.Domain.Stores;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Kautuka.IntegrationTests;

public sealed partial class NativeToolApprovalTests
{
    [Fact]
    public async Task DeltaWriterDiscardsBufferedTextOnStop()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var output = new List<string>();
        await using (var writer = new AgentStreamDeltaWriter(delta =>
        {
            output.Add(delta.Delta);
            return ValueTask.FromResult<NaradPersistedEvent?>(null);
        }, stop.Token))
        {
            await writer.WriteAsync("published", false);
            await writer.WriteAsync("pending", false);
            await stop.CancelAsync();
            await writer.CompleteSegmentAsync();
        }
        Assert.Equal(["published"], output);
    }

    [Fact]
    public async Task FailedTimedPublishSurfacesOnceWithoutReplayingCommittedText()
    {
        var output = new List<string>();
        var committed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (var writer = new AgentStreamDeltaWriter(delta =>
        {
            output.Add(delta.Delta);
            if (delta.Delta == "pending")
            {
                committed.TrySetResult();
                throw new IOException("dispatch failed after append");
            }
            return ValueTask.FromResult<NaradPersistedEvent?>(null);
        }, TestContext.Current.CancellationToken))
        {
            await writer.WriteAsync("published", false);
            await writer.WriteAsync("pending", false);
            await committed.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
            await Assert.ThrowsAsync<IOException>(() => writer.CompleteSegmentAsync().AsTask());
        }
        Assert.Equal(["published", "pending"], output);
    }

    [Fact]
    public async Task DeltaWriterFlushesDuringProviderSilenceAndAtBoundaries()
    {
        var output = new List<GatewayChatTokenDelta>();
        var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (var writer = new AgentStreamDeltaWriter(delta =>
        {
            output.Add(delta);
            if (delta.Delta == "waiting")
                drained.TrySetResult();
            return ValueTask.FromResult<NaradPersistedEvent?>(null);
        }, TestContext.Current.CancellationToken))
        {
            await writer.WriteAsync("first", false);
            Assert.Equal("first", Assert.Single(output).Delta);
            await writer.WriteAsync("waiting", false);
            // No further upstream updates are needed for a pending chunk to become visible.
            await drained.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
            await writer.WriteAsync("tail", false);
            await writer.WriteAsync("next", true);
            await writer.WriteAsync("end", true);
            await writer.CompleteSegmentAsync();
            await writer.WriteAsync("fresh", true);
            Assert.Equal("fresh", output[^1].Delta);
            await writer.WriteAsync("at disposal", true);
        }
        Assert.Equal(["first", "waiting", "tail", "next", "end", "fresh", "at disposal"],
            output.Select(d => d.Delta));
        Assert.Equal([false, false, false, true, true, true, true], output.Select(d => d.IsThinking));
    }

    [Fact]
    public async Task DeltaWriterBoundsBatchesWithoutSplittingInputChunks()
    {
        string chunk = new('a', 350);
        var output = new List<string>();
        await using (var writer = new AgentStreamDeltaWriter(delta =>
        {
            output.Add(delta.Delta);
            return ValueTask.FromResult<NaradPersistedEvent?>(null);
        }, TestContext.Current.CancellationToken))
        {
            for (int i = 0; i < 20; i++)
                await writer.WriteAsync(chunk, false);
        }
        Assert.Equal(string.Concat(Enumerable.Repeat(chunk, 20)), string.Concat(output));
        Assert.All(output, text => Assert.True(text.Length <= 1024 && text.Length % chunk.Length == 0));
    }

    private sealed class DeltaBurstClient : IChatClient
    {
        public const int ChunkCount = 256;
        public Stopwatch Timer { get; } = new();

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            if (Timer.IsRunning)
            {
                yield return new ChatResponseUpdate { Contents = [new TextContent("Done.")] };
                yield break;
            }

            Timer.Start();
            for (int i = 0; i < ChunkCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return new ChatResponseUpdate { Contents = [new TextReasoningContent("xy")] };
            }
            for (int i = 0; i < ChunkCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return new ChatResponseUpdate { Contents = [new TextContent("ab")] };
            }
            yield return new ChatResponseUpdate
            {
                Contents = [new FunctionCallContent("probe-call", "probe", new Dictionary<string, object?>())],
            };
        }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    [Fact]
    public async Task StreamingBurstPreservesFirstDeltaToolBoundariesAndReplay()
    {
        using var workspace = new ObservationDirectory();
        var client = new DeltaBurstClient();
        TimeSpan? dispatch = null;
        AIFunction probe = AIFunctionFactory.Create(() =>
        {
            dispatch = client.Timer.Elapsed;
            return "ok";
        }, "probe");
        await using var fixture = await PersonaSettingsEndpointsTests.PersonaApiFixture.CreateAsync(services =>
        {
            services.AddSingleton<IPlatformConfigurationProvider>(new FixedConfiguration());
            services.AddSingleton(new KautukaAiClientFactory([new FakeProvider(client)], null!));
            services.AddSingleton<IAgentToolCatalog>(new Catalogue(probe));
            services.AddSingleton<IWorkspaceRuntimeTool>(new Workspace(workspace.Root));
            services.AddSingleton<IModelCapabilityService>(new Capabilities());
            services.AddSingleton<IAgentExecutionReadinessService>(new Ready());
        });
        string token = await fixture.LoginAsBootstrapAdminAsync();
        using JsonDocument helper = await fixture.SendJsonAsync(HttpMethod.Put, "/api/settings/agents/helper",
            new { name = "Helper", modelId = "model" }, token);
        string owner = fixture.Services.GetRequiredService<GatewayState>().Users["admin"].Id;
        GatewaySession session = fixture.Services.GetRequiredService<IGatewaySessionStore>().CreateSession("agent", "helper", owner);
        using JsonDocument request = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            target_id = "helper",
            session_id = session.Id,
            user_id = owner,
            message = "Use the probe",
            source = "chat",
        }));
        var chat = fixture.Services.GetRequiredService<IChatGatewayService>();
        var events = new List<NaradPersistedEvent>();
        await foreach (var item in chat.StreamChatAsync(request.RootElement, cancellationToken: TestContext.Current.CancellationToken))
        {
            events.Add(item);
        }

        TimeSpan elapsed = client.Timer.Elapsed;
        Assert.NotNull(dispatch);
        int count = events.Count(IsDelta);
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"Burst input={2 * DeltaBurstClient.ChunkCount + 1} journaled={count} dispatch={dispatch.Value.TotalMilliseconds:F2}ms total={elapsed.TotalMilliseconds:F2}ms");
        var started = Assert.Single(events, e => e.EventType == NaradEventTypes.RunStarted);
        Assert.NotNull(started.RootRunId);
        await fixture.RestartAsync();
        var history = fixture.Services.GetRequiredService<IRuntimeEventHistoryReader>().ReadRootHistory(started.RootRunId);
        Assert.Equal(events.Where(IsDelta).Select(e => e.EventId), history.Where(IsDelta).Select(e => e.EventId));
        var reason = history.Where(e => e.EventType == NaradEventTypes.ReasoningDelta).ToArray();
        var text = history.Where(e => e.EventType == NaradEventTypes.MessageTextDelta).ToArray();
        var call = Assert.Single(history, e => e.EventType == NaradEventTypes.ToolCallStarted);
        var finish = Assert.Single(history, e => e.EventType == NaradEventTypes.ToolCallFinished);
        Assert.Equal(NaradEventTypes.RunFinished,
            Assert.Single(history, e => NaradEventTypes.IsRootRunTerminalEventType(e.EventType)).EventType);
        Assert.Equal("xy", Delta(reason[0]));
        Assert.Equal("ab", Delta(text[0]));
        Assert.Equal(string.Concat(Enumerable.Repeat("xy", DeltaBurstClient.ChunkCount)), string.Concat(reason.Select(Delta)));
        Assert.True(reason[^1].SessionSequence < text[0].SessionSequence);
        Assert.Equal(string.Concat(Enumerable.Repeat("ab", DeltaBurstClient.ChunkCount)),
            string.Concat(text.Where(e => e.SessionSequence < call.SessionSequence).Select(Delta)));
        Assert.Equal("Done.", Delta(Assert.Single(text, e => e.SessionSequence > finish.SessionSequence)));
        Assert.True(count < DeltaBurstClient.ChunkCount / 2, $"Unexpected journal write count for a synchronous burst: {count}");

        static bool IsDelta(NaradPersistedEvent item)
            => item.EventType is NaradEventTypes.MessageTextDelta or NaradEventTypes.ReasoningDelta;
        static string? Delta(NaradPersistedEvent e) => NaradPersistedEventReader.String(e, "delta");
    }
}
