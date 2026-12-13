using System.Text.Json;

using Grpc.Core;

using Kautuka.Gateway.Domain.AgentFiles;
using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Hitl;
using Kautuka.Gateway.Domain.Usage;
using Kautuka.Gateway.Infrastructure.ModelCapability;
using Kautuka.Gateway.Infrastructure.ProviderPathPolicy;
using Kautuka.Manager.Protos;
using Kautuka.NetworkAccess.Client;

using Microsoft.Agents.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kautuka.IntegrationTests;

public sealed class AgentExecutionReadinessTests
{
    [Fact]
    public async Task ManagerProbeReportsManagerUnavailable()
    {
        var manager = new FakeManagerGrpcService(
            exception: new RpcException(new Status(StatusCode.Unavailable, "connection refused")));
        var probe = new ManagerExecutionDependencyProbe(manager);

        AgentExecutionDependencyStatus result = await probe.CheckAsync(TestContext.Current.CancellationToken);

        Assert.False(result.Ready);
        Assert.Equal("MANAGER_UNAVAILABLE", result.Code);
        Assert.DoesNotContain("connection refused", result.Message, StringComparison.Ordinal);
        Assert.Equal(2, manager.CallCount);
    }

    [Fact]
    public async Task ManagerProbeDoesNotPublishAOneShotTransportFailure()
    {
        var manager = new FakeManagerGrpcService(
            status: new ManagerStatusResponse
            {
                Ok = true,
                CoreReady = true,
                Lifecycle = "reconciled",
            },
            exception: new RpcException(new Status(StatusCode.Unavailable, "transient")),
            exceptionCount: 1);
        var probe = new ManagerExecutionDependencyProbe(manager);

        AgentExecutionDependencyStatus result = await probe.CheckAsync(TestContext.Current.CancellationToken);

        Assert.True(result.Ready);
        Assert.Equal("READY", result.Code);
        Assert.Equal(2, manager.CallCount);
    }

    [Fact]
    public async Task ManagerProbeConfirmsAPersistentDeadline()
    {
        var manager = new FakeManagerGrpcService(
            exception: new RpcException(new Status(StatusCode.DeadlineExceeded, "deadline")));
        var probe = new ManagerExecutionDependencyProbe(manager);

        AgentExecutionDependencyStatus result = await probe.CheckAsync(TestContext.Current.CancellationToken);

        Assert.False(result.Ready);
        Assert.Equal("MANAGER_UNAVAILABLE", result.Code);
        Assert.Equal(2, manager.CallCount);
    }

    [Fact]
    public async Task ManagerProbeDoesNotPublishAOneShotDeadline()
    {
        var manager = new FakeManagerGrpcService(
            status: new ManagerStatusResponse
            {
                Ok = true,
                CoreReady = true,
                Lifecycle = "reconciled",
            },
            exception: new RpcException(new Status(StatusCode.DeadlineExceeded, "transient deadline")),
            exceptionCount: 1);
        var probe = new ManagerExecutionDependencyProbe(manager);

        AgentExecutionDependencyStatus result = await probe.CheckAsync(TestContext.Current.CancellationToken);

        Assert.True(result.Ready);
        Assert.Equal("READY", result.Code);
        Assert.Equal(2, manager.CallCount);
    }

    [Fact]
    public async Task ManagerProbeDistinguishesUnavailableContainerRuntime()
    {
        var probe = new ManagerExecutionDependencyProbe(new FakeManagerGrpcService(status: new ManagerStatusResponse
        {
            Ok = true,
            CoreReady = true,
            Lifecycle = "failed",
            LastFailureClass = "runtime_unavailable",
        }));

        AgentExecutionDependencyStatus result = await probe.CheckAsync(TestContext.Current.CancellationToken);

        Assert.False(result.Ready);
        Assert.Equal("container_runtime", result.Dependency);
        Assert.Equal("CONTAINER_RUNTIME_UNAVAILABLE", result.Code);
        Assert.Equal("runtime_unavailable", result.Detail);
    }

    [Fact]
    public async Task ManagerProbeReportsReadyOnlyWhenManagerCoreIsReady()
    {
        var probe = new ManagerExecutionDependencyProbe(new FakeManagerGrpcService(status: new ManagerStatusResponse
        {
            Ok = true,
            CoreReady = true,
            Lifecycle = "reconciled",
        }));

        AgentExecutionDependencyStatus result = await probe.CheckAsync(TestContext.Current.CancellationToken);

        Assert.True(result.Ready);
        Assert.Equal("READY", result.Code);
    }

