using System.Net;

using Kautuka.Gateway.Infrastructure.Credentials;
using Kautuka.Protos;

using Microsoft.Extensions.DependencyInjection;

namespace Kautuka.IntegrationTests;

public sealed partial class AuthEndpointActivationTests
{
    [Fact]
    public async Task MobileEnrollmentVaultIsHiddenAndImmutableThroughGenericSystemCredentialsEvenForAdmins()
    {
        const string Path = "/api/credentials/system";
        var ct = TestContext.Current.CancellationToken;
        var resolver = new CredentialResolverService(new Lazy<CredentialsService.CredentialsServiceClient>(new FakeCredentialsServiceClient()));
        await using var fixture = await AuthApiFixture.CreateAsync(null, null, null, services => services.AddSingleton(resolver));
        string admin = await fixture.LoginAsBootstrapAdminAsync();
        var vault = new MobileEnrollmentVault(resolver);
        await vault.SaveAsync("", "fixture-client", "fixture-private-value", ct);
        string key = Assert.Single(await resolver.ListSystemKeysAsync(ct));
        string? original = await vault.ReadAsync(ct);
        Assert.NotNull(original);

        using var list = await fixture.SendAuthenticatedAsync(HttpMethod.Get, Path, admin);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        string body = await list.Content.ReadAsStringAsync(ct);
        Assert.DoesNotContain(key, body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("fixture-private-value", body, StringComparison.Ordinal);
        using var change = await fixture.SendAuthenticatedAsync(HttpMethod.Put, Path, admin,
            new { entries = new Dictionary<string, string>(StringComparer.Ordinal) { [key] = "replacement" } });
        Assert.Equal(HttpStatusCode.BadRequest, change.StatusCode);
        using var delete = await fixture.SendAuthenticatedAsync(HttpMethod.Delete, Path + "/" + key, admin);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        Assert.Equal(original, await vault.ReadAsync(ct));
    }
}
