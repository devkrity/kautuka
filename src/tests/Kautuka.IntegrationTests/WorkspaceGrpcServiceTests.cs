using System.Net.Sockets;

using Grpc.Core;
using Grpc.Net.Client;

using Kautuka.Manager.Grpc;
using Kautuka.Manager.Hosting;
using Kautuka.Manager.Protos;
using Kautuka.Manager.RuntimeContainer.Configuration;
using Kautuka.Manager.RuntimeContainer.Hosting;
using Kautuka.Manager.RuntimeContainer.Hosting.NetworkAccess;
using Kautuka.Manager.RuntimeContainer.Sandbox;
using Kautuka.Manager.RuntimeContainer.Sandbox.Models;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using ManagerSandboxRuntimeDefinition = Kautuka.Manager.RuntimeContainer.Configuration.SandboxRuntimeDefinition;
using ManagerWorkspaceDefinition = Kautuka.Manager.RuntimeContainer.Configuration.WorkspaceDefinition;

namespace Kautuka.IntegrationTests;

public sealed class WorkspaceGrpcServiceTests
{
    [Fact]
    public void SaveDiscoveryOnlyReportsRecentPendingRequestForSameUserAndConnector()
    {
        string root = Path.Combine(Path.GetTempPath(), "save-discovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            using var store = new Kautuka.NetworkAccessController.NetworkAccessPolicyStore(Path.Combine(root, "policy.json"));
            DateTimeOffset started = DateTimeOffset.UtcNow;
            store.RecordOrUpdatePendingRequest("alice", null, "alice::web", "user", "host", "example.com", 443, "connector", "container", observedAtUtc: started.AddSeconds(1));
            var requests = store.GetRawStateSnapshot().Requests;
            Assert.True(WorkspaceGrpcService.HasRecentDiscoveryRequest(requests, "alice", "web", started));
            Assert.False(WorkspaceGrpcService.HasRecentDiscoveryRequest(requests, "bob", "web", started));
            Assert.False(WorkspaceGrpcService.HasRecentDiscoveryRequest(requests, "alice", "other", started));
            Assert.False(WorkspaceGrpcService.HasRecentDiscoveryRequest(requests, "alice", "web", started.AddSeconds(2)));
            Assert.False(WorkspaceGrpcService.HasRecentDiscoveryRequest([requests[0] with { AgentId = "secretary" }], "alice", "web", started));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData(false, "kautuka-web-tools", "kautuka-web-tools")]
    [InlineData(true, "kautuka-web-tools", "test-user-identity::kautuka-web-tools")]
    [InlineData(true, "test-user-identity::kautuka-web-tools", "test-user-identity::kautuka-web-tools")]
    public async Task ProbeMcpContainerForwardsUserIdentityToConnectorLaunch(bool saveDiscovery, string connectorId, string expectedConnectorId)
    {
        string stateDirectory = Path.Combine(Path.GetTempPath(), "workspace-grpc-probe-identity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stateDirectory);
        string capturedArgumentsPath = Path.Combine(stateDirectory, "probe-arguments.txt");
        bool isWindows = OperatingSystem.IsWindows();
        string captureScriptPath = Path.Combine(stateDirectory, isWindows ? "capture-probe-arguments.cmd" : "capture-probe-arguments.sh");
        await File.WriteAllTextAsync(
            captureScriptPath,
            isWindows
                ? $"@echo off\r\necho %* > \"{capturedArgumentsPath}\"\r\nexit /b 1\r\n"
                : $"#!/bin/sh\nprintf '%s\\n' \"$*\" > '{capturedArgumentsPath}'\nexit 1\n",
            TestContext.Current.CancellationToken);
        var commands = new List<string[]>();
        using var policyStore = new Kautuka.NetworkAccessController.NetworkAccessPolicyStore(Path.Combine(stateDirectory, "policy.json"));
        var launchGate = new WorkloadLaunchGate(new ReadyWorkloadStartupState(), policyStore);
        var runner = new PodmanCommandRunner((args, _) =>
        {
            commands.Add([.. args]);
            if (args.Count >= 2 && args[0] == "image" && args[1] == "inspect")
                return Task.FromResult(new PodmanCommandResult(0, "sha256:" + new string('a', 64), string.Empty, ProcessTerminationReason.Completed));
            return Task.FromResult(args[0] == "run"
                ? new PodmanCommandResult(125, string.Empty, "intentional test launch stop", ProcessTerminationReason.NonZeroExit)
                : new PodmanCommandResult(0, string.Empty, string.Empty, ProcessTerminationReason.Completed));
        });

        await using var connectorExecution = new WorkspaceContainerConnectorExecutionService(
            new WorkspaceDesiredStateStore(),
            runner,
            new McpbImageMaterializer(runner, NullLogger<McpbImageMaterializer>.Instance),
            new PodmanContainerTool(runner),
            NullLogger<WorkspaceContainerConnectorExecutionService>.Instance,
            addressAllocator: new WorkloadAddressAllocator(Path.Combine(stateDirectory, "ip-cursor.json")),
            workloadLaunchGate: launchGate,
            stdioCommand: isWindows ? "cmd.exe" : "sh",
            stdioArgumentsPrefix: isWindows ? ["/c", captureScriptPath] : [captureScriptPath]);
        var readiness = new WorkspaceReadinessGate();
        readiness.SignalReady();
        var service = new WorkspaceGrpcService(
            null!, new WorkspaceDesiredStateStore(), readiness, new WorkspaceExecTracker(),
            new StubRuntimeHealthProbe(true), connectorExecution, null!, null!,
            NullLogger<WorkspaceGrpcService>.Instance,
            networkAccessController: new Kautuka.NetworkAccessController.NetworkAccessController(policyStore, new Kautuka.NetworkAccessController.WorkloadRegistry()));

        try
        {
            WorkspaceMcpProbeResponse response = await service.ProbeMcpContainer(
                new WorkspaceMcpContainerProbeRequest
                {
                    ConnectorId = connectorId,
                    Image = "localhost/kautuka-test-probe:latest",
                    TimeoutSeconds = 15,
                    UserId = "test-user-identity",
                    SaveDiscovery = saveDiscovery,
                },
                TestServerCallContext.Instance);

            Assert.False(response.Ok);
            string launchArguments = await File.ReadAllTextAsync(capturedArgumentsPath, TestContext.Current.CancellationToken);
            Assert.Contains("io.kautuka.user=test-user-identity", launchArguments, StringComparison.Ordinal);
            Assert.Contains($"io.kautuka.connector={expectedConnectorId} ", launchArguments, StringComparison.Ordinal);
            if (saveDiscovery)
                Assert.DoesNotContain("io.kautuka.purpose=probe", launchArguments, StringComparison.Ordinal);
            else
                Assert.Contains("io.kautuka.purpose=probe", launchArguments, StringComparison.Ordinal);
            Assert.DoesNotContain("A user identity is required before starting a connector workload.", response.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(stateDirectory, recursive: true);
        }
    }

    private sealed class ReadyWorkloadStartupState : IWorkloadStartupState
    {
        public bool IsStartupGateOpen => true;
    }

    [Fact]
    public async Task V7_40_GatewaySystemScopeSurvivesDesiredStateGrpcMapping_WithNegativeControl()
    {
        var gatewayConnector = new WorkspaceMcpContainerConnectorPayload(
            "user-a::shared-provider",
            "shared-provider",
            "ghcr.io/example/provider@sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            "",
            [],
            Enabled: true,
            IsInternalSystemConnector: false,
            BundlePath: null,
            ServerType: null,
            Environment: [],
            ReadinessTimeoutSeconds: 30,
            JitCooldownSeconds: 600,
            CatalogScope: "system");
        var desiredState = new WorkspaceDesiredStatePayload(
            new ManagerRuntimeSettingsPayload("/tmp/kautuka-workspaces", "ghcr.io/example/sandbox:latest", 2, "2g", 3600, null, null, null, null, null),
            [],
            [gatewayConnector],
            []);
        var update = new ManagerDesiredStateUpdateRequest(desiredState, 1, WorkspaceDesiredStateSyncReason.Bootstrap, Guid.NewGuid().ToString("D"), "gateway-v7-40-test");

        var store = new WorkspaceDesiredStateStore();
        var readiness = new WorkspaceReadinessGate();
        readiness.SignalReady();
        await using var connectorExecution = new WorkspaceContainerConnectorExecutionService(
            store,
            new PodmanCommandRunner(),
            new McpbImageMaterializer(new PodmanCommandRunner(), NullLogger<McpbImageMaterializer>.Instance),
            null!,
            NullLogger<WorkspaceContainerConnectorExecutionService>.Instance);
        var service = new WorkspaceGrpcService(
            null!, store, readiness, new WorkspaceExecTracker(), new StubRuntimeHealthProbe(true), connectorExecution,
            null!, null!, NullLogger<WorkspaceGrpcService>.Instance);
        string socketDirectory = Path.Combine(Path.GetTempPath(), $"kautuka-v7-40-{Guid.NewGuid():N}");
        Directory.CreateDirectory(socketDirectory);
        string socketPath = Path.Combine(socketDirectory, "manager.sock");
        try
        {
            WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.ConfigureKestrel(kestrel =>
                kestrel.ListenUnixSocket(socketPath, listen => listen.Protocols = HttpProtocols.Http2));
            builder.Services.AddGrpc();
            builder.Services.AddSingleton(service);
            await using WebApplication app = builder.Build();
            app.MapGrpcService<WorkspaceGrpcService>();
            await app.StartAsync(TestContext.Current.CancellationToken);

            var endpoint = new UnixDomainSocketEndPoint(socketPath);
            var handler = new SocketsHttpHandler
            {
                ConnectCallback = async (_, cancellationToken) =>
                {
                    var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    try
                    {
                        await socket.ConnectAsync(endpoint, cancellationToken).ConfigureAwait(false);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch
                    {
                        socket.Dispose();
                        throw;
                    }
                },
            };
            using GrpcChannel channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions { HttpHandler = handler });
            var client = new ManagerGrpcServiceClient(channel.CreateCallInvoker(), "unix://manager.sock");
            DesiredStateUpdateResponse response = await client.UpdateDesiredStateAsync(update, TestContext.Current.CancellationToken);

            Assert.Equal(DesiredStateUpdateOutcome.Applied, response.Outcome);
            WorkspaceMcpContainerConnectorDefinition saved = Assert.Single(store.Snapshot.DesiredContainerConnectors);
            Assert.Equal(gatewayConnector.ConnectorId, saved.ConnectorId);
            Assert.Equal("system", saved.CatalogScope);
            await app.StopAsync(TestContext.Current.CancellationToken);
        }
        finally
        {
            Directory.Delete(socketDirectory, recursive: true);
        }
    }

    [Theory]
    [InlineData("user-missing")]
    [InlineData("")]
    [InlineData(" ")]
    public async Task SharedWorkspaceMissingUserRejectsSpawnBeforeContainerTool(string userId)
    {
        WorkspaceDesiredStateStore store = CreateReconciledStore();
        WorkspaceDesiredStateSnapshot snapshot = store.Snapshot;
        ContainerContext template = Assert.Single(snapshot.DesiredWorkspaces);
        _ = store.ApplyDesiredState(2, WorkspaceDesiredStateSyncReason.Change, snapshot.RuntimeSettings!,
            [template with { UserId = "user-a", HostWorkspacePath = Path.Combine(template.HostWorkspacePath, "user-a") },
             template with { UserId = "user-b", HostWorkspacePath = Path.Combine(template.HostWorkspacePath, "user-b") }], [], []);
        var gate = new WorkspaceReadinessGate();
        gate.SignalReady();
        var tool = new CapturingContainerTool(template);
        var service = new WorkspaceGrpcService(tool, store, gate, new WorkspaceExecTracker(),
            new StubRuntimeHealthProbe(true), null!, null!, null!, NullLogger<WorkspaceGrpcService>.Instance);
        WorkspaceSandboxResponse response = await service.SpawnSandbox(new WorkspaceResolvedRequest
        {
            Context = new WorkspaceContextMessage { ScopeType = template.ScopeType, ScopeId = template.ScopeId, UserId = userId },
        }, TestServerCallContext.Instance);
        Assert.False(response.Ok);
        Assert.Equal(WorkspaceOperationOutcome.Failed, response.Outcome);
        Assert.Equal(0, tool.SpawnCalls);
    }

    [Fact]
    public async Task GetHostStatusReportsRuntimeUnavailableEvenWhenReconcileSnapshotIsReady()
    {
        WorkspaceDesiredStateStore store = CreateReconciledStore();
        var readinessGate = new WorkspaceReadinessGate();
        readinessGate.SignalReady();
        var service = new WorkspaceGrpcService(
            null!,
            store,
            readinessGate,
            new WorkspaceExecTracker(),
            new StubRuntimeHealthProbe(false),
            null!,
            null!,
            null!,
            NullLogger<WorkspaceGrpcService>.Instance);

        ManagerStatusResponse response = await service.GetHostStatus(
            new WorkspacePingRequest(),
            TestServerCallContext.Instance);

        Assert.True(response.CoreReady);
        Assert.False(response.AgentsReady);
        Assert.True(response.AgentsPending);
        Assert.Equal("runtime_unavailable", response.LastFailureClass);
        Assert.False(readinessGate.IsReady);
        Assert.True(store.Updates.TryRead(out WorkspaceReconcileTriggerKind trigger));
        Assert.Equal(WorkspaceReconcileTriggerKind.RecoveryRetry, trigger);
    }

    [Fact]
    public async Task GetHostStatusReportsReadyWhenRuntimeAndReconcileSnapshotAreReady()
    {
        WorkspaceDesiredStateStore store = CreateReconciledStore();
        var readinessGate = new WorkspaceReadinessGate();
        readinessGate.SignalReady();
        var service = new WorkspaceGrpcService(
            null!,
            store,
            readinessGate,
            new WorkspaceExecTracker(),
            new StubRuntimeHealthProbe(true),
            null!,
            null!,
            null!,
            NullLogger<WorkspaceGrpcService>.Instance);

        ManagerStatusResponse response = await service.GetHostStatus(
            new WorkspacePingRequest(),
            TestServerCallContext.Instance);

        Assert.True(response.CoreReady);
        Assert.True(response.AgentsReady);
        Assert.False(response.AgentsPending);
        Assert.Empty(response.LastFailureClass);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public async Task ApplianceCoreReadyRequiresTheRuntimeAndSupervisedServices(
        bool runtimeAvailable, bool servicesReady, bool expectedCoreReady)
    {
        var service = new WorkspaceGrpcService(
            null!,
            CreateReconciledStore(),
            new WorkspaceReadinessGate(),
            new WorkspaceExecTracker(),
            new StubRuntimeHealthProbe(runtimeAvailable),
            null!,
            null!,
            null!,
            NullLogger<WorkspaceGrpcService>.Instance,
            applianceStatus: () => ("v1.2.3", true, servicesReady, !servicesReady));

        ManagerStatusResponse response = await service.GetHostStatus(
            new WorkspacePingRequest(),
            TestServerCallContext.Instance);

        Assert.True(response.Ok);
        Assert.Equal(expectedCoreReady, response.CoreReady);
        Assert.Equal(runtimeAvailable && !servicesReady, response.ApplianceTelemetryIntakeFailed);
        Assert.Equal("v1.2.3", response.ApplianceReleaseId);
        Assert.True(response.ApplianceVerificationMode);
    }

    [Fact]
    public async Task GetHostStatusKeepsCoreReadyWhileAgentStateIsReconciling()
    {
        WorkspaceDesiredStateStore store = CreateReconciledStore();
        WorkspaceDesiredStateSnapshot reconciled = store.Snapshot;
        _ = store.ApplyDesiredState(
            2,
            WorkspaceDesiredStateSyncReason.Change,
            reconciled.RuntimeSettings!,
            reconciled.DesiredWorkspaces,
            reconciled.DesiredContainerConnectors,
            reconciled.DesiredSandboxConnectorBindings);

        var readinessGate = new WorkspaceReadinessGate();
        readinessGate.SignalReady();
        readinessGate.Reset();
        var service = new WorkspaceGrpcService(
            null!,
            store,
            readinessGate,
            new WorkspaceExecTracker(),
            new StubRuntimeHealthProbe(true),
            null!,
            null!,
            null!,
            NullLogger<WorkspaceGrpcService>.Instance);

        ManagerStatusResponse response = await service.GetHostStatus(
            new WorkspacePingRequest(),
            TestServerCallContext.Instance);

        Assert.True(response.CoreReady);
        Assert.False(response.AgentsReady);
        Assert.True(response.AgentsPending);
        Assert.Equal(2, response.AcceptedVersion);
        Assert.Equal(1, response.ReconciledVersion);
    }

    [Fact]
    public async Task GetHostStatusReportsManagerReadyBeforeDesiredStateArrives()
    {
        var readinessGate = new WorkspaceReadinessGate();
        readinessGate.SignalReady();
        var service = new WorkspaceGrpcService(
            null!,
            new WorkspaceDesiredStateStore(),
            readinessGate,
            new WorkspaceExecTracker(),
            new StubRuntimeHealthProbe(true),
            null!,
            null!,
            null!,
            NullLogger<WorkspaceGrpcService>.Instance);

        ManagerStatusResponse response = await service.GetHostStatus(
            new WorkspacePingRequest(),
            TestServerCallContext.Instance);

        Assert.True(response.CoreReady);
        Assert.False(response.AgentsReady);
        Assert.False(response.AgentsPending);
        Assert.Equal(0, response.AcceptedVersion);
        Assert.Equal(0, response.ReconciledVersion);
    }

    [Fact]
    public async Task GetHostStatusDoesNotConfuseReconcileFailureWithManagerAvailability()
    {
        WorkspaceDesiredStateStore store = CreateReconciledStore();
        WorkspaceDesiredStateSnapshot reconciled = store.Snapshot;
        _ = store.ApplyDesiredState(
            2,
            WorkspaceDesiredStateSyncReason.Change,
            reconciled.RuntimeSettings!,
            reconciled.DesiredWorkspaces,
            reconciled.DesiredContainerConnectors,
            reconciled.DesiredSandboxConnectorBindings);
        Assert.True(store.TryMarkReconcileFailed(2, "sandbox_provision_failed"));

        var readinessGate = new WorkspaceReadinessGate();
        readinessGate.SignalReady();
        readinessGate.Reset();
        var service = new WorkspaceGrpcService(
            null!,
            store,
            readinessGate,
            new WorkspaceExecTracker(),
            new StubRuntimeHealthProbe(true),
            null!,
            null!,
            null!,
            NullLogger<WorkspaceGrpcService>.Instance);

        ManagerStatusResponse response = await service.GetHostStatus(
            new WorkspacePingRequest(),
            TestServerCallContext.Instance);

        Assert.True(response.CoreReady);
        Assert.False(response.AgentsReady);
        Assert.True(response.AgentsPending);
        Assert.Equal("failed", response.Lifecycle);
        Assert.Equal("sandbox_provision_failed", response.LastFailureClass);
    }

    [Fact]
    public async Task DesiredStateExpectedVersionConflictReturnsTypedOutcome()
    {
        var service = new WorkspaceGrpcService(
            null!,
            new WorkspaceDesiredStateStore(),
            new WorkspaceReadinessGate(),
            new WorkspaceExecTracker(),
            new StubRuntimeHealthProbe(true),
            null!,
            null!,
            null!,
            NullLogger<WorkspaceGrpcService>.Instance);
        string requestId = Guid.NewGuid().ToString("D");

        DesiredStateUpdateResponse response = await service.UpdateDesiredState(
            new WorkspaceDesiredStateUpdate
            {
                DesiredStateVersion = 1,
                SyncReason = WorkspaceDesiredStateSyncReason.Bootstrap,
                RequestId = requestId,
                ExpectedAcceptedVersion = 99,
            },
            TestServerCallContext.Instance);

        Assert.Equal(DesiredStateUpdateOutcome.Conflict, response.Outcome);
        Assert.Equal(requestId, response.RequestId);
        Assert.Equal(0, response.AcceptedVersion);
    }

    [Fact]
    public async Task DesiredStateMalformedRequestReturnsSanitizedTypedFailure()
    {
        var service = new WorkspaceGrpcService(
            null!,
            new WorkspaceDesiredStateStore(),
            new WorkspaceReadinessGate(),
            new WorkspaceExecTracker(),
            new StubRuntimeHealthProbe(true),
            null!,
            null!,
            null!,
            NullLogger<WorkspaceGrpcService>.Instance);

        DesiredStateUpdateResponse response = await service.UpdateDesiredState(
            new WorkspaceDesiredStateUpdate
            {
                DesiredStateVersion = 1,
                SyncReason = WorkspaceDesiredStateSyncReason.Bootstrap,
                RequestId = "not-a-uuid",
            },
            TestServerCallContext.Instance);

        Assert.Equal(DesiredStateUpdateOutcome.Failed, response.Outcome);
        Assert.Equal("Desired state was rejected. Consult the correlated Manager audit event.", response.Message);
    }

    [Fact]
    public async Task RebuildWorkspaceDelegatesToContainerTool()
    {
        ContainerContext rebuiltContext = new(
            ScopeType: "agent",
            ScopeId: "alpha",
            UserId: "user-1",
            HostWorkspacePath: "/tmp/rebuilt-alpha",
            ContainerWorkspacePath: "/workspace",
            Image: "localhost/kautuka-base:latest",
            DefaultCpuLimit: 2,
            DefaultMemoryLimit: "2g",
            DefaultTimeoutSeconds: 120,
            BaseCapabilities: [],
            ContainerEnvironment: new Dictionary<string, string>());

        var containerTool = new CapturingContainerTool(rebuiltContext);
        string workspaceRoot = Path.Combine(Path.GetTempPath(), "kautuka-manager-grpc");
        ContainerContext acceptedContext = rebuiltContext with
        {
            HostWorkspacePath = Path.Combine(workspaceRoot, "alpha"),
        };
        var desiredStateStore = new WorkspaceDesiredStateStore();
        _ = desiredStateStore.ApplyDesiredState(
            1,
            WorkspaceDesiredStateSyncReason.Bootstrap,
            new ManagerRuntimeSettings(
                new ManagerWorkspaceDefinition { BaseRoot = workspaceRoot },
                new ManagerSandboxRuntimeDefinition { Image = "localhost/kautuka-base:latest" },
                new WorkspaceTelemetryDefinition()),
            [acceptedContext],
            [],
            []);
        var service = new WorkspaceGrpcService(
            containerTool,
            desiredStateStore,
            new WorkspaceReadinessGate(),
            new WorkspaceExecTracker(),
            new StubRuntimeHealthProbe(true),
            null!,
            null!,
            null!,
            NullLogger<WorkspaceGrpcService>.Instance);

        WorkspaceContextResponse response = await service.RebuildWorkspace(
            new WorkspaceResolvedRequest
            {
                Context = new WorkspaceContextMessage
                {
                    ScopeType = "agent",
                    ScopeId = "alpha",
                    UserId = "user-1",
                    HostWorkspacePath = "/tmp/original-alpha",
                    ContainerWorkspacePath = "/workspace",
                    Image = "localhost/kautuka-base:latest",
                    DefaultTimeoutSeconds = 120,
                }
            },
            TestServerCallContext.Instance);

        Assert.True(response.Ok);
        Assert.NotNull(containerTool.RebuildRequest);
        Assert.Equal(acceptedContext.HostWorkspacePath, containerTool.RebuildRequest!.HostWorkspacePath);
        Assert.Equal(acceptedContext.Image, containerTool.RebuildRequest.Image);
        Assert.Equal(rebuiltContext.HostWorkspacePath, response.Context.HostWorkspacePath);
    }

    [Fact]
    public async Task RebuildWorkspaceResolvesAgentWorkspaceIndependentlyOfCallerIdentity()
    {
        string workspaceRoot = Path.Combine(Path.GetTempPath(), "kautuka-manager-grpc");
        var acceptedContext = new ContainerContext(
            ScopeType: "agent",
            ScopeId: "admin-roller",
            UserId: null,
            HostWorkspacePath: Path.Combine(workspaceRoot, "admin-roller"),
            ContainerWorkspacePath: "/workspace",
            Image: "localhost/kautuka-base:latest",
            DefaultCpuLimit: 2,
            DefaultMemoryLimit: "2g",
            DefaultTimeoutSeconds: 120,
            BaseCapabilities: [],
            ContainerEnvironment: new Dictionary<string, string>());
        var containerTool = new CapturingContainerTool(acceptedContext);
        var desiredStateStore = new WorkspaceDesiredStateStore();
        _ = desiredStateStore.ApplyDesiredState(
            1,
            WorkspaceDesiredStateSyncReason.Bootstrap,
            new ManagerRuntimeSettings(
                new ManagerWorkspaceDefinition { BaseRoot = workspaceRoot },
                new ManagerSandboxRuntimeDefinition { Image = "localhost/kautuka-base:latest" },
                new WorkspaceTelemetryDefinition()),
            [acceptedContext],
            [],
            []);
        var service = new WorkspaceGrpcService(
            containerTool,
            desiredStateStore,
            new WorkspaceReadinessGate(),
            new WorkspaceExecTracker(),
            new StubRuntimeHealthProbe(true),
            null!,
            null!,
            null!,
            NullLogger<WorkspaceGrpcService>.Instance);

        WorkspaceContextResponse response = await service.RebuildWorkspace(
            new WorkspaceResolvedRequest
            {
                Context = new WorkspaceContextMessage
                {
                    ScopeType = "agent",
                    ScopeId = "admin-roller",
                    UserId = "authenticated-caller",
                }
            },
            TestServerCallContext.Instance);

        Assert.True(response.Ok);
        Assert.Equal(acceptedContext.ScopeId, containerTool.RebuildRequest!.ScopeId);
        Assert.Equal(acceptedContext.HostWorkspacePath, containerTool.RebuildRequest.HostWorkspacePath);
        Assert.Equal(1, containerTool.RebuildRequest.DesiredStateVersion);
        Assert.NotEmpty(containerTool.RebuildRequest.SpecFingerprint);
    }

    [Fact]
    public async Task ExecResolvesAaatAgentWorkspaceIndependentlyOfAuthenticatedCaller()
    {
        string workspaceRoot = Path.Combine(Path.GetTempPath(), "kautuka-manager-grpc");
        var acceptedContext = new ContainerContext(
            ScopeType: "agent",
            ScopeId: "admin-roller",
            UserId: null,
            HostWorkspacePath: Path.Combine(workspaceRoot, "admin-roller"),
            ContainerWorkspacePath: "/workspace",
            Image: "localhost/kautuka-base:latest",
            DefaultCpuLimit: 2,
            DefaultMemoryLimit: "2g",
            DefaultTimeoutSeconds: 120,
            BaseCapabilities: [],
            ContainerEnvironment: new Dictionary<string, string>());
        var containerTool = new CapturingContainerTool(acceptedContext);
        var desiredStateStore = new WorkspaceDesiredStateStore();
        _ = desiredStateStore.ApplyDesiredState(
            1,
            WorkspaceDesiredStateSyncReason.Bootstrap,
            new ManagerRuntimeSettings(
                new ManagerWorkspaceDefinition { BaseRoot = workspaceRoot },
                new ManagerSandboxRuntimeDefinition { Image = "localhost/kautuka-base:latest" },
                new WorkspaceTelemetryDefinition()),
            [acceptedContext],
            [],
            []);
        var readinessGate = new WorkspaceReadinessGate();
        readinessGate.SignalReady();
        var service = new WorkspaceGrpcService(
            containerTool,
            desiredStateStore,
            readinessGate,
            new WorkspaceExecTracker(),
            new StubRuntimeHealthProbe(true),
            null!,
            null!,
            null!,
            NullLogger<WorkspaceGrpcService>.Instance);

        WorkspaceExecutionResponse response = await service.Exec(
            new WorkspaceExecRequest
            {
                Context = new WorkspaceContextMessage
                {
                    ScopeType = "agent",
                    ScopeId = "admin-roller",
                    UserId = "authenticated-caller",
                },
                Command = "roll a d72",
            },
            TestServerCallContext.Instance);

        Assert.True(response.Ok);
        Assert.Equal(acceptedContext.ScopeId, containerTool.RunShellRequest!.ScopeId);
        Assert.Equal(acceptedContext.HostWorkspacePath, containerTool.RunShellRequest.HostWorkspacePath);
        Assert.Equal(1, containerTool.RunShellRequest.DesiredStateVersion);
        Assert.NotEmpty(containerTool.RunShellRequest.SpecFingerprint);
        Assert.Equal("roll a d72", containerTool.RunShellCommand);
    }

    private sealed class StubRuntimeHealthProbe(bool available) : IManagerRuntimeHealthProbe
    {
        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken)
            => Task.FromResult(available);

        public Task<bool> RefreshAsync(CancellationToken cancellationToken)
            => Task.FromResult(available);
    }

    private static WorkspaceDesiredStateStore CreateReconciledStore()
    {
        var store = new WorkspaceDesiredStateStore();
        string workspaceRoot = Path.Combine(Path.GetTempPath(), "kautuka-manager-status");
        var workspace = new ContainerContext(
            "agent",
            "alpha",
            null,
            Path.Combine(workspaceRoot, "alpha"),
            "/workspace",
            "localhost/kautuka-base:latest",
            1,
            "512m",
            30,
            [],
            new Dictionary<string, string>());
        _ = store.ApplyDesiredState(
            1,
            WorkspaceDesiredStateSyncReason.Bootstrap,
            new ManagerRuntimeSettings(
                new ManagerWorkspaceDefinition { BaseRoot = workspaceRoot },
                new ManagerSandboxRuntimeDefinition(),
                new WorkspaceTelemetryDefinition()),
            [workspace],
            [],
            []);
        Assert.True(store.TryMarkReconcileStarted(1));
        Assert.True(store.TryMarkReconciled(
            1,
            WorkspaceReconcileTriggerKind.DesiredStateAccepted,
            DateTimeOffset.UtcNow));
        while (store.Updates.TryRead(out _))
        {
        }
        return store;
    }

    private sealed class CapturingContainerTool(ContainerContext rebuiltContext) : IContainerTool
    {
        public int SpawnCalls { get; private set; }
        public ContainerContext? RebuildRequest { get; private set; }

        public ContainerContext? RunShellRequest { get; private set; }

        public string? RunShellCommand { get; private set; }

        public Task PrimeWorkspaceAsync(ContainerContext context, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<ContainerContext> RebuildWorkspaceAsync(ContainerContext context, CancellationToken cancellationToken = default)
        {
            RebuildRequest = context;
            return Task.FromResult(rebuiltContext);
        }

        public Task<bool> DeleteWorkspaceAsync(ContainerContext context, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<OciSandboxSession> SpawnSandboxAsync(ContainerContext context, CancellationToken cancellationToken = default)
        {
            SpawnCalls++;
            throw new NotSupportedException();
        }

        public Task<ContainerExecutionResult> RunShellAsync(ContainerContext context, string command, int? timeoutSeconds = null, CancellationToken cancellationToken = default)
        {
            RunShellRequest = context;
            RunShellCommand = command;
            return Task.FromResult(new ContainerExecutionResult("completed", 0, "35", string.Empty));
        }

        public Task<OciSandboxSession> InspectSandboxAsync(ContainerContext context, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task CloseSandboxAsync(ContainerContext context, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private sealed class TestServerCallContext : ServerCallContext
    {
        public static readonly TestServerCallContext Instance = new();

        private readonly Dictionary<object, object> userState = [];
        private Metadata responseTrailers = [];
        private Status status;
        private WriteOptions? writeOptions;

        protected override string MethodCore => "RebuildWorkspace";

        protected override string HostCore => "localhost";

        protected override string PeerCore => "127.0.0.1";

        protected override DateTime DeadlineCore => DateTime.MaxValue;

        protected override Metadata RequestHeadersCore => [];

        protected override CancellationToken CancellationTokenCore => CancellationToken.None;

        protected override Metadata ResponseTrailersCore => responseTrailers;

        protected override IDictionary<object, object> UserStateCore => userState;

        protected override Status StatusCore
        {
            get => status;
            set => status = value;
        }

        protected override WriteOptions? WriteOptionsCore
        {
            get => writeOptions;
            set => writeOptions = value;
        }

        protected override AuthContext AuthContextCore => new(string.Empty, []);

        protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options)
            => throw new NotSupportedException();

        protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders)
            => Task.CompletedTask;
    }
}