    [Fact]
    public async Task AggregateFailsClosedWithDeterministicDependencyOrder()
    {
        IAgentExecutionDependencyProbe[] probes =
        [
            new FixedProbe(new("manager", true, "READY", "ready")),
            new FixedProbe(new("credentials_host", false, "CREDENTIALS_HOST_UNAVAILABLE", "credentials unavailable")),
        ];
        var service = new AgentExecutionReadinessService(probes);

        AgentExecutionReadiness result = await service.CheckAsync(TestContext.Current.CancellationToken);

        Assert.False(result.Ready);
        Assert.Equal("CREDENTIALS_HOST_UNAVAILABLE", result.Code);
        Assert.Equal(["credentials_host", "manager"], result.Dependencies.Select(static item => item.Dependency));
    }

    [Fact]
    public void CentralExecutionBoundaryDoesNotBlockTerminalApprovalDecisions()
    {
        Assert.True(AgentChatService.RequiresExecutionDependencies(null));
        Assert.True(AgentChatService.RequiresExecutionDependencies(Approval(approved: true, stopRun: false)));
        Assert.False(AgentChatService.RequiresExecutionDependencies(Approval(approved: false, stopRun: false)));
        Assert.False(AgentChatService.RequiresExecutionDependencies(Approval(approved: false, stopRun: true)));
        Assert.False(AgentChatService.RequiresExecutionDependencies(Approval(approved: true, stopRun: true)));
    }

    [Fact]
    public async Task CentralExecutionBoundaryGuardsNewRunsAndApprovedContinuations()
    {
        AgentExecutionReadiness failure = UnavailableReadiness();
        var newRunReadiness = new FixedReadinessService(failure);
        var approvedReadiness = new FixedReadinessService(failure);

        AgentExecutionReadiness? newRunFailure = await AgentChatService.GetExecutionReadinessFailureAsync(
            null,
            newRunReadiness,
            TestContext.Current.CancellationToken);
        AgentExecutionReadiness? approvedFailure = await AgentChatService.GetExecutionReadinessFailureAsync(
            Approval(approved: true, stopRun: false),
            approvedReadiness,
            TestContext.Current.CancellationToken);

        Assert.Same(failure, newRunFailure);
        Assert.Same(failure, approvedFailure);
        Assert.Equal(1, newRunReadiness.CheckCount);
        Assert.Equal(1, approvedReadiness.CheckCount);
    }

    [Fact]
    public async Task StreamAsyncPublishesCanonicalAndNaradFailureWithoutConstructingRuntimeForNewRun()
    {
        await AssertUnavailableDependencyStopsExecutionAsync(approvalResponse: null).ConfigureAwait(true);
    }

