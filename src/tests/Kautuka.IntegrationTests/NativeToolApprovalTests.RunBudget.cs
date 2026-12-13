using System.Runtime.CompilerServices;
using System.Text.Json;

using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Runtime;
using Kautuka.Gateway.Domain.Sandbox;
using Kautuka.Gateway.Domain.Stores;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Kautuka.IntegrationTests;

public sealed partial class NativeToolApprovalTests
{
    private sealed class TestRunLimits(TimeSpan activeLimit) : IRunLimitResolver
    {
        public TimeSpan GetModelTimeout() => TimeSpan.FromMinutes(1);
        public ResolvedRunLimits ResolveForAgent(string? agentId) => Resolve(null);
        public ResolvedRunLimits Resolve(AgentRuntimeDefinition? agentRuntime)
            => new(GetModelTimeout(), activeLimit, null, HitlExpiryAction.Abort);
    }

    private sealed class WaitingForCancellationClient : IChatClient
    {
        public bool Cancelled { get; private set; }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new ChatResponseUpdate { Contents = [new TextContent("Starting the report.")] };
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Cancelled = true;
                throw;
            }
        }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActiveRunBudgetExpiryErrorsWhileExplicitStopCancels(bool explicitStop)
    {
        using var workspace = new ObservationDirectory();
        var client = new WaitingForCancellationClient();
        await using var fixture = await PersonaSettingsEndpointsTests.PersonaApiFixture.CreateAsync(services =>
        {
            services.AddSingleton<IPlatformConfigurationProvider>(new FixedConfiguration());
            services.AddSingleton(new KautukaAiClientFactory([new FakeProvider(client)], null!));
            services.AddSingleton<IAgentToolCatalog>(new Catalogue());
            services.AddSingleton<IWorkspaceRuntimeTool>(new Workspace(workspace.Root));
            services.AddSingleton<IModelCapabilityService>(new Capabilities());
            services.AddSingleton<IAgentExecutionReadinessService>(new Ready());
            services.AddSingleton<IRunLimitResolver>(new TestRunLimits(TimeSpan.FromSeconds(explicitStop ? 30 : 2)));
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
            message = "Create the report",
            source = "chat",
        }));
        var chat = fixture.Services.GetRequiredService<IChatGatewayService>();
        var events = new List<NaradPersistedEvent>();
        using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        watchdog.CancelAfter(TimeSpan.FromSeconds(15));
        bool stopped = false;
        await foreach (var item in chat.StreamChatAsync(request.RootElement, cancellationToken: watchdog.Token))
        {
            events.Add(item);
            if (explicitStop && !stopped && item.EventType == NaradEventTypes.MessageTextDelta)
            {
                Assert.NotNull(item.RootRunId);
                RunStopCommandStatus status = await fixture.Services.GetRequiredService<IRunStopCommandService>()
                    .RequestStopAsync(new RunStopCommand("helper", session.Id, item.RootRunId, owner, "browser", "chat"), watchdog.Token);
                Assert.Equal(RunStopCommandStatus.Accepted, status);
                stopped = true;
            }
        }

        Assert.False(watchdog.IsCancellationRequested);
        Assert.Equal(explicitStop, stopped);
        Assert.True(client.Cancelled);
        var started = Assert.Single(events, item => item.EventType == NaradEventTypes.RunStarted);
        Assert.NotNull(started.RootRunId);
        var history = fixture.Services.GetRequiredService<IRuntimeEventHistoryReader>().ReadRootHistory(started.RootRunId);
        foreach (var stream in new IEnumerable<NaradPersistedEvent>[] { events, history })
        {
            var terminal = Assert.Single(stream, item => NaradEventTypes.IsRootRunTerminalEventType(item.EventType));
            Assert.Equal(explicitStop ? NaradEventTypes.RunCancelled : NaradEventTypes.RunError, terminal.EventType);
            if (!explicitStop)
            {
                Assert.Equal("timed_out", NaradPersistedEventReader.String(terminal, "code"));
            }
        }
    }
}
