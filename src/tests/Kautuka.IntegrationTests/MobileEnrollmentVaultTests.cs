using System.Text.Json;

using Grpc.Core;

using Kautuka.CredentialsHost.Database;
using Kautuka.CredentialsHost.Grpc;
using Kautuka.CredentialsHost.Hosting;
using Kautuka.CredentialsHost.Security;
using Kautuka.Gateway.Infrastructure.Credentials;
using Kautuka.Protos;

using Microsoft.Extensions.Logging.Abstractions;

namespace Kautuka.IntegrationTests;

public sealed class MobileEnrollmentVaultTests
{
    [Fact]
    public async Task GrantSurvivesReopenButCannotBeResolvedByRuntimeAndIsRemovedOnDisconnect()
    {
        var ct = TestContext.Current.CancellationToken;
        string root = Path.Combine(Path.GetTempPath(), "kautuka-enrollment", Guid.NewGuid().ToString("N"));
        try
        {
            var database = new CredentialsDatabase(root);
            CredentialsSchemaInitializer.EnsureReady(database);
            using (var ring = new CredentialKeyRing(root))
            {
                var resolver = Open(database, ring, out var repository);
                var vault = new MobileEnrollmentVault(resolver);
                Assert.False(await vault.IsConfiguredAsync(ct));
                Assert.Null(await vault.ReadAsync(ct));
                await vault.SaveAsync("", "test-client", "first-synthetic-secret", ct, "owner", new string('b', 64));
                Assert.True(await vault.IsConfiguredAsync(ct));
                string key = Assert.Single(await resolver.ListSystemKeysAsync(ct));
                Assert.StartsWith("kautuka.internal.", key, StringComparison.Ordinal);
                var stored = await repository.GetSystemAsync(key, ct);
                Assert.True(stored.HasValue);
                Assert.DoesNotContain("first-synthetic-secret", stored.Value.EncryptedValue, StringComparison.Ordinal);
                Assert.Empty(await resolver.GetResolvedAsync("owner", [key], includeSystemScope: true, includeHeldSecrets: true, ct));
            }

            using var reopened = new CredentialKeyRing(root);
            var restarted = Open(new CredentialsDatabase(root), reopened, out _);
            var current = new MobileEnrollmentVault(restarted);
            using var original = JsonDocument.Parse(Assert.IsType<string>(await current.ReadAsync(ct)));
            Assert.Equal("", original.RootElement.GetProperty("peer").GetString());
            Assert.Equal("owner", original.RootElement.GetProperty("ownerId").GetString());
            Assert.Equal(new string('b', 64), original.RootElement.GetProperty("serverMarker").GetString());
            Assert.Equal("first-synthetic-secret", original.RootElement.GetProperty("clientSecret").GetString());
            await current.SaveAsync("100.64.0.4", "next-client", "next-synthetic-secret", ct, "owner", nodeId: "serverNode");
            string rotated = Assert.IsType<string>(await current.ReadAsync(ct));
            Assert.DoesNotContain("first-synthetic-secret", rotated, StringComparison.Ordinal);
            using var updated = JsonDocument.Parse(rotated);
            Assert.Equal("100.64.0.4", updated.RootElement.GetProperty("peer").GetString());
            Assert.Equal("serverNode", updated.RootElement.GetProperty("nodeId").GetString());
            Assert.Equal("next-client", updated.RootElement.GetProperty("clientId").GetString());
            Assert.Equal("", updated.RootElement.GetProperty("serverMarker").GetString());
            Assert.Equal("next-synthetic-secret", updated.RootElement.GetProperty("clientSecret").GetString());
            await current.DeleteAsync(ct);
            await current.DeleteAsync(ct);
            Assert.False(await current.IsConfiguredAsync(ct));
            Assert.Null(await current.ReadAsync(ct));
        }
        finally
        {
            SqliteTestPoolCleanup.ClearPoolsUnderDirectory(root);
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task InvalidOrCorruptGrantsFailClosedWithoutDisclosingCredentials()
    {
        var ct = TestContext.Current.CancellationToken;
        var resolver = new CredentialResolverService(new Lazy<CredentialsService.CredentialsServiceClient>(new FakeCredentialsServiceClient()));
        var vault = new MobileEnrollmentVault(resolver);
        await Assert.ThrowsAsync<ArgumentException>(() => vault.SaveAsync("127.0.0.1", "id", "synthetic", ct));
        await Assert.ThrowsAsync<ArgumentException>(() => vault.SaveAsync("100.128.0.1", "id", "synthetic", ct));
        await Assert.ThrowsAsync<ArgumentException>(() => vault.SaveAsync("", "id", "bad\nsecret", ct));
        await Assert.ThrowsAsync<ArgumentException>(() => vault.SaveAsync("", "id", "synthetic", ct, "", new string('A', 64)));
        await Assert.ThrowsAsync<ArgumentException>(() => vault.SaveAsync("", "id", "synthetic", ct, "", new string('a', 63)));
        await Assert.ThrowsAsync<ArgumentException>(() => vault.SaveAsync("", "id", "synthetic", ct, "", new string('g', 64)));
        Assert.False(await vault.IsConfiguredAsync(ct));
        await vault.SaveAsync("", "id", "synthetic", ct);
        string key = Assert.Single(await resolver.ListSystemKeysAsync(ct));
        string tampered = Assert.IsType<string>(await vault.ReadAsync(ct))
            .Replace("\"serverMarker\":\"\"", "\"serverMarker\":\"synthetic\"", StringComparison.Ordinal);
        await resolver.SetSystemAsync(new Dictionary<string, string>(StringComparer.Ordinal) { [key] = tampered }, ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => vault.ReadAsync(ct));
        await resolver.SetSystemAsync(new Dictionary<string, string>(StringComparer.Ordinal) { [key] = "{synthetic" }, ct);
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => vault.ReadAsync(ct));
        Assert.DoesNotContain("synthetic", failure.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task VaultOutageDoesNotReportAnAbsentGrant()
    {
        var ct = TestContext.Current.CancellationToken;
        var client = new Lazy<CredentialsService.CredentialsServiceClient>(
            static () => throw new InvalidOperationException("Fixture unavailable."));
        var vault = new MobileEnrollmentVault(new CredentialResolverService(client));
        Assert.Equal(StatusCode.Unavailable, (await Assert.ThrowsAsync<RpcException>(() => vault.ReadAsync(ct))).StatusCode);
        Assert.Equal(StatusCode.Unavailable, (await Assert.ThrowsAsync<RpcException>(() => vault.IsConfiguredAsync(ct))).StatusCode);
        await Assert.ThrowsAsync<RpcException>(() => vault.SaveAsync("", "id", "synthetic", ct));
        await Assert.ThrowsAsync<RpcException>(() => vault.DeleteAsync(ct));
    }

    private static CredentialResolverService Open(CredentialsDatabase database, CredentialKeyRing ring, out CredentialRepository repository)
    {
        var vault = new CredentialsVaultService(ring);
        var audit = new CredentialAuditStore(database);
        repository = new CredentialRepository(database, vault, audit);
        var service = new CredentialsGrpcService(database, repository, vault, audit,
            new CredentialClientIdentityState("test", DateTimeOffset.UtcNow.AddDays(1)), NullLogger<CredentialsGrpcService>.Instance);
        return new CredentialResolverService(new Lazy<CredentialsService.CredentialsServiceClient>(new InProcessClient(service)));
    }

    // Exercise the actual CredentialsHost authorization, encryption, repository and audit layers.
    private sealed class InProcessClient(CredentialsGrpcService service) : CredentialsService.CredentialsServiceClient
    {
        public override AsyncUnaryCall<CredentialKeyListResponse> ListSystemCredentialKeysAsync(ListSystemCredentialKeysRequest request, CallOptions options)
            => Wrap(service.ListSystemCredentialKeys(request, new CredentialSecurityBoundaryTests.TestCallContext()));
        public override AsyncUnaryCall<SetCredentialsResponse> SetSystemCredentialsAsync(SetSystemCredentialsRequest request, CallOptions options)
            => Wrap(service.SetSystemCredentials(request, new CredentialSecurityBoundaryTests.TestCallContext()));
        public override AsyncUnaryCall<CredentialMapResponse> GetSystemCredentialAsync(GetSystemCredentialRequest request, CallOptions options)
            => Wrap(service.GetSystemCredential(request, new CredentialSecurityBoundaryTests.TestCallContext()));
        public override AsyncUnaryCall<CredentialMapResponse> GetResolvedCredentialsAsync(GetResolvedCredentialsRequest request, CallOptions options)
            => Wrap(service.GetResolvedCredentials(request, new CredentialSecurityBoundaryTests.TestCallContext()));
        public override AsyncUnaryCall<DeleteCredentialResponse> DeleteSystemCredentialAsync(DeleteSystemCredentialRequest request, CallOptions options)
            => Wrap(service.DeleteSystemCredential(request, new CredentialSecurityBoundaryTests.TestCallContext()));

        private static AsyncUnaryCall<T> Wrap<T>(Task<T> task) where T : class
            => new(task, Task.FromResult(new Metadata()), static () => Status.DefaultSuccess, static () => new Metadata(), static () => { });
    }
}