    [Fact]
    public async Task StreamAsyncPublishesCanonicalAndNaradFailureWithoutConstructingRuntimeForApprovedContinuation()
    {
        await AssertUnavailableDependencyStopsExecutionAsync(
            Approval(approved: true, stopRun: false)).ConfigureAwait(true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StopAtStartOrDuringInitializationDrainsOneCancellationAndReleasesTheSignal(bool beforeBuild)
    {
        var registry = new RunStopRegistry();
        string? root = null;
        CancellationToken initialization = default;
        var runtimeFactory = new CountingRuntimeFactory(onBuild: token =>
        {
            initialization = token;
            registry.RegisterStop(root!);
            token.ThrowIfCancellationRequested();
        });
        AgentChatService service = CreateService(runtimeFactory,
            new FixedReadinessService(new AgentExecutionReadiness(true, "READY", "ready", [])), registry);
        var events = new List<NaradPersistedEvent>();
        await foreach (NaradPersistedEvent evt in service.StreamAsync(
            "agent", "session", "user", "chat", "hello", null, [], [], [], null, null,
            ct: TestContext.Current.CancellationToken))
        {
            events.Add(evt);
            if (evt.EventType == NaradEventTypes.RunStarted)
            {
                root = evt.RootRunId;
                if (beforeBuild) registry.RegisterStop(root!);
            }
        }

        Assert.NotNull(root);
        Assert.Equal(beforeBuild ? 0 : 1, runtimeFactory.BuildCount);
        if (!beforeBuild) Assert.True(initialization.IsCancellationRequested);
        Assert.False(registry.IsStopped(root));
        Assert.False(TestContext.Current.CancellationToken.IsCancellationRequested);
        NaradPersistedEvent terminal = Assert.Single(events, evt => NaradStreamObservation.IsRootTerminal(evt.EventType));
        Assert.Equal(NaradEventTypes.RunCancelled, terminal.EventType);
        Assert.Equal(root, terminal.RootRunId);
        Assert.DoesNotContain(events, evt => evt.EventType is NaradEventTypes.ToolCallStarted or NaradEventTypes.ViewOpened);
    }

    [Fact]
    public async Task InitializationExceptionPublishesRunErrorAfterRunStarted()
    {
        const string privateDetail = "private initialization details";
        var runtimeFactory = new CountingRuntimeFactory(new InvalidOperationException(privateDetail));
        AgentChatService service = CreateService(runtimeFactory,
            new FixedReadinessService(new AgentExecutionReadiness(true, "READY", "ready", [])));

        NaradPersistedEvent[] events = await CollectAsync(service.StreamAsync(
            "agent", "session", "user", "chat", "hello", null, [], [], [], null, null,
            ct: TestContext.Current.CancellationToken)).ConfigureAwait(true);

        Assert.Equal(1, runtimeFactory.BuildCount);
        NaradPersistedEvent started = Assert.Single(events, static item => item.EventType == NaradEventTypes.RunStarted);
        NaradPersistedEvent failed = Assert.Single(events, static item => item.EventType == NaradEventTypes.RunError);
        Assert.Equal(started.RunId, failed.RunId);
        Assert.True(started.SessionSequence < failed.SessionSequence);
        Assert.Equal("The helper could not start this reply. Check the Gateway logs for details.",
            NaradPersistedEventReader.String(failed, "message"));
        Assert.DoesNotContain(events, item => item.EventJson.Contains(privateDetail, StringComparison.Ordinal));
    }

    [Fact]
    public async Task StreamAsyncTreatsContradictoryApprovedStopAsTerminalWithoutConstructingRuntime()
    {
        var runtimeFactory = new CountingRuntimeFactory();
        AgentChatService service = CreateService(
            runtimeFactory,
            new FixedReadinessService(new AgentExecutionReadiness(
                true,
                "READY",
                "ready",
                [])));

        NaradPersistedEvent[] events = await CollectAsync(service.StreamAsync(
            "agent",
            "session",
            "user",
            "approval",
            string.Empty,
            null,
            [],
            [],
            [],
            Approval(approved: true, stopRun: true),
            null,
            ct: TestContext.Current.CancellationToken)).ConfigureAwait(true);

        Assert.Equal(0, runtimeFactory.BuildCount);
        Assert.Contains(
            events,
            static item => item.EventType is NaradEventTypes.RunFinished or NaradEventTypes.RunCancelled);
        Assert.DoesNotContain(events, static item => item.EventType == NaradEventTypes.RunError);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AgentChatOnlyOffersNetworkApprovalForAPermissionDenial(bool topologyClosed)
    {
        var denial = new NetworkAccessDeniedException(
            "api.custom-ai-models.com",
            443,
            "https",
            topologyClosed ? NetworkAccessDenialKind.Unavailable : NetworkAccessDenialKind.Denied,
            topologyClosed ? "topology_closed" : "no_rule",
            requestId: topologyClosed ? null : "request-provider-denied",
            userId: "user-alpha",
            service: "ai-provider",
            purpose: "provider-test");
        var runtimeFactory = new DeniedProviderRuntimeFactory(denial);
        var service = new AgentChatService(
            runtimeFactory: runtimeFactory,
            capabilityService: null!,
            observationStore: null!,
            mediator: null!,
            logger: NullLogger<AgentChatService>.Instance,
            approvalStore: null!,
            continuationStore: null!,
            resumeTokenProvider: null!,
            assetStore: null!,
            assetIngestionService: null!,
            gatewayState: null!,
            agentRunMetrics: new NoOpAgentRunMetrics(),
            usageCaptureAccessor: new GatewayUsageCaptureAccessor(),
            sessionStore: null!,
            agentToolInvocationLinkStore: null!,
            runWaitStateStore: null!,
            platformConfigurationProvider: null!,
            toolExecutionPolicyService: null!,
            runtimeEventPublisher: new TestRuntimeEventPublisher(),
            runtimeEventHistoryReader: new EmptyRuntimeEventHistoryReader(),
            executionReadinessService: new FixedReadinessService(new AgentExecutionReadiness(true, "READY", "ready", [])),
            configuration: new ConfigurationBuilder().Build());

        NaradPersistedEvent[] events = await CollectAsync(service.StreamAsync(
            "agent-007",
            "session-provider-denial",
            "user-alpha",
            "chat",
            "hello",
            null,
            [],
            [],
            [],
            null,
            null,
            ct: TestContext.Current.CancellationToken)).ConfigureAwait(true);

        NaradPersistedEvent runError = Assert.Single(events, static item => item.EventType == NaradEventTypes.RunError);
        Assert.Equal("user-alpha", runtimeFactory.BuildNetworkScope?.UserId);
        Assert.Equal("agent-007", runtimeFactory.BuildNetworkScope?.AgentId);
        JsonElement body = NaradPersistedEventReader.ParseBody(runError);
        Assert.Equal(topologyClosed ? "network_access_unavailable" : "network_access_required", body.GetProperty("code").GetString());
        Assert.Equal("api.custom-ai-models.com", body.GetProperty("destination").GetString());
        Assert.Equal(443, body.GetProperty("port").GetInt32());
        if (topologyClosed)
        {
            Assert.False(body.TryGetProperty("requestId", out _));
            Assert.False(body.TryGetProperty("approvalUrl", out _));
        }
        else
        {
            Assert.Equal("request-provider-denied", body.GetProperty("requestId").GetString());
            Assert.Equal("/network-access", body.GetProperty("approvalUrl").GetString());
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task CentralExecutionBoundaryBypassesTerminalApprovalDecisions(bool approved, bool stopRun)
    {
        var readiness = new FixedReadinessService(UnavailableReadiness());

        AgentExecutionReadiness? failure = await AgentChatService.GetExecutionReadinessFailureAsync(
            Approval(approved, stopRun),
            readiness,
            TestContext.Current.CancellationToken);

        Assert.Null(failure);
        Assert.Equal(0, readiness.CheckCount);
    }

    private static ToolApprovalResponseInfo Approval(bool approved, bool stopRun)
        => new("request", "call", "tool", null, approved, null, StopRun: stopRun);

    private static AgentExecutionReadiness UnavailableReadiness()
        => new(
            false,
            "MANAGER_UNAVAILABLE",
            "Manager unavailable.",
            [new("manager", false, "MANAGER_UNAVAILABLE", "Manager unavailable.")]);

    private static async Task AssertUnavailableDependencyStopsExecutionAsync(
        ToolApprovalResponseInfo? approvalResponse)
    {
        var runtimeFactory = new CountingRuntimeFactory();
        AgentChatService service = CreateService(runtimeFactory, new FixedReadinessService(UnavailableReadiness()));

        NaradPersistedEvent[] events = await CollectAsync(service.StreamAsync(
            "agent",
            "session",
            "user",
            "chat",
            "hello",
            null,
            [],
            Array.Empty<AgentWorkspaceFileReference>(),
            Array.Empty<InjectedMemoryFact>(),
            approvalResponse,
            null,
            ct: TestContext.Current.CancellationToken)).ConfigureAwait(true);

        Assert.Equal(0, runtimeFactory.BuildCount);
        NaradPersistedEvent failed = Assert.Single(
            events,
            static item => item.EventType == NaradEventTypes.RunError);
        Assert.Equal("MANAGER_UNAVAILABLE", NaradPersistedEventReader.String(failed, "code"));
    }

    private static AgentChatService CreateService(
        IAgentRuntimeFactory runtimeFactory,
        IAgentExecutionReadinessService readinessService,
        IRunStopRegistry? runStopRegistry = null)
        => new(
            runtimeFactory: runtimeFactory,
            capabilityService: null!,
            observationStore: null!,
            mediator: null!,
            logger: NullLogger<AgentChatService>.Instance,
            approvalStore: null!,
            continuationStore: null!,
            resumeTokenProvider: null!,
            assetStore: null!,
            assetIngestionService: null!,
            gatewayState: null!,
            agentRunMetrics: new NoOpAgentRunMetrics(),
            usageCaptureAccessor: new GatewayUsageCaptureAccessor(),
            sessionStore: null!,
            agentToolInvocationLinkStore: null!,
            runWaitStateStore: null!,
            platformConfigurationProvider: null!,
            toolExecutionPolicyService: null!,
            runtimeEventPublisher: new TestRuntimeEventPublisher(),
            runtimeEventHistoryReader: new EmptyRuntimeEventHistoryReader(),
            executionReadinessService: readinessService,
            configuration: new ConfigurationBuilder().Build(),
            runStopRegistry: runStopRegistry);

    private static async Task<NaradPersistedEvent[]> CollectAsync(IAsyncEnumerable<NaradPersistedEvent> source)
    {
        var events = new List<NaradPersistedEvent>();
        await foreach (NaradPersistedEvent item in source.ConfigureAwait(false))
            events.Add(item);
        return [.. events];
    }

    private sealed class CountingRuntimeFactory(Exception? initializationError = null, Action<CancellationToken>? onBuild = null) : IAgentRuntimeFactory
    {
        public int BuildCount { get; private set; }

        public ValueTask<AgentRuntimeResult> BuildAsync(
            string agentId,
            string sessionId,
            string? userId,
            string? stageTransitionId,
            IReadOnlyList<InjectedMemoryFact> memoryFacts,
            bool isContinuationResume,
            bool requireApprovalForAllTools,
            string? sessionStateOverrideJson,
            string? effectiveBehaviorOverrideJson,
            CancellationToken ct, string? executionSource = null, string? ownerQuestion = null)
        {
            BuildCount++;
            onBuild?.Invoke(ct);
            if (initializationError is not null)
            {
                throw initializationError;
            }

            return ValueTask.FromResult(AgentRuntimeResult.Failure(
                AgentRuntimeError.ClientCreationFailed,
                "Runtime factory should not have been called."));
        }

        public ValueTask SaveSessionAsync(AgentRuntime runtime, CancellationToken ct)
            => throw new NotSupportedException();
    }

    private sealed class DeniedProviderRuntimeFactory(NetworkAccessDeniedException denial) : IAgentRuntimeFactory
    {
        public NetworkAccessScope? BuildNetworkScope { get; private set; }
        public async ValueTask<AgentRuntimeResult> BuildAsync(
            string agentId,
            string sessionId,
            string? userId,
            string? stageTransitionId,
            IReadOnlyList<InjectedMemoryFact> memoryFacts,
            bool isContinuationResume,
            bool requireApprovalForAllTools,
            string? sessionStateOverrideJson,
            string? effectiveBehaviorOverrideJson,
            CancellationToken ct, string? executionSource = null, string? ownerQuestion = null)
        {
            BuildNetworkScope = NetworkAccessContext.Current;
            var chatClient = new DeniedProviderChatClient(denial);
            var historyProvider = new InMemoryChatHistoryProvider(new InMemoryChatHistoryProviderOptions());
            AIAgent agent = chatClient.AsAIAgent(new ChatClientAgentOptions { Id = agentId, ChatHistoryProvider = historyProvider });
            AgentSession session = await agent.CreateSessionAsync(ct).ConfigureAwait(false);
            DateTimeOffset now = DateTimeOffset.UtcNow;
            ModelCapabilityProfile capabilityProfile = ModelCapabilityProfile.CreateNew(
                new ModelCapabilityKey("provider-test", new Uri("https://provider.test/"), "test-model", null, 1),
                new DeclaredCapabilities { SupportsStreaming = true },
                new ProbedCapabilities { SupportsStreaming = true });
            var behavior = new EffectiveRunBehavior(
                agentId,
                "Provider test agent",
                "provider-test",
                "test",
                "https://provider.test/",
                "test-model",
                "Test model",
                new EffectivePersonaProfile("neutral", "neutral", "concise"),
                new EffectiveRuntimeGrounding(now.ToString("O"), now.ToString("O"), "en", "UTC"),
                new EffectiveSamplingPolicy(0, 1),
                [],
                string.Empty,
                "{}",
                string.Empty,
                string.Empty,
                string.Empty,
                0,
                new EffectiveToolingSnapshot([], "auto", false));
            return AgentRuntimeResult.Success(new AgentRuntime(
                agent,
                session,
                sessionId,
                agentId,
                "Provider test agent",
                capabilityProfile,
                new ProviderPathKey("test", "https://provider.test/", "synthetic", "test-model"),
                chatClient,
                "none",
                sandboxEnabled: false,
                behavior,
                requireApprovalForAllTools));
        }

        public ValueTask SaveSessionAsync(AgentRuntime runtime, CancellationToken ct) => ValueTask.CompletedTask;
    }

    private sealed class DeniedProviderChatClient(NetworkAccessDeniedException denial) : IChatClient
    {
        public ChatClientMetadata Metadata { get; } = new("provider-test", null, null);

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
            => Task.FromException<ChatResponse>(denial);

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask.ConfigureAwait(false);
            throw denial;
#pragma warning disable CS0162
            yield break;
#pragma warning restore CS0162
        }

        public object? GetService(Type serviceType, object? key = null) => null;

        public void Dispose()
        {
        }
    }

    private sealed class NoOpAgentRunMetrics : IAgentRunMetrics
    {
        public void RecordRunStarted(AgentRunMetricContext context)
        {
        }

        public void RecordRunCompleted(AgentRunMetricContext context, AgentRunMetricObservation observation)
        {
        }
    }

    private sealed class FixedReadinessService(AgentExecutionReadiness readiness) : IAgentExecutionReadinessService
    {
        public int CheckCount { get; private set; }

        public Task<AgentExecutionReadiness> CheckAsync(CancellationToken cancellationToken)
        {
            CheckCount++;
            return Task.FromResult(readiness);
        }
    }

    private sealed class FixedProbe(AgentExecutionDependencyStatus status) : IAgentExecutionDependencyProbe
    {
        public string Dependency => status.Dependency;

        public Task<AgentExecutionDependencyStatus> CheckAsync(CancellationToken cancellationToken)
            => Task.FromResult(status);
    }

    private sealed class FakeManagerGrpcService(
        ManagerStatusResponse? status = null,
        Exception? exception = null,
        int exceptionCount = int.MaxValue) : IManagerGrpcService
    {
        public int CallCount { get; private set; }

        public Task<ManagerStatusResponse> GetHostStatusAsync(WorkspacePingRequest request, CancellationToken cancellationToken = default)
        {
            CallCount++;
            return exception is not null && CallCount <= exceptionCount
                ? Task.FromException<ManagerStatusResponse>(exception)
                : Task.FromResult(status!);
        }

        public Task<WorkspaceBoolResponse> PingAsync(WorkspacePingRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ManagerRuntimeContainersResponse> ListRuntimeContainersAsync(WorkspacePingRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<WorkspaceContextResponse> DescribeWorkspaceAsync(WorkspaceResolvedRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<WorkspaceContextResponse> RebuildWorkspaceAsync(WorkspaceResolvedRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<WorkspaceDeleteResponse> DeleteWorkspaceAsync(WorkspaceResolvedRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<WorkspaceSandboxResponse> SpawnSandboxAsync(WorkspaceResolvedRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<WorkspaceSandboxResponse> InspectSandboxAsync(WorkspaceResolvedRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<WorkspaceExecutionResponse> ExecAsync(WorkspaceExecRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<WorkspaceBoolResponse> StopSandboxAsync(WorkspaceResolvedRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<WorkspaceBoolResponse> PrimeWorkspaceAsync(WorkspaceResolvedRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<WorkspaceMcpProbeResponse> ProbeMcpContainerAsync(WorkspaceMcpContainerProbeRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<WorkspaceMcpContainerListToolsResponse> ListMcpContainerToolsAsync(WorkspaceMcpContainerCallRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<WorkspaceMcpContainerCallResponse> CallMcpContainerToolAsync(WorkspaceMcpContainerCallRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DesiredStateUpdateResponse> UpdateDesiredStateAsync(ManagerDesiredStateUpdateRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class EmptyRuntimeEventHistoryReader : IRuntimeEventHistoryReader
    {
        public IReadOnlyList<NaradPersistedEvent> ReadRootHistory(string rootRunId) => [];

        public IReadOnlyList<NaradPersistedEvent> ReadSessionHistory(string rootAgentId, string sessionId) => [];
    }
}
