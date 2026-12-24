using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

using Kautuka.Hosting;
using Kautuka.Manager.Hosting;
using Kautuka.Manager.Protos;
using Kautuka.Telemetry.Security;
using Kautuka.Manager.RuntimeContainer.Hosting;
using Kautuka.Manager.RuntimeContainer.Hosting.NetworkAccess;
using Kautuka.NetworkAccessController;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kautuka.IntegrationTests;

public sealed class ApplianceServiceSupervisorTests
{
    private const string Id = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string Role = "credentialshost";
    private const UnixFileMode PrivateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    [Theory]
    [InlineData("200\n200\n503\n", false)]
    [InlineData("200\n200\n200\n", true)]
    public async Task TelemetryReadinessRequiresTraceIngestion(string responses, bool expected)
    {
        var commands = new List<IReadOnlyList<string>>();
        var podman = new PodmanCommandRunner((args, _) =>
        {
            commands.Add(args);
            return Task.FromResult(args[0] == "inspect"
                ? new PodmanCommandResult(0, "321", "")
                : new PodmanCommandResult(0, responses, ""));
        });

        Assert.Equal(expected, await ApplianceServiceReadiness.CheckTelemetryAsync(podman, "webhost", TestContext.Current.CancellationToken));
        Assert.Equal(2, commands.Count);
        Assert.Contains(commands[1], value => value.EndsWith("/v1/traces", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RefusesToAdoptOrRemoveAContainerOwnedByAnotherProcess()
    {
        var podman = new PodmanCommandRunner((args, _) => Task.FromResult(args[1] switch
        {
            "inspect" => new PodmanCommandResult(0, $$$"""[{"Id":"{{{Id}}}","Config":{"Labels":null}}]""", ""),
            _ => throw new InvalidOperationException($"Unexpected Podman call: {string.Join(' ', args)}"),
        }));
        var release = new VerifiedApplianceRelease("v1.2.3", "1.2.3", new ApplianceDeploymentDescriptor(1, 1,
            new Dictionary<string, string> { [Role] = "localhost/kautuka-credentials@sha256:" + Id }));
        using var supervisor = CreateSupervisor(podman, release, Path.GetTempPath());

        InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => supervisor.EnsureRunningAsync(Role, TestContext.Current.CancellationToken));
        Assert.Contains("outside appliance supervision", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GatewayCannotStartBeforeBoundaryAdmission()
    {
        int calls = 0;
        var podman = new PodmanCommandRunner((_, _) => { calls++; throw new InvalidOperationException("Unexpected Podman call."); });
        var release = new VerifiedApplianceRelease("v1", "1", new ApplianceDeploymentDescriptor(1, 1,
            new Dictionary<string, string> { ["gateway"] = "registry.example/gateway@sha256:" + Id }));
        using var supervisor = CreateSupervisor(podman, release, Path.GetTempPath());
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => supervisor.EnsureRunningAsync("gateway", TestContext.Current.CancellationToken));
        Assert.Contains("egress boundary", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData(true, true, false, true)]
    [InlineData(false, true, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(true, true, true, false)]
    public void GuidedRemoteHostWaitsForLocalConsent(bool offered, bool hasImage, bool verifying, bool expected)
    {
        var podman = new PodmanCommandRunner((_, _) => throw new InvalidOperationException());
        var images = new Dictionary<string, string>();
        if (hasImage) images.Add("remotehost", "registry.example/remotehost@sha256:" + Id);
        var release = new VerifiedApplianceRelease("v1", "1", new ApplianceDeploymentDescriptor(1, 1, images));
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var supervisor = new ApplianceServiceSupervisor(podman, release, root.FullName, root.FullName, root.FullName,
                NullLogger<ApplianceServiceSupervisor>.Instance, verificationMode: verifying, offerRemoteSetup: offered);
            Assert.False(supervisor.RemoteEnabled);
            string path = Path.Combine(root.CreateSubdirectory("gateway-remote").FullName, "owner-enabled");
            File.WriteAllText(path, "invalid");
            Assert.False(supervisor.RemoteEnabled);
            File.WriteAllBytes(path, []);
            Assert.Equal(expected, supervisor.RemoteEnabled);
            File.Delete(path);
            Assert.False(supervisor.RemoteEnabled);
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    [InlineData(true, true, false)]
    public async Task RemoteHostRequiresOptInSignedImageAndBoundary(bool enabled, bool hasSignedImage, bool verifying)
    {
        int calls = 0;
        var podman = new PodmanCommandRunner((_, _) => { calls++; throw new InvalidOperationException("Unexpected Podman call."); });
        var images = new Dictionary<string, string>();
        if (hasSignedImage) images.Add("remotehost", "registry.example/remotehost@sha256:" + Id);
        var release = new VerifiedApplianceRelease("v1", "1", new ApplianceDeploymentDescriptor(1, 1, images));
        string temp = Path.GetTempPath();
        using var supervisor = new ApplianceServiceSupervisor(podman, release, temp, temp, temp,
            NullLogger<ApplianceServiceSupervisor>.Instance, verificationMode: verifying, enableRemoteHost: enabled);
        if (enabled && hasSignedImage && !verifying)
        {
            InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => supervisor.EnsureRunningAsync("remotehost", TestContext.Current.CancellationToken));
            Assert.Contains("egress boundary", error.Message, StringComparison.Ordinal);
        }
        else
        {
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
                () => supervisor.EnsureRunningAsync("remotehost", TestContext.Current.CancellationToken));
        }
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public async Task MaintenanceDrainsOnlyOwnedContainersAfterManagerRestart(int stopExitCode, bool expected)
    {
        List<string> stopped = [];
        var podman = new PodmanCommandRunner((args, _) => Task.FromResult(args[0] switch
        {
            "ps" => new PodmanCommandResult(0, $$$"""
                [
                  {"Id":"{{{Id}}}","Names":["kautuka-appliance-credentialshost"],"Labels":{"io.kautuka.appliance.service":"credentialshost"}},
                  {"Names":["unmanaged"],"Labels":{"io.kautuka.appliance.service":"channelhost"}},
                  {"Names":["kautuka-appliance-gateway"],"Labels":{"io.kautuka.appliance.service":"webhost"}}
                ]
                """, ""),
            "stop" => Stop(args[^1]),
            _ => throw new InvalidOperationException($"Unexpected Podman call: {string.Join(' ', args)}"),
        }));
        var release = new VerifiedApplianceRelease("v1", "1", new ApplianceDeploymentDescriptor(1, 1,
            new Dictionary<string, string>()));
        using var supervisor = CreateSupervisor(podman, release, Path.GetTempPath());

        Assert.Equal(expected, await supervisor.StopCohortAsync(TestContext.Current.CancellationToken));
        Assert.Equal(new[] { Id }, stopped);

        PodmanCommandResult Stop(string id)
        {
            stopped.Add(id);
            return new PodmanCommandResult(stopExitCode, "", "");
        }
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public async Task StartupDrainsOnlyOwnedRelayEvenWhenNewReleaseDisablesRemoteAccess(int stopExitCode, bool expected)
    {
        List<string> stopped = [];
        var podman = new PodmanCommandRunner((args, _) => Task.FromResult(args[0] switch
        {
            "ps" => new PodmanCommandResult(0, $$$"""
                [
                  {"Id":"{{{Id}}}","Names":["kautuka-appliance-remotehost"],"Labels":{"io.kautuka.appliance.service":"remotehost"}},
                  {"Names":["kautuka-appliance-gateway"],"Labels":{"io.kautuka.appliance.service":"gateway"}},
                  {"Names":["another-relay"],"Labels":{"io.kautuka.appliance.service":"remotehost"}},
                  {"Names":["kautuka-appliance-remotehost"],"Labels":{"io.kautuka.appliance.service":"other"}}
                ]
                """, ""),
            "stop" => Stop(args[^1]),
            _ => throw new InvalidOperationException("Unexpected Podman call"),
        }));
        var release = new VerifiedApplianceRelease("v1", "1", new ApplianceDeploymentDescriptor(1, 1,
            new Dictionary<string, string>()));
        using var supervisor = CreateSupervisor(podman, release, Path.GetTempPath());
        Assert.Equal(expected, await supervisor.DrainPreviousRemoteHostAsync(TestContext.Current.CancellationToken));
        Assert.Equal(new[] { Id }, stopped);

        PodmanCommandResult Stop(string id)
        {
            stopped.Add(id);
            return new PodmanCommandResult(stopExitCode, "", "");
        }
    }

    [Fact]
    public async Task GatewayAllowlistBindsAndRevokesExactContainerAndImage()
    {
        string root = Path.Combine(Path.GetTempPath(), "gateway-admission-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var podman = new PodmanCommandRunner((_, _) => throw new InvalidOperationException("Unexpected Podman call."));
        await using var topology = new EgressTopologyManager(podman, new WorkloadAddressAllocator(Path.Combine(root, "ip.json")),
            new WorkloadPostStartVerifier(podman), new WorkloadRegistry(), root,
            hookStateDirectory: root, gatewayConnectEnvoyDirectory: Path.Combine(root, "envoy"));
        try
        {
            topology.WriteInfraAllowlist([]);
            Assert.Throws<InvalidOperationException>(() => topology.AuthorizeApplianceService("appliance-gateway", Id, "not-an-image-id"));
            topology.AuthorizeApplianceService("appliance-gateway", Id, "sha256:" + Id);
            using (JsonDocument allowlist = ReadAllowlist(root))
            {
                JsonElement entry = Assert.Single(allowlist.RootElement.GetProperty("entries").EnumerateArray());
                Assert.Equal(Id, entry.GetProperty("id").GetString());
                Assert.Equal("appliance-gateway", entry.GetProperty("role").GetString());
                Assert.Equal("sha256:" + Id, entry.GetProperty("image_digest").GetString());
                Assert.Equal("10.247.0.4", Assert.Single(entry.GetProperty("expected_ipv4").EnumerateArray()).GetString());
            }
            Assert.Throws<InvalidOperationException>(() => topology.AuthorizeApplianceService("appliance-gateway", new string('a', 64), "sha256:" + Id));
            topology.RevokeApplianceService("appliance-gateway", Id);
            using JsonDocument emptyAllowlist = ReadAllowlist(root);
            Assert.Empty(emptyAllowlist.RootElement.GetProperty("entries").EnumerateArray());
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GatewayVerificationFailureStopsAndRevokesBeforeAdoption(bool alreadyRunning)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Native hook fixture requires Linux paths.");
        string root = Path.Combine(Path.GetTempPath(), "gateway-verify-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string version = ProvisionHook(root, root);
        var calls = new List<string>();
        var podman = new PodmanCommandRunner((args, _) =>
        {
            string operation = args[0] == "--hooks-dir" ? args[2] : args[0];
            calls.Add(operation);
            if (operation is "start" or "inspect")
            {
                using JsonDocument allowlist = ReadAllowlist(root);
                JsonElement entry = Assert.Single(allowlist.RootElement.GetProperty("entries").EnumerateArray());
                Assert.Equal(Id, entry.GetProperty("id").GetString());
                Assert.Equal("sha256:" + Id, entry.GetProperty("image_digest").GetString());
            }
            return Task.FromResult(operation switch
            {
                "start" => new PodmanCommandResult(0, "", ""),
                "inspect" => new PodmanCommandResult(1, "", "namespace verification unavailable"),
                "stop" => new PodmanCommandResult(0, "", ""),
                _ => throw new InvalidOperationException("Unexpected Podman call."),
            });
        });
        await using var topology = new EgressTopologyManager(podman, new WorkloadAddressAllocator(Path.Combine(root, "ip.json")),
            new WorkloadPostStartVerifier(podman), new WorkloadRegistry(), root,
            hookStateDirectory: root, gatewayConnectEnvoyDirectory: Path.Combine(root, "envoy"));
        var release = new VerifiedApplianceRelease("v1", "1", new ApplianceDeploymentDescriptor(1, 1,
            new Dictionary<string, string> { ["gateway"] = "registry.example/gateway@sha256:" + Id }));
        using var supervisor = new ApplianceServiceSupervisor(podman, release, version, root, root,
            NullLogger<ApplianceServiceSupervisor>.Instance, topology: topology);
        try
        {
            topology.WriteInfraAllowlist([]);
            typeof(EgressTopologyManager).GetProperty(nameof(EgressTopologyManager.IsStartupGateOpen))!.SetValue(topology, true);
            object service = typeof(ApplianceServiceSupervisor).GetField("gateway", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(supervisor)!;
            service.GetType().GetProperty("ActiveContainer", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(service, Id);
            var verify = typeof(ApplianceServiceSupervisor).GetMethod("VerifyNetworkedServiceAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            using JsonDocument wrongNetwork = JsonDocument.Parse($$"""{ "Id": "{{Id}}", "NetworkSettings": { "Networks": {} } }""");
            JsonElement? inspection = alreadyRunning ? wrongNetwork.RootElement : null;
            Task action = (Task)verify.Invoke(supervisor, [service, Id, "sha256:" + Id, inspection, TestContext.Current.CancellationToken])!;
            await Assert.ThrowsAsync<InvalidOperationException>(() => action);
            Assert.Equal(alreadyRunning ? ["stop"] : ["start", "inspect", "stop"], calls);
            using JsonDocument allowlist = ReadAllowlist(root);
            Assert.Empty(allowlist.RootElement.GetProperty("entries").EnumerateArray());
        }
        finally { Directory.Delete(root, true); }
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GatewayCreateProfileMountsOnlyScopedPeerMaterial(bool confineManagerPeers)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Gateway appliance mounts require Linux paths.");
        string root = Path.Combine(Path.GetTempPath(), "gateway-mounts-" + Guid.NewGuid().ToString("N"));
        string state = Path.Combine(root, "state");
        string sockets = Path.Combine(root, "sockets");
        string connect = Path.Combine(root, "connect");
        string version = ProvisionHook(root, state);
        foreach (string path in new[] { Path.Combine(state, "gateway"), Path.Combine(state, "workspaces"), Path.Combine(state, "manager"),
            Path.Combine(state, "credentialsHost", "transport"), Path.Combine(state, "security", "channel", "gateway-private"),
            Path.Combine(state, "security", "channel", "gateway-trust"), Path.Combine(state, "security", "channel", "channel-private"),
            Path.Combine(state, "security", "channel", "channel-trust"),
            Path.Combine(state, "security", "channel", "offline-authority"), Path.Combine(sockets, "gateway"),
            Path.Combine(sockets, "manager"), Path.Combine(sockets, "credentialshost"), Path.Combine(sockets, "channelhost"), connect })
            Directory.CreateDirectory(path);
        foreach (string file in new[] { "manager/.ca.cer", "manager/" + ManagerClientIdentities.GatewayCertificateFileName,
            "credentialsHost/transport/.ca.cer", "credentialsHost/transport/.credentials-client.pfx",
            "security/channel/channel-trust/" + ChannelSecurityMaterialProvisioner.GatewayClientCertificate })
            File.WriteAllText(Path.Combine(state, file), "fixture");
        var podman = new PodmanCommandRunner((_, _) => throw new InvalidOperationException("Unexpected Podman call."));
        var release = new VerifiedApplianceRelease("v1", "1", new ApplianceDeploymentDescriptor(1, 1,
            new Dictionary<string, string> { ["gateway"] = "registry.example/gateway@sha256:" + Id }));
        using var supervisor = new ApplianceServiceSupervisor(podman, release, version, state, sockets,
            NullLogger<ApplianceServiceSupervisor>.Instance, gatewayConnectDirectory: connect, confineManagerPeers: confineManagerPeers);
        try
        {
            object service = typeof(ApplianceServiceSupervisor).GetField("gateway", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(supervisor)!;
            var build = typeof(ApplianceServiceSupervisor).GetMethod("BuildCreateArgs", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var args = Assert.IsType<List<string>>(build.Invoke(supervisor, [service, release.Deployment.Images["gateway"], "sha256:" + Id]));
            Assert.Equal(confineManagerPeers, args.Contains("label=type:" + ManagerSocketSelinux.ClientType, StringComparer.Ordinal));
            Assert.Contains("io.kautuka.role=appliance-gateway", args);
            Assert.Contains("io.kautuka.image-id=sha256:" + Id, args);
            Assert.Contains(args, arg => arg.StartsWith("io.kautuka.appliance.channel-certificate=", StringComparison.Ordinal));
            Assert.Contains(args, item => item.Contains("kautuka-workload:ip=10.247.0.4", StringComparison.Ordinal));
            Assert.Contains(args, item => item.StartsWith(connect + ":/run/kautuka-gateway-connect:ro", StringComparison.Ordinal));
            Assert.Contains(args, item => item.StartsWith(Path.Combine(state, "security", "channel", "gateway-private") + ":", StringComparison.Ordinal));
            Assert.DoesNotContain(args, item => item.Contains(Path.Combine(state, "security", "channel", "channel-private"), StringComparison.Ordinal));
            Assert.DoesNotContain(args, item => item.Contains(Path.Combine(state, "security", "channel", "offline-authority"), StringComparison.Ordinal));
            Assert.DoesNotContain(args, item => item.StartsWith(Path.Combine(state, "credentialsHost") + ":", StringComparison.Ordinal));
            Assert.DoesNotContain(args, item => item.StartsWith(Path.Combine(state, "manager") + ":", StringComparison.Ordinal));
            string firstFingerprint = Assert.Single(args, item => item.StartsWith("io.kautuka.appliance.peer-credentials=", StringComparison.Ordinal));
            File.WriteAllText(Path.Combine(state, "manager", ".ca.cer"), "rotated");
            var rotated = Assert.IsType<List<string>>(build.Invoke(supervisor, [service, release.Deployment.Images["gateway"], "sha256:" + Id]));
            string rotatedFingerprint = Assert.Single(rotated, item => item.StartsWith("io.kautuka.appliance.peer-credentials=", StringComparison.Ordinal));
            Assert.NotEqual(firstFingerprint, rotatedFingerprint);
            if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
            string issuer = Path.Combine(state, "security", "mobile-enrollment.json");
            File.WriteAllText(issuer, "owner-secret-fixture");
            File.SetUnixFileMode(issuer, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            var images = new Dictionary<string, string>(release.Deployment.Images)
            {
                ["remotehost"] = "registry.example/remotehost@sha256:" + Id,
            };
            var signedRelease = new VerifiedApplianceRelease("v1", "1", new ApplianceDeploymentDescriptor(1, 1, images));
            using var enabled = new ApplianceServiceSupervisor(podman, signedRelease, version, state, sockets,
                NullLogger<ApplianceServiceSupervisor>.Instance, gatewayConnectDirectory: connect, enableRemoteHost: true);
            List<string> Profile(object role, string image) =>
                Assert.IsType<List<string>>(build.Invoke(enabled, [role, image, "sha256:" + Id]));
            var gatewayArgs = Profile(service, images["gateway"]);
            Assert.Contains(issuer + ":/run/kautuka/mobile-enrollment.json:ro,Z", gatewayArgs);
            Assert.DoesNotContain(gatewayArgs, item => item.Contains("owner-secret-fixture", StringComparison.Ordinal));
            object relay = typeof(ApplianceServiceSupervisor).GetField("remoteHost", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(enabled)!;
            var relayArgs = Profile(relay, images["remotehost"]);
            Assert.DoesNotContain(relayArgs, item => item.Contains("mobile-enrollment", StringComparison.Ordinal));
            Assert.Contains(relayArgs, item => item.EndsWith(":/run/kautuka/gateway-remote:ro,z", StringComparison.Ordinal));
            File.SetUnixFileMode(issuer, UnixFileMode.UserRead | UnixFileMode.OtherRead);
            Assert.DoesNotContain(Profile(service, images["gateway"]), item => item.Contains("mobile-enrollment", StringComparison.Ordinal));
        }
        finally { Directory.Delete(root, true); }
    }
    [Fact]
    public async Task LiveCredentialsAndChannelHostRestartWithScopedTrust()
    {
        string? fixture = Environment.GetEnvironmentVariable("KAUTUKA_CREDENTIALS_CONTAINER_TEST_ROOT");
        Assert.SkipUnless(OperatingSystem.IsLinux() && !string.IsNullOrEmpty(fixture),
            "Requires a dedicated Linux rootless Podman fixture and service archives.");
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        string root = Path.GetFullPath(fixture!);
        string runtime = Path.Combine(root, "runtime");
        Assert.False(Directory.Exists(runtime));
        string sockets = Path.Combine(runtime, "sockets");
        foreach (string role in new[] { Role, "channelhost", "gateway", "manager", "updateservice" })
            Directory.CreateDirectory(Path.Combine(sockets, role), PrivateDirectory);
        string manager = Path.Combine(runtime, "manager");
        Directory.CreateDirectory(manager);
        ChannelSecurityMaterialDirectories securityRoots = ProvisionTrust(runtime, manager);
        string writerLock = Path.Combine(runtime, "writer.lock");
        await File.WriteAllTextAsync(writerLock, string.Empty, TestContext.Current.CancellationToken);
        string helperLock = Path.Combine(runtime, "helper.lock");
        await File.WriteAllTextAsync(helperLock, string.Empty, TestContext.Current.CancellationToken);
        if (File.Exists("/sys/fs/selinux/enforce"))
        {
            using Process label = Process.Start(new ProcessStartInfo("chcon")
            {
                UseShellExecute = false,
                ArgumentList = { "--type=container_file_t", "--range=s0", writerLock, helperLock },
            }) ?? throw new InvalidOperationException("Could not label the fixture writer lock.");
            await label.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.Equal(0, label.ExitCode);
        }
        string images = Path.Combine(root, "service-images");
        string? gatewayHook = Environment.GetEnvironmentVariable("KAUTUKA_GATEWAY_CONTAINER_TEST_HOOK");
        bool gatewayEnabled = !string.IsNullOrWhiteSpace(gatewayHook) && File.Exists(Path.Combine(images, "gateway.tar"));
        bool webHostEnabled = gatewayEnabled && Environment.GetEnvironmentVariable("KAUTUKA_WEBHOST_CONTAINER_TEST") == "1";
        bool updaterEnabled = gatewayEnabled && Environment.GetEnvironmentVariable("KAUTUKA_UPDATER_CONTAINER_TEST") == "1";
        string? fixtureHooks = null;
        byte[] deployment = await File.ReadAllBytesAsync(Path.Combine(images, "appliance-deployment.json"),
            TestContext.Current.CancellationToken);
        using var manifest = JsonDocument.Parse(deployment);
        string image = manifest.RootElement.GetProperty("services").GetProperty(Role).GetProperty("image").GetString()!;
        string channelImage = manifest.RootElement.GetProperty("services").GetProperty("channelhost").GetProperty("image").GetString()!;
        var imageMap = new Dictionary<string, string> { [Role] = image, ["channelhost"] = channelImage };
        if (gatewayEnabled) imageMap["gateway"] = manifest.RootElement.GetProperty("services").GetProperty("gateway").GetProperty("image").GetString()!;
        if (webHostEnabled) imageMap["webhost"] = manifest.RootElement.GetProperty("services").GetProperty("webhost").GetProperty("image").GetString()!;
        if (updaterEnabled) imageMap["updateservice"] = manifest.RootElement.GetProperty("services").GetProperty("updateservice").GetProperty("image").GetString()!;
        var release = new VerifiedApplianceRelease("v1.2.3", "1.2.3", new ApplianceDeploymentDescriptor(1, 1, imageMap));
        var engine = new PodmanCommandRunner();
        string[] isolatedStore = ["--storage-driver", "vfs", "--root", Path.Combine(runtime, "store"), "--runroot", Path.Combine(runtime, "run")];
        if (gatewayEnabled)
        {
            PodmanCommandResult hostStore = await engine.RunAsync(["info", "--format", "{{.Store.GraphRoot}}"], 15, TestContext.Current.CancellationToken);
            Assert.Equal(0, hostStore.ExitCode);
            Assert.True(Path.IsPathFullyQualified(hostStore.StdOut.Trim()));
            isolatedStore =
            [
                "--storage-driver", "overlay", "--storage-opt", $"additionalimagestore={hostStore.StdOut.Trim()}",
                "--root", Path.Combine(runtime, "store"), "--runroot", Path.Combine(runtime, "run"),
                "--network-config-dir", Path.Combine(runtime, "network-config"),
            ];
        }
        var creates = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var podman = new PodmanCommandRunner(async (args, token, standardInput) =>
        {
            if (args.Count > 2 && args[0] == "create")
            {
                string name = args[2];
                creates[name] = [.. args];
            }
            string[] hookOptions = fixtureHooks is not null && !args.Contains("--hooks-dir", StringComparer.Ordinal)
                ? ["--hooks-dir", fixtureHooks]
                : [];
            PodmanCommandResult result = await engine.RunAsync(
                [.. isolatedStore, .. hookOptions, .. args.Select((arg, index) => arg == "/run/kautuka-db-writer.lock:/run/kautuka-db-writer.lock:ro"
                    ? $"{writerLock}:/run/kautuka-db-writer.lock:ro"
                    : arg == "/run/kautuka-helper-run.lock:/run/kautuka-helper-run.lock:ro" ? $"{helperLock}:/run/kautuka-helper-run.lock:ro"
                    : fixtureHooks is not null && index > 0 && args[index - 1] == "--hooks-dir" ? fixtureHooks
                    : webHostEnabled && arg == "127.0.0.1:20229:20229" ? "127.0.0.1::20229" : arg)], 30, token, standardInput: standardInput);
            if (result.ExitCode == 0 && fixtureHooks is not null && args.Count >= 3 && args[0] == "container" && args[1] == "inspect"
                && args[2].StartsWith("kautuka-appliance-", StringComparison.Ordinal))
                return result with { StdOut = NormalizeFixtureCreateCommand(result.StdOut, isolatedStore, fixtureHooks, writerLock, helperLock, runtime) };
            return result;
        });
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        PodmanCommandResult load = await podman.RunAsync(["load", "--input", Path.Combine(images, Role + ".tar")], 30, cancellation);
        Assert.True(load.ExitCode == 0, load.StdErr);
        PodmanCommandResult channelLoad = await podman.RunAsync(["load", "--input", Path.Combine(images, "channelhost.tar")], 30, cancellation);
        Assert.True(channelLoad.ExitCode == 0, channelLoad.StdErr);

        using var supervisor = new ApplianceServiceSupervisor(podman, release, root, runtime, sockets, NullLogger<ApplianceServiceSupervisor>.Instance);
        try
        {
            Assert.False(Directory.Exists(Path.Combine(runtime, "credentialsHost")));
            string first = await supervisor.EnsureRunningAsync(Role, cancellation);
            Assert.Equal(PrivateDirectory, File.GetUnixFileMode(Path.Combine(runtime, "credentialsHost")));
            string socket = Path.Combine(sockets, Role, "credentialshost.sock");
            string transport = Path.Combine(runtime, "credentialsHost", "transport");
            await WaitForReadinessAsync(socket, Path.Combine(transport, ".ca.cer"), Path.Combine(transport, ".credentials-client.pfx"), cancellation);
            byte[] originalCa = await File.ReadAllBytesAsync(Path.Combine(transport, ".ca.cer"), cancellation);
            Assert.NotEmpty(originalCa);
            Assert.NotEmpty(Directory.GetFiles(Path.Combine(runtime, "credentialsHost", "vault")));
            Assert.Equal(0, (await podman.RunAsync(["stop", first], 30, cancellation)).ExitCode);
            Assert.Equal(first, await supervisor.EnsureRunningAsync(Role, cancellation));
            await WaitForReadinessAsync(socket, Path.Combine(transport, ".ca.cer"), Path.Combine(transport, ".credentials-client.pfx"), cancellation);
            Assert.Equal(originalCa, await File.ReadAllBytesAsync(Path.Combine(transport, ".ca.cer"), cancellation));

            Assert.False(Directory.Exists(Path.Combine(runtime, "channelHost")));
            string channel = await supervisor.EnsureRunningAsync("channelhost", cancellation);
            Assert.Equal(PrivateDirectory, File.GetUnixFileMode(Path.Combine(runtime, "channelHost")));
            string channelSocket = Path.Combine(sockets, "channelhost", "channelhost.sock");
            string channelCa = Path.Combine(securityRoots.GatewayTrustRoot, ChannelSecurityMaterialProvisioner.CaCertificate);
            string gatewayClient = Path.Combine(securityRoots.GatewayPrivateRoot, ChannelSecurityMaterialProvisioner.GatewayClientPfx);
            await WaitForReadinessAsync(channelSocket, channelCa, gatewayClient, cancellation);
            Assert.True(creates.TryGetValue("kautuka-appliance-channelhost", out string[]? channelArgs));
            Assert.Contains("HOME=/tmp", channelArgs!);
            Assert.Contains(channelArgs!, arg => arg.Contains(securityRoots.ChannelPrivateRoot, StringComparison.Ordinal));
            Assert.Contains(channelArgs!, arg => arg.Contains(securityRoots.ChannelTrustRoot, StringComparison.Ordinal));
            Assert.DoesNotContain(channelArgs!, arg => arg.Contains(securityRoots.GatewayPrivateRoot, StringComparison.Ordinal));
            Assert.DoesNotContain(channelArgs!, arg => arg.Contains(securityRoots.AuthorityRoot!, StringComparison.Ordinal));
            PodmanCommandResult channelInspect = await podman.RunAsync(["container", "inspect", channel], 15, cancellation);
            Assert.Equal(0, channelInspect.ExitCode);
            AssertChannelMounts(channelInspect.StdOut, securityRoots);
            Assert.Equal(0, (await podman.RunAsync(["stop", channel], 30, cancellation)).ExitCode);
            Assert.True(await ApplianceServiceReadiness.CheckAsync(socket, Path.Combine(transport, ".ca.cer"), Path.Combine(transport, ".credentials-client.pfx"), cancellation));
            Assert.Equal(channel, await supervisor.EnsureRunningAsync("channelhost", cancellation));
            await WaitForReadinessAsync(channelSocket, channelCa, gatewayClient, cancellation);
            Assert.True(await ApplianceServiceReadiness.CheckAsync(socket, Path.Combine(transport, ".ca.cer"), Path.Combine(transport, ".credentials-client.pfx"), cancellation));
            if (gatewayEnabled)
            {
                Assert.True(OperatingSystem.IsLinux());
                await RunGatewayFixtureAsync(root, runtime, sockets, images, gatewayHook!, writerLock,
                    podman, release, hooks => fixtureHooks = hooks, cancellation);
            }
        }
        catch (Exception ex)
        {
            PodmanCommandResult logs = await podman.RunAsync(["logs", "kautuka-appliance-credentialshost"], 10, CancellationToken.None);
            PodmanCommandResult channelLogs = await podman.RunAsync(["logs", "kautuka-appliance-channelhost"], 10, CancellationToken.None);
            PodmanCommandResult gatewayLogs = await podman.RunAsync(["logs", "kautuka-appliance-gateway"], 10, CancellationToken.None);
            PodmanCommandResult webHostLogs = await podman.RunAsync(["logs", "kautuka-appliance-webhost"], 10, CancellationToken.None);
            throw new InvalidOperationException($"{ex.Message}\nCredentialsHost logs:\n{logs.StdOut}\n{logs.StdErr}\nChannelHost logs:\n{channelLogs.StdOut}\n{channelLogs.StdErr}\nGateway logs:\n{gatewayLogs.StdOut}\n{gatewayLogs.StdErr}\nWebHost logs:\n{webHostLogs.StdOut}\n{webHostLogs.StdErr}", ex);
        }
        finally
        {
            await podman.RunAsync(["rm", "--force", "--ignore", "--time", "0", "kautuka-appliance-gateway"], 20, CancellationToken.None);
            await podman.RunAsync(["rm", "--force", "--ignore", "--time", "0", "kautuka-appliance-channelhost"], 20, CancellationToken.None);
            await podman.RunAsync(["rm", "--force", "--ignore", "--time", "0", "kautuka-appliance-credentialshost"],
                20, CancellationToken.None);
        }
    }

    private static async Task RunGatewayFixtureAsync(string root, string runtime, string sockets, string images, string nativeHook,
        string writerLock, PodmanCommandRunner podman, VerifiedApplianceRelease release, Action<string> setFixtureHooks, CancellationToken token)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        string version = ProvisionHook(root, runtime);
        string installedHook = Path.Combine(version, "scripts", "kautuka-oci-hook");
        File.Copy(nativeHook, installedHook, overwrite: true);
        File.SetUnixFileMode(installedHook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string hookStateHome = Path.Combine(runtime, "isolated-hook-state");
        string hookState = Path.Combine(hookStateHome, "kautuka", "nac");
        Directory.CreateDirectory(hookState);
        string fixtureHooks = Path.Combine(runtime, "isolated-hooks");
        Directory.CreateDirectory(fixtureHooks);
        string currentHook = Path.Combine(root, "manager-install", "current", "scripts", "kautuka-oci-hook");
        await File.WriteAllTextAsync(Path.Combine(fixtureHooks, "fixture.json"), JsonSerializer.Serialize(new
        {
            version = "1.0.0",
            hook = new { path = currentHook, timeout = 45, env = new[] { "XDG_STATE_HOME=" + hookStateHome } },
            when = new { always = true },
            stages = new[] { "createRuntime" },
        }), token);
        setFixtureHooks(fixtureHooks);
        foreach (string name in new[] { "gateway", "workspaces" }) Directory.CreateDirectory(Path.Combine(runtime, name));
        GatewayConnectCertificateMaterial certificates = GatewayConnectCertificateMaterial.Ensure(Path.Combine(runtime, "connect-certificates"));
        PodmanCommandResult load = await podman.RunAsync(["load", "--input", Path.Combine(images, "gateway.tar")], 120, token);
        Assert.True(load.ExitCode == 0, load.StdErr);
        string networkState = Path.Combine(runtime, "network");
        string envoySockets = Path.Combine(sockets, "envoy");
        ApplianceTelemetry.EnsureRootConfiguration(runtime);
        string? telemetryAuthorization = ApplianceTelemetry.ReadIngestionAuthorization(runtime);
        var registry = new WorkloadRegistry();
        using var policy = new NetworkAccessPolicyStore(Path.Combine(networkState, "policy.json"));
        policy.SetRule(new NetworkAccessActor("fixture-admin", true),
            new RuleWriteSpec("agent", "system", "channelhost", null, "slack.com", "host", 443, true), policy.Revision);
        using var logs = LoggerFactory.Create(builder => builder.AddSimpleConsole());
        bool useEnvoySelinuxDomain = Environment.GetEnvironmentVariable("KAUTUKA_DEV_ENVOY_SELINUX") == "1";
        await using var topology = new EgressTopologyManager(podman, new WorkloadAddressAllocator(Path.Combine(networkState, "ip.json")),
            new WorkloadPostStartVerifier(podman), registry, networkState,
            logs.CreateLogger<EgressTopologyManager>(), envoySocketHostDir: envoySockets, hookStateDirectory: hookState,
            policyStore: policy, useDevelopmentSelinuxDomain: useEnvoySelinuxDomain,
            gatewayConnectEnvoyDirectory: certificates.EnvoyDirectory, telemetryAuthorization: telemetryAuthorization);
        using var audit = new NetworkAccessAuditRing(Path.Combine(networkState, "audit.jsonl"));
        var controller = new NetworkAccessController.NetworkAccessController(policy, registry, audit,
            isContainerAuthorizationGateOpen: () => topology.IsStartupGateOpen);
        await using var authorization = EnvoyAuthorizationHost.Create(controller, new EnvoyAuthorizationHostOptions
        {
            SocketPath = Path.Combine(envoySockets, "envoy.sock"),
            LockFilePath = Path.Combine(networkState, "networkaccess.lock"),
        });
        int imageInspections = 0;
        var containerInspections = new List<int>();
        bool failBatch = false;
        bool rejectTraces = false;
        var gatewayPodman = new PodmanCommandRunner((args, cancellation) =>
        {
            if (args.Count >= 2 && args[0] == "image" && args[1] == "inspect") imageInspections++;
            if (args.Count >= 3 && args[0] == "container" && args[1] == "inspect")
            {
                containerInspections.Add(args.Count - 2);
                if (failBatch && args.Count > 3)
                    return Task.FromResult(new PodmanCommandResult(125, "", "fixture: batch failed"));
            }
            if (rejectTraces && args[0] == "unshare" && args.Any(static arg => arg.EndsWith("/v1/traces", StringComparison.Ordinal)))
                return Task.FromResult(new PodmanCommandResult(22, "200\n200\n503\n", "fixture: trace intake unavailable"));
            return podman.RunAsync(args, 30, cancellation);
        });
        int webHostPort = 0;
        using var gateway = new ApplianceServiceSupervisor(gatewayPodman, release, version, runtime, sockets,
            NullLogger<ApplianceServiceSupervisor>.Instance, topology, certificates.GatewayDirectory,
            superviseObservability: true, superviseUpdateService: release.Deployment.Images.ContainsKey("updateservice"),
            checkWebHostReadiness: cancellation => ApplianceServiceReadiness.CheckWebHostAsync(cancellation, webHostPort));
        try
        {
            foreach (string image in new[] { EgressTopologyManager.BoundaryInitImage, EgressTopologyManager.EnvoyPinnedImage,
                EgressTopologyManager.CoreDnsPinnedImage, EgressTopologyManager.CanaryBasePinnedImage, EgressTopologyManager.ObservabilityPinnedImage })
            {
                PodmanCommandResult available = await podman.RunAsync(["image", "exists", image], 10, token);
                Assert.True(available.ExitCode == 0, $"Missing pinned egress fixture image {image}.");
            }
            await authorization.StartAsync(token);
            await topology.InitializeProductionAsync(registry, isWindowsHostNativeDev: false, token);
            Assert.True(topology.IsStartupGateOpen);
            foreach (string service in new[] { "kautuka-egress-envoy", "kautuka-egress-dns" })
            {
                PodmanCommandResult state = await podman.RunAsync(["inspect", "--format", "{{.State.Status}}", service], 10, token);
                Assert.Equal(0, state.ExitCode);
                Assert.Equal("running", state.StdOut.Trim());
            }
            string collector = await gateway.EnsureRunningAsync("observability", token);
            Assert.Equal(collector, await gateway.EnsureRunningAsync("observability", token));
            PodmanCommandResult collectorEnvironment = await podman.RunAsync(
                ["inspect", "--format", "{{range .Config.Env}}{{println .}}{{end}}", collector], 10, token);
            Assert.Equal(0, collectorEnvironment.ExitCode);
            string[] collectorSettings = collectorEnvironment.StdOut.Split('\n', StringSplitOptions.TrimEntries);
            Assert.True(collectorSettings.Contains("ZO_MMDB_DISABLE_DOWNLOAD=true", StringComparer.Ordinal), "Collector GeoIP downloads should be disabled.");
            Assert.True(collectorSettings.Contains("ZO_MODEL_PRICING_ENABLED=false", StringComparer.Ordinal), "Collector pricing sync should be disabled.");
            await WaitForCollectorAsync(podman, collector, token);
            if (telemetryAuthorization is null)
            {
                telemetryAuthorization = await ApplianceTelemetry.ProvisionIngestionAuthorizationAsync(podman, runtime, collector, token);
                Assert.NotNull(telemetryAuthorization);
                topology.ScheduleTelemetryAuthorization(telemetryAuthorization);
                DateTimeOffset configDeadline = DateTimeOffset.UtcNow.AddSeconds(45);
                while (topology.TelemetryConfigurationPending && DateTimeOffset.UtcNow < configDeadline)
                    await Task.Delay(100, token);
                Assert.False(topology.TelemetryConfigurationPending);
                Assert.True(topology.IsStartupGateOpen);
            }
            Assert.True(telemetryAuthorization == ApplianceTelemetry.ReadIngestionAuthorization(runtime),
                "The retained ingestion secret was not reused.");
            string rootAuthorization = ApplianceTelemetry.ReadRootAuthorization(runtime);
            string envoyConfiguration = await File.ReadAllTextAsync(Path.Combine(networkState, "nac", "envoy", "envoy.yaml"), token);
            Assert.False(envoyConfiguration.Contains(rootAuthorization, StringComparison.Ordinal), "Envoy received the collector's root credential.");
            Assert.Equal(0, (await podman.RunAsync(["stop", collector], 30, token)).ExitCode);
            Assert.Equal(collector, await gateway.EnsureRunningAsync("observability", token));
            await WaitForCollectorAsync(podman, collector, token);
            string credentials = await gateway.EnsureRunningAsync(Role, token);
            string channel = await gateway.EnsureRunningAsync("channelhost", token);
            Assert.Equal(channel, registry.FindByIp(NetworkAddressClassifier.ApplianceChannelHostAddress)?.ContainerId);
            Assert.Equal(credentials, await gateway.EnsureRunningAsync(Role, token));
            Assert.Equal(channel, await gateway.EnsureRunningAsync("channelhost", token));
            await CheckCollectorRelayAsync(podman, credentials, token);
            await CheckCollectorRelayAsync(podman, channel, token);
            if (release.Deployment.Images.ContainsKey("updateservice"))
            {
                PodmanCommandResult updaterImage = await podman.RunAsync(["load", "--input", Path.Combine(images, "updateservice.tar")], 60, token);
                Assert.True(updaterImage.ExitCode == 0, updaterImage.StdErr);
                string updater = await gateway.EnsureRunningAsync("updateservice", token);
                Assert.Equal(updater, await gateway.EnsureRunningAsync("updateservice", token));
                await WaitForReadinessAsync(Path.Combine(sockets, "updateservice", "updateservice.sock"),
                    Path.Combine(runtime, "updateService", ".ca.cer"), Path.Combine(runtime, "updateService", ".updateservice-client.pfx"), token);
                await CheckCollectorRelayAsync(podman, updater, token);
            }
            imageInspections = 0;
            string id = await gateway.EnsureRunningAsync("gateway", token);
            Assert.Equal(id, await gateway.EnsureRunningAsync("gateway", token));
            Assert.Equal(1, imageInspections);
            PodmanCommandResult inspected = await podman.RunAsync(["container", "inspect", id], 15, token);
            Assert.Equal(0, inspected.ExitCode);
            AssertGatewayMounts(inspected.StdOut, runtime);
            string socket = Path.Combine(sockets, "gateway", "gateway.sock");
            bool ready = false;
            for (int attempt = 0; attempt < 40 && !ready; attempt++)
            {
                ready = await ApplianceServiceReadiness.CheckGatewayAsync(socket, token);
                if (!ready) await Task.Delay(TimeSpan.FromMilliseconds(250), token);
            }
            Assert.True(ready, "Gateway did not answer its health probe.");
            await CheckCollectorRelayAsync(podman, id, token);
            Assert.Equal(0, (await podman.RunAsync(["stop", id], 30, token)).ExitCode);
            Assert.True(await ApplianceServiceReadiness.CheckAsync(Path.Combine(sockets, "credentialshost", "credentialshost.sock"),
                Path.Combine(runtime, "credentialsHost", "transport", ".ca.cer"),
                Path.Combine(runtime, "credentialsHost", "transport", ".credentials-client.pfx"), token));
            Assert.True(await ApplianceServiceReadiness.CheckAsync(Path.Combine(sockets, "channelhost", "channelhost.sock"),
                Path.Combine(runtime, "security", "channel", "gateway-trust", ChannelSecurityMaterialProvisioner.CaCertificate),
                Path.Combine(runtime, "security", "channel", "gateway-private", ChannelSecurityMaterialProvisioner.GatewayClientPfx), token));
            Assert.Equal(id, await gateway.EnsureRunningAsync("gateway", token));
            ready = false;
            for (int attempt = 0; attempt < 40 && !ready; attempt++)
            {
                ready = await ApplianceServiceReadiness.CheckGatewayAsync(socket, token);
                if (!ready) await Task.Delay(TimeSpan.FromMilliseconds(250), token);
            }
            Assert.True(ready, "Gateway did not recover after restart.");
            if (release.Deployment.Images.ContainsKey("webhost"))
            {
                webHostPort = await CheckPublishedWebHostAsync(gateway, podman, images, token);
                Assert.True(File.Exists(Path.Combine(runtime, "gateway", "setup-token")));
                await WaitForServiceLogsAsync(podman, collector, rootAuthorization, token);
                Assert.False(gateway.IsReady);
                await gateway.ReconcileServicesAsync(token);
                Assert.True(gateway.IsReady);
                int serviceCount = release.Deployment.Images.ContainsKey("updateservice") ? 6 : 5;
                containerInspections.Clear();
                await gateway.ReconcileServicesAsync(token);
                Assert.Equal([serviceCount], containerInspections);
                Assert.True(gateway.IsReady);
                containerInspections.Clear();
                failBatch = true;
                await gateway.ReconcileServicesAsync(token);
                Assert.Equal(serviceCount + 1, containerInspections.Count);
                Assert.Equal(serviceCount, containerInspections[0]);
                Assert.All(containerInspections.Skip(1), count => Assert.Equal(1, count));
                Assert.True(gateway.IsReady);
                failBatch = false;

                rejectTraces = true;
                await gateway.ReconcileServicesAsync(token);
                Assert.False(gateway.IsReady);
                Assert.True(gateway.TelemetryIntakeFailed);
                rejectTraces = false;
                await gateway.ReconcileServicesAsync(token);
                Assert.True(gateway.IsReady);
                Assert.False(gateway.TelemetryIntakeFailed);

                Assert.True(await ApplianceServiceReadiness.CheckTelemetryAsync(podman, "kautuka-appliance-webhost", token),
                    "Envoy did not accept all three OTLP requests before the collector stopped.");
                Assert.Equal(0, (await podman.RunAsync(["stop", collector], 30, token)).ExitCode);
                Assert.False(await ApplianceServiceReadiness.CheckTelemetryAsync(podman, "kautuka-appliance-webhost", token),
                    "Envoy accepted OTLP with the collector stopped.");
                Assert.Equal(collector, await gateway.EnsureRunningAsync("observability", token));
                await WaitForCollectorAsync(podman, collector, token);
                bool telemetryReady = false;
                for (int attempt = 0; attempt < 20 && !telemetryReady; attempt++)
                {
                    telemetryReady = await ApplianceServiceReadiness.CheckTelemetryAsync(podman, "kautuka-appliance-webhost", token);
                    if (!telemetryReady) await Task.Delay(TimeSpan.FromMilliseconds(250), token);
                }
                Assert.True(telemetryReady, "Envoy did not recover all three OTLP routes after the collector restarted.");
            }
            Assert.True(controller.EvaluateContainerConnection(NetworkAddressClassifier.ApplianceChannelHostAddress,
                NetworkAddressClassifier.SinkholeAddress, 443, true, "slack.com").Allowed);

            Assert.Equal(75, await TryAcquireExclusiveWriterLeaseAsync(writerLock, token));
            using var restartedSupervisor = new ApplianceServiceSupervisor(gatewayPodman, release, version, runtime, sockets,
                NullLogger<ApplianceServiceSupervisor>.Instance, topology, certificates.GatewayDirectory,
                superviseObservability: true, superviseUpdateService: release.Deployment.Images.ContainsKey("updateservice"));
            Assert.True(await restartedSupervisor.StopCohortAsync(token));
            PodmanCommandResult running = await podman.RunAsync(
                ["ps", "--filter", "label=io.kautuka.appliance.service", "--format", "{{.Names}}"], 15, token);
            Assert.Equal(0, running.ExitCode);
            Assert.True(string.IsNullOrWhiteSpace(running.StdOut), running.StdOut);
            Assert.Equal(0, await TryAcquireExclusiveWriterLeaseAsync(writerLock, token));
            Assert.False(controller.EvaluateContainerConnection(NetworkAddressClassifier.ApplianceChannelHostAddress,
                NetworkAddressClassifier.SinkholeAddress, 443, true, "slack.com").Allowed);
        }
        finally
        {
            await podman.RunAsync(["rm", "--force", "--ignore", "--time", "0", "kautuka-appliance-webhost"], 20, CancellationToken.None);
            await podman.RunAsync(["rm", "--force", "--ignore", "--time", "0", "kautuka-appliance-gateway"], 20, CancellationToken.None);
            await podman.RunAsync(["rm", "--force", "--ignore", "--time", "0", "kautuka-appliance-channelhost", "kautuka-appliance-credentialshost"], 20, CancellationToken.None);
            await podman.RunAsync(["rm", "--force", "--ignore", "--time", "0", "kautuka-appliance-updateservice"], 20, CancellationToken.None);
            await podman.RunAsync(["rm", "--force", "--ignore", "--time", "0", "kautuka-appliance-observability"], 20, CancellationToken.None);
            await topology.StopAsync(CancellationToken.None);
            await podman.RunAsync(["pod", "rm", "--force", "--ignore", EgressTopologyManager.EgressPodName], 30, CancellationToken.None);
            await podman.RunAsync(["network", "rm", EgressTopologyManager.WorkloadNetworkName, EgressTopologyManager.OutsideNetworkName], 20, CancellationToken.None);
        }
    }

    private static async Task<int> TryAcquireExclusiveWriterLeaseAsync(string writerLock, CancellationToken token)
    {
        using Process flock = Process.Start(new ProcessStartInfo("flock")
        {
            UseShellExecute = false,
            ArgumentList = { "--exclusive", "--nonblock", "--conflict-exit-code", "75", writerLock, "true" },
        }) ?? throw new InvalidOperationException("Could not start flock.");
        await flock.WaitForExitAsync(token);
        return flock.ExitCode;
    }

    private static async Task WaitForCollectorAsync(PodmanCommandRunner podman, string container, CancellationToken token)
    {
        PodmanCommandResult pid = await podman.RunAsync(["inspect", "--format", "{{.State.Pid}}", container], 10, token);
        Assert.Equal(0, pid.ExitCode);
        for (int attempt = 0; attempt < 20; attempt++)
        {
            PodmanCommandResult health = await podman.RunAsync(["unshare", "nsenter", "-t", pid.StdOut.Trim(), "-n",
                "curl", "--noproxy", "*", "--max-time", "2", "--fail", "--silent", "http://127.0.0.1:5080/healthz"], 4, token);
            if (health.ExitCode == 0) return;
            await Task.Delay(TimeSpan.FromMilliseconds(250), token);
        }
        Assert.Fail("OpenObserve did not answer its local readiness probe.");
    }

    private static async Task CheckCollectorRelayAsync(PodmanCommandRunner podman, string container, CancellationToken token)
    {
        PodmanCommandResult pid = await podman.RunAsync(["inspect", "--format", "{{.State.Pid}}", container], 10, token);
        Assert.Equal(0, pid.ExitCode);

        byte[] body = "fixture-otlp"u8.ToArray();
        byte[] timestamp = new byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(timestamp, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000);
        byte[] log = [0x09, .. timestamp, 0x2a, (byte)(body.Length + 2), 0x0a, (byte)body.Length, .. body];
        // OTLP resource_logs -> scope_logs -> log_records, each with a short length prefix.
        using var payload = new MemoryStream([0x0a, (byte)(log.Length + 4), 0x12, (byte)(log.Length + 2), 0x12, (byte)log.Length, .. log]);
        PodmanCommandResult post = await podman.RunAsync(["unshare", "nsenter", "-t", pid.StdOut.Trim(), "-n", "curl",
            "--noproxy", "*", "--max-time", "5", "--silent", "--show-error", "-o", "/dev/null", "-w", "%{http_code}",
            "--header", "Content-Type: application/x-protobuf", "--data-binary", "@-",
            "http://10.247.0.2:15005/api/default/v1/logs"], 10, token, standardInput: payload);
        Assert.True(post.ExitCode == 0, post.StdErr);
        Assert.Equal("200", post.StdOut.Trim());
    }

    private static async Task WaitForServiceLogsAsync(PodmanCommandRunner podman, string collector, string authorization, CancellationToken token)
    {
        PodmanCommandResult pid = await podman.RunAsync(["inspect", "--format", "{{.State.Pid}}", collector], 10, token);
        Assert.Equal(0, pid.ExitCode);
        string[] services = ["kautuka-channelhost", "kautuka-credentialshost", "kautuka-gateway", "kautuka-webhost"];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int attempt = 0; attempt < 24; attempt++)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000;
            string query = JsonSerializer.Serialize(new
            {
                query = new { sql = "select distinct service_name from default", start_time = now - 120_000_000, end_time = now + 10_000_000, from = 0, size = 50 },
            });
            string escapedQuery = query.Replace("\"", "\\\"", StringComparison.Ordinal);
            string config = $"header = \"Authorization: Basic {authorization}\"\n"
                + $"data = \"{escapedQuery}\"\n";
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(config));
            PodmanCommandResult result = await podman.RunAsync(["unshare", "nsenter", "-t", pid.StdOut.Trim(), "-n", "curl",
                "--noproxy", "*", "--max-time", "2", "--silent", "--fail",
                "--header", "Content-Type: application/json", "--config", "-",
                "http://127.0.0.1:5080/api/default/_search?type=logs"], 4, token, standardInput: input);
            if (result.ExitCode == 0)
            {
                using JsonDocument response = JsonDocument.Parse(result.StdOut);
                foreach (JsonElement row in response.RootElement.GetProperty("hits").EnumerateArray())
                    if (row.TryGetProperty("service_name", out JsonElement name) && name.GetString() is { } value)
                        seen.Add(value);
                if (services.All(seen.Contains)) return;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(500), token);
        }
        Assert.Fail($"OpenObserve did not record service logs for {string.Join(", ", services.Where(name => !seen.Contains(name)))}.");
    }

    private static async Task<int> CheckPublishedWebHostAsync(ApplianceServiceSupervisor supervisor, PodmanCommandRunner podman,
        string images, CancellationToken token)
    {
        PodmanCommandResult load = await podman.RunAsync(["load", "--input", Path.Combine(images, "webhost.tar")], 60, token);
        Assert.True(load.ExitCode == 0, load.StdErr);
        string id = await supervisor.EnsureRunningAsync("webhost", token);
        Assert.Equal(id, await supervisor.EnsureRunningAsync("webhost", token));
        await CheckCollectorRelayAsync(podman, id, token);
        PodmanCommandResult port = await podman.RunAsync(["port", id, "20229/tcp"], 10, token);
        Assert.Equal(0, port.ExitCode);
        Assert.StartsWith("127.0.0.1:", port.StdOut, StringComparison.Ordinal);
        using var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
        using var client = new HttpClient(handler, disposeHandler: false)
        {
            BaseAddress = new Uri($"http://{port.StdOut.Trim()}", UriKind.Absolute),
            Timeout = TimeSpan.FromSeconds(3),
        };
        for (int attempt = 0; attempt < 40; attempt++)
        {
            try
            {
                using HttpResponseMessage response = await client.GetAsync(new Uri("/api/auth/setup/status", UriKind.Relative), token);
                if (response.IsSuccessStatusCode)
                {
                    using JsonDocument status = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
                    Assert.True(status.RootElement.GetProperty("needsSetup").GetBoolean());
                    using HttpResponseMessage page = await client.GetAsync(new Uri("/", UriKind.Relative), token);
                    Assert.True(page.IsSuccessStatusCode);
                    Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
                    return client.BaseAddress.Port;
                }
            }
            catch (HttpRequestException) when (attempt < 39) { }
            await Task.Delay(TimeSpan.FromMilliseconds(250), token);
        }
        throw new InvalidOperationException("WebHost did not forward the browser request to Gateway.");
    }
    private static JsonDocument ReadAllowlist(string root)
        => JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "infra-allowlist.json")));
    private static string ProvisionHook(string root, string state)
    {
        string manager = Path.Combine(root, "manager-install");
        string version = Path.Combine(manager, "versions", "v1");
        Directory.CreateDirectory(Path.Combine(version, "scripts"));
        File.WriteAllBytes(Path.Combine(version, "scripts", "kautuka-oci-hook"), [0x7f, 0x45, 0x4c, 0x46]);
        string current = Path.Combine(manager, "current");
        Directory.CreateSymbolicLink(current, version);
        string hooks = Path.Combine(state, ".config", "containers", "hooks.d");
        Directory.CreateDirectory(hooks);
        File.WriteAllText(Path.Combine(hooks, "kautuka_hook.json"), JsonSerializer.Serialize(new
        {
            version = "1.0.0",
            hook = new { path = Path.Combine(current, "scripts", "kautuka-oci-hook"), timeout = 45 },
            when = new { always = true },
            stages = new[] { "createRuntime" },
        }));
        return version;
    }
    private static ChannelSecurityMaterialDirectories ProvisionTrust(string runtime, string manager)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        var (server, ca) = LocalCaMtlsBootstrap.EnsureAndLoad(manager, "Manager",
            [new LocalMtlsClientCertificate(ManagerClientIdentities.ChannelHostCommonName, ManagerClientIdentities.ChannelHostCertificateFileName),
             new LocalMtlsClientCertificate(ManagerClientIdentities.GatewayCommonName, ManagerClientIdentities.GatewayCertificateFileName),
             new LocalMtlsClientCertificate(ManagerClientIdentities.UpdateServiceCommonName, ManagerClientIdentities.UpdateServiceCertificateFileName)]);
        server.Dispose();
        ca.Dispose();
        string security = Path.Combine(runtime, "security", "channel");
        var roots = new ChannelSecurityMaterialDirectories(
            Path.Combine(security, "gateway-private"), Path.Combine(security, "gateway-trust"),
            Path.Combine(security, "channel-private"), Path.Combine(security, "channel-trust"),
            Path.Combine(security, "offline-authority"));
        ChannelSecurityMaterialProvisioner.Provision(roots);
        foreach (string directory in new[] { roots.GatewayPrivateRoot, roots.GatewayTrustRoot, roots.ChannelPrivateRoot, roots.ChannelTrustRoot })
        {
            File.SetUnixFileMode(directory, PrivateDirectory);
            foreach (string file in Directory.EnumerateFiles(directory))
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        return roots;
    }
    private static string NormalizeFixtureCreateCommand(string json, string[] prefix, string fixtureHooks, string writerLock, string helperLock, string runtime)
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsArray();
        foreach (System.Text.Json.Nodes.JsonNode? container in root)
        {
            System.Text.Json.Nodes.JsonArray command = container!["Config"]!["CreateCommand"]!.AsArray();
            for (int i = 0; i < prefix.Length; i++)
            {
                Assert.Equal(prefix[i], command[1]!.GetValue<string>());
                command.RemoveAt(1);
            }
            for (int i = 0; i < command.Count; i++)
            {
                string value = command[i]!.GetValue<string>();
                if (value == fixtureHooks) command[i] = Path.Combine(runtime, ".config", "containers", "hooks.d");
                else if (value == "127.0.0.1::20229") command[i] = "127.0.0.1:20229:20229";
                else if (value == $"{writerLock}:/run/kautuka-db-writer.lock:ro")
                    command[i] = "/run/kautuka-db-writer.lock:/run/kautuka-db-writer.lock:ro";
                else if (value == $"{helperLock}:/run/kautuka-helper-run.lock:ro")
                    command[i] = "/run/kautuka-helper-run.lock:/run/kautuka-helper-run.lock:ro";
            }
        }
        return root.ToJsonString();
    }
    private static void AssertGatewayMounts(string json, string runtime)
    {
        using JsonDocument inspected = JsonDocument.Parse(json);
        string[] sources = inspected.RootElement[0].GetProperty("Mounts").EnumerateArray()
            .Select(mount => mount.GetProperty("Source").GetString()!).ToArray();
        Assert.Contains(Path.Combine(runtime, "manager", ".ca.cer"), sources);
        Assert.Contains(Path.Combine(runtime, "credentialsHost", "transport", ".ca.cer"), sources);
        Assert.DoesNotContain(Path.Combine(runtime, "manager"), sources);
        Assert.DoesNotContain(Path.Combine(runtime, "credentialsHost"), sources);
        Assert.DoesNotContain(Path.Combine(runtime, "security", "channel", "channel-private"), sources);
        Assert.DoesNotContain(Path.Combine(runtime, "security", "channel", "offline-authority"), sources);
    }
    private static void AssertChannelMounts(string json, ChannelSecurityMaterialDirectories roots)
    {
        using JsonDocument inspected = JsonDocument.Parse(json);
        var mounted = inspected.RootElement[0].GetProperty("Mounts").EnumerateArray()
            .Select(mount => (Source: mount.GetProperty("Source").GetString()!, ReadWrite: mount.GetProperty("RW").GetBoolean())).ToArray();
        Assert.Contains(mounted, mount => mount.Source == roots.ChannelPrivateRoot && !mount.ReadWrite);
        Assert.Contains(mounted, mount => mount.Source == roots.ChannelTrustRoot && !mount.ReadWrite);
        Assert.DoesNotContain(mounted, mount => mount.Source == roots.GatewayPrivateRoot || mount.Source == roots.AuthorityRoot);
    }
    private static ApplianceServiceSupervisor CreateSupervisor(PodmanCommandRunner podman, VerifiedApplianceRelease release, string root)
        => new(podman, release, root, root, root, NullLogger<ApplianceServiceSupervisor>.Instance);

    private static async Task WaitForReadinessAsync(string socket, string caPath, string clientPfxPath, CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < 40; attempt++)
        {
            if (await ApplianceServiceReadiness.CheckAsync(socket, caPath, clientPfxPath, cancellationToken))
                return;
            await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
        }
        Assert.Fail("Service did not answer the authenticated health probe.");
    }
}
