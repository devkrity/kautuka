using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Auth;
using Kautuka.Gateway.Domain.Stores;
using Kautuka.Hosting.Hosting;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kautuka.IntegrationTests;

public sealed partial class RemoteAdmissionTests
{
    [Theory]
    [InlineData("telegram", "agent", true, "{}", true)]
    [InlineData("telegram", "agent", false, "{\"bot_token\":\"example\"}", true)]
    [InlineData("telegram", "chat", true, "{}", false)]
    [InlineData("slack", "agent", true, "{}", false)]
    [InlineData("telegram", "agent", false, "{\"bot_token\":\"example\",\"channel_device_id\":\"other\"}", false)]
    public void RemoteBotChangesAreAgentOnly(string channel, string role, bool clear, string settings, bool expected)
    {
        var body = new JsonObject
        {
            ["attachmentRole"] = role,
            ["attachmentSubject"] = "assistant",
            ["clear"] = clear,
            ["settings"] = JsonNode.Parse(settings),
        };
        using var doc = System.Text.Json.JsonDocument.Parse(body.ToJsonString());
        Assert.Equal(expected, Kautuka.Gateway.Endpoints.Settings.GatewaySettingsEndpointMappings.IsAgentBotUpdate(channel, doc.RootElement));
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    public void NativeWindowsMobileListenerRequiresOptInAndLocalGateway(bool enabled, bool explicitAddress, bool expected)
    {
        if (!OperatingSystem.IsWindows() || !System.Net.Sockets.Socket.OSSupportsUnixDomainSockets) return;
        var builder = WebApplication.CreateBuilder();
        builder.Configuration[KautukaHostNetworkPolicy.TransportConfigurationKey] = "tcp";
        builder.Configuration["Kautuka:RemoteAccess:Enabled"] = enabled.ToString();
        builder.Configuration["Kautuka:Gateway:ListenAddress"] = explicitAddress ? "127.0.0.1" : null;
        GatewayAppBootstrap.ConfigureProductionServer(builder, IPAddress.Loopback);
        Assert.Equal(expected, builder.Services.Any(static service => service.ServiceType == typeof(RemoteDeviceStore)));
    }

    [Theory]
    [InlineData("GET", "/api/settings/agents/{agentId}/revisions", true)]
    [InlineData("GET", "/api/settings/agents/{agentId}/revisions/{revision}/diff", true)]
    [InlineData("PUT", "/api/settings/agents/{agentId}/revisions", false)]
    [InlineData("POST", "/api/settings/agents/{agentId}/revisions/{revision}/restore", false)]
    [InlineData("GET", "/api/skills", true)]
    [InlineData("GET", "/api/skills/{skillId}", false)]
    [InlineData("GET", "/api/remote/members", true)]
    [InlineData("GET", "/api/workflows", true)]
    [InlineData("GET", "/api/workflows/instances", true)]
    [InlineData("GET", "/api/workflows/{workflowId}", true)]
    [InlineData("GET", "/api/autopilot/schedules", true)]
    [InlineData("GET", "/api/memories/personal", true)]
    [InlineData("GET", "/api/memories/agents/{agentId}", true)]
    [InlineData("GET", "/api/memories/agents/{agentId}/preferences", true)]
    [InlineData("POST", "/api/workflows", true)]
    [InlineData("POST", "/api/workflows/{workflowId}/instances", true)]
    [InlineData("POST", "/api/autopilot/schedules", true)]
    [InlineData("POST", "/api/memories/agents/{agentId}/facts/{factId}/personal", true)]
    [InlineData("POST", "/api/settings/me/channels/{providerKey}/pairing", true)]
    [InlineData("POST", "/api/settings/me/channels/{providerKey}/test-message", true)]
    [InlineData("POST", "/api/settings/me/channels/{providerKey}/lifecycle", true)]
    [InlineData("POST", "/api/skills/import", true)]
    [InlineData("PUT", "/api/memories/agents/{agentId}/preferences", true)]
    [InlineData("PUT", "/api/sessions/{sessionId}/history-sharing", true)]
    [InlineData("PUT", "/api/memories/personal/{factId}", true)]
    [InlineData("PUT", "/api/settings/users/{userId}/import-permissions", true)]
    [InlineData("DELETE", "/api/memories/personal/{factId}", true)]
    [InlineData("POST", "/api/skills/{skillId}", false)]
    [InlineData("GET", "/api/settings/users", false)]
    [InlineData("PUT", "/api/settings/users/{userId}/role", false)]
    [InlineData("DELETE", "/api/memories/{factId}", false)]
    [InlineData("DELETE", "/api/workflows/{workflowId}", false)]
    [InlineData("GET", "/api/settings/me/channels", true)]
    [InlineData("PUT", "/api/settings/me/channels/{channelType}", true)]
    [InlineData("PUT", "/api/settings/users/{userId}/channels/{channelType}", false)]
    [InlineData("GET", "/api/connectors", true)]
    [InlineData("GET", "/api/settings/provider-types", true)]
    [InlineData("POST", "/api/credentials/connector-drafts", true)]
    [InlineData("POST", "/api/connectors/drafts/{draftId}/test", true)]
    [InlineData("POST", "/api/connectors/drafts/{draftId}/save", true)]
    [InlineData("DELETE", "/api/credentials/connector-drafts/{draftId}", true)]
    [InlineData("POST", "/api/connectors/test", true)]
    [InlineData("GET", "/api/narad/v1/agents/{agentId}/sessions/{sessionId}/queue", true)]
    [InlineData("POST", "/api/narad/v1/agents/{agentId}/sessions/{sessionId}/queue/remove", true)]
    [InlineData("GET", "/api/narad/v1/agents/{agentId}/sessions/{sessionId}/queue/remove", false)]
    [InlineData("POST", "/api/connectors/{serverId}", false)]
    [InlineData("POST", "/api/connectors/import/mcpb", false)]
    [InlineData("PUT", "/api/remote/pause", false)]
    [InlineData("GET", "/api/credentials/connector-drafts", false)]
    [InlineData("POST", "/api/settings/models/discover", true)]
    [InlineData("GET", "/api/settings/models/discover", false)]
    public void RemoteRoutesUseExplicitMethodAndTemplate(string method, string route, bool allowed)
        => Assert.Equal(allowed, RemoteAccess.Allowed(method, route));

    [Fact]
    public void RestartPreservesServerPinAndDeviceWithoutChangingGatewayRegistrySchema()
    {
        using var fixture = new Fixture();
        string pin;
        using (var first = new RemoteDeviceStore(fixture.Database, TimeProvider.System))
        {
            var (id, code) = Claim(first, "user-1", "member", "phone");
            Assert.True(first.Approve(id, "member", code));
            pin = first.ServerCertificate.GetCertHashString(HashAlgorithmName.SHA256);
        }
        fixture.Database.EnsureReady();
        using var restarted = new RemoteDeviceStore(fixture.Database, TimeProvider.System);
        Assert.Equal(pin, restarted.ServerCertificate.GetCertHashString(HashAlgorithmName.SHA256));
        Assert.Equal("member", restarted.Authorize("phone", out _));
    }

    [Fact]
    public void OnlyCurrentOwnerOrAdministratorCanPairAndPauseRevokesOpenAccess()
    {
        using var fixture = new Fixture();
        using var devices = new RemoteDeviceStore(fixture.Database, TimeProvider.System);
        Assert.Null(devices.Invite("member", "user-1", false));
        Assert.Null(devices.Invite("member", "member", true));
        Assert.Null(devices.Invite("user-1", "other-admin", true));
        Assert.Null(devices.Invite("user-1", "member", true, "unknown"));
        var (id, code) = Claim(devices, "user-1", "member", "key");
        Assert.Null(devices.Authorize("key", out _));
        Assert.False(devices.Approve(id, "other-admin", code));
        Assert.False(devices.Approve(id, "user-1", code));
        Assert.Null(devices.List("user-1", true)["devices"]![0]!["code"]);
        Assert.Equal(code, devices.List("member", false)["devices"]![0]!["code"]!.GetValue<string>());
        Assert.True(devices.Approve(id, "member", code));
        Assert.False(devices.Approve(id, "member", code));
        Assert.Equal("member", devices.Authorize("key", out var active));
        Assert.False(devices.Remove(id, "other-admin", false));
        devices.Pause(true);
        Assert.True(active.IsCancellationRequested);
        Assert.Null(devices.Invite("user-1", "member", true));
        Assert.Null(devices.Authorize("key", out _));
        devices.Pause(false);
        Assert.Equal("member", devices.Authorize("key", out var resumed));
        Assert.False(resumed.IsCancellationRequested);
        Assert.True(devices.Remove(id, "member", false));
        Assert.True(resumed.IsCancellationRequested);
        Assert.Null(devices.Authorize("key", out _));
    }

    [Fact]
    public void BrowserLogoutKeepsPairedPhonesAndAccountRevocationStillDisconnectsThem()
    {
        using var fixture = new Fixture();
        using var devices = new RemoteDeviceStore(fixture.Database, TimeProvider.System);
        var tokens = new GatewayTokenStore(fixture.Database, TimeProvider.System, devices);
        var phone = Claim(devices, "user-1", "member", "paired");
        Assert.True(devices.Approve(phone.Id, "member", phone.Code));
        Assert.Equal("member", devices.Authorize("paired", out var stream));
        string access = tokens.IssueAccessToken("member");
        string refresh = tokens.IssueRefreshToken("member");
        tokens.RevokeBrowserSessions("member");
        var reopened = new GatewayTokenStore(fixture.Database, TimeProvider.System, devices);
        Assert.False(reopened.TryResolveAccessToken(access, out _));
        Assert.False(reopened.TryResolveRefreshToken(refresh, out _));
        Assert.False(stream.IsCancellationRequested);
        Assert.Equal("member", devices.Authorize("paired", out _));
        string next = reopened.IssueAccessToken("member");
        Assert.True(reopened.TryResolveAccessToken(next, out _));
        reopened.RevokeUserSessions("member");
        Assert.False(reopened.TryResolveAccessToken(next, out _));
        Assert.True(stream.IsCancellationRequested);
        Assert.Null(devices.Authorize("paired", out _));
    }

    [Fact]
    public void GenerationChangesInvalidateEnrolmentsAndDisconnectSessions()
    {
        using var fixture = new Fixture();
        using var devices = new RemoteDeviceStore(fixture.Database, TimeProvider.System);
        var tokens = new GatewayTokenStore(fixture.Database, TimeProvider.System, devices);
        var pending = Claim(devices, "user-1", "member", "pending");
        tokens.RevokeUserSessions("user-1");
        Assert.False(devices.Approve(pending.Id, "member", pending.Code));
        var paired = Claim(devices, "user-1", "member", "paired");
        Assert.True(devices.Approve(paired.Id, "member", paired.Code));
        Assert.Equal("member", devices.Authorize("paired", out var revoked));
        tokens.RevokeUserSessions("member");
        Assert.True(revoked.IsCancellationRequested);
        Assert.Null(devices.Authorize("paired", out _));
        Assert.All(devices.List("member", false)["devices"]!.AsArray(), row =>
            Assert.Equal("revoked", row!["status"]!.GetValue<string>()));
    }

    [Theory]
    [InlineData("user-1")]
    [InlineData("member")]
    public void RevokedInvitationCannotReserveAPhoneCertificate(string revokedUser)
    {
        using var fixture = new Fixture();
        using var devices = new RemoteDeviceStore(fixture.Database, TimeProvider.System);
        var stale = devices.Invite("user-1", "member", true)!;
        var tokens = new GatewayTokenStore(fixture.Database, TimeProvider.System, devices);
        tokens.RevokeUserSessions(revokedUser);
        Assert.Null(devices.Claim(stale["id"]!.GetValue<string>(), stale["secret"]!.GetValue<string>(), "phone", "Android"));
        var fresh = Claim(devices, "user-1", "member", "phone");
        Assert.True(devices.Approve(fresh.Id, "member", fresh.Code));
    }

    [Fact]
    public void ApprovalRechecksTheConfirmingPhoneAtWriteTime()
    {
        using var fixture = new Fixture();
        using var devices = new RemoteDeviceStore(fixture.Database, TimeProvider.System);
        var old = Claim(devices, "user-1", "member", "old");
        var current = Claim(devices, "user-1", "member", "current");
        var admin = Claim(devices, "user-1", "user-1", "admin");
        var pending = Claim(devices, "user-1", "member", "pending");
        Assert.True(devices.Approve(old.Id, "member", old.Code));
        Assert.True(devices.Approve(current.Id, "member", current.Code));
        Assert.True(devices.Approve(admin.Id, "user-1", admin.Code));
        Assert.Equal("member", devices.Authorize("old", out _));
        Assert.True(devices.Remove(old.Id, "member", false));
        Assert.False(devices.Approve(pending.Id, "member", pending.Code, "old"));
        Assert.False(devices.Approve(pending.Id, "member", pending.Code, "admin"));
        Assert.False(devices.Approve(pending.Id, "member", pending.Code, "pending"));
        Assert.True(devices.Approve(pending.Id, "member", pending.Code, "current"));
    }

    [Fact]
    public void RePairingAnIssuerCannotReviveItsPendingInvitations()
    {
        using var fixture = new Fixture();
        using var devices = new RemoteDeviceStore(fixture.Database, TimeProvider.System);
        var owner = Claim(devices, "user-1", "user-1", "owner");
        Assert.True(devices.Approve(owner.Id, "user-1", owner.Code));
        JsonObject Invite() => devices.Invite("user-1", "member", true, "owner")!;
        string? Redeem(JsonObject invite, string key)
            => devices.Claim(invite["id"]!.GetValue<string>(), invite["secret"]!.GetValue<string>(), key, "Android");
        var active = Invite();
        Assert.True(devices.Approve(active["id"]!.GetValue<string>(), "member", Redeem(active, "active")!));
        var pending = Invite();
        string code = Assert.IsType<string>(Redeem(pending, "pending"));
        var unused = Invite();
        Assert.True(devices.Remove(owner.Id, "user-1", false));
        var replacement = Claim(devices, "user-1", "user-1", "owner");
        Assert.True(devices.Approve(replacement.Id, "user-1", replacement.Code));
        Assert.Null(Redeem(unused, "unused"));
        Assert.False(devices.Approve(pending["id"]!.GetValue<string>(), "member", code));
        Assert.NotNull(Redeem(Invite(), "pending"));
        Assert.Equal("member", devices.Authorize("active", out _));
    }

    private static (string Id, string Code) Claim(RemoteDeviceStore devices, string issuer, string user, string fingerprint)
    {
        JsonObject invitation = devices.Invite(issuer, user, true)!;
        string id = invitation["id"]!.GetValue<string>();
        string secret = invitation["secret"]!.GetValue<string>();
        string code = Assert.IsType<string>(devices.Claim(id, secret, fingerprint, "phone"));
        Assert.Null(devices.Claim(id, secret, "other-key", "another phone"));
        return (id, code);
    }

    [Fact]
    public async Task KestrelUnixSocketRequiresPairedCertificateAndRejectsSpoofedBrowserIdentity()
    {
        using var fixture = new Fixture();
        var socket = new KautukaEndpoint
        {
            Name = "test",
            Port = 443,
            Transport = KautukaTransport.UnixSocket,
            SocketPath = Path.Combine(fixture.Root, "r.sock"),
            BaseUri = new Uri("https://kautuka.internal"),
        };
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["Kautuka:RemoteAccess:Enabled"] = "true";
        builder.Services.AddSingleton(fixture.Database);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IGatewayUserStore, ThreadCommandTestSupport.ThreadCommandUserStore>();
        builder.Services.AddSingleton<IGatewayTokenStore, GatewayTokenStore>();
        builder.Services.AddSingleton<IGatewayAuthGuard, GatewayAuthGuard>();
        builder.Services.AddAuthentication(GatewayBearerAuthenticationHandler.AuthenticationSchemeName)
            .AddScheme<AuthenticationSchemeOptions, GatewayBearerAuthenticationHandler>(GatewayBearerAuthenticationHandler.AuthenticationSchemeName, _ => { });
        builder.Services.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
        RemoteAccess.Configure(builder, socket.SocketPath);
        await using var app = builder.Build();
        RemoteAccess.Map(app);
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/api/internal/example", () => "internal").AllowAnonymous();
        app.MapGet("/api/auth/me", (HttpContext ctx, IGatewayAuthGuard guard) =>
            guard.TryAuthorize(ctx, out var user) && user is not null && ctx.User.Identity?.Name == user.Username
            && !ctx.Request.Headers.ContainsKey("Authorization") && !ctx.Request.Headers.ContainsKey("Cookie")
            && !ctx.Request.Headers.ContainsKey("X-Forwarded-For") ? Results.Text(user.Id) : Results.Unauthorized());
        CancellationToken ct = TestContext.Current.CancellationToken;
        await app.StartAsync(ct);
        var devices = app.Services.GetRequiredService<RemoteDeviceStore>();
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var csr = new CertificateRequest("CN=phone", key, HashAlgorithmName.SHA256);
        using var generated = csr.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        byte[] pfx = generated.Export(X509ContentType.Pfx);
        using var phone = X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.DefaultKeySet);
        CryptographicOperations.ZeroMemory(pfx);
        using var client = new HttpClient(new SocketsHttpHandler
        {
            ConnectCallback = KautukaHostNetworkPolicy.CreateConnectCallback(socket),
            UseProxy = false,
            SslOptions = new SslClientAuthenticationOptions
            {
                ClientCertificates = new X509CertificateCollection { phone },
                RemoteCertificateValidationCallback = (_, cert, _, _) => devices.ServerCertificate.Equals(cert),
            },
        })
        { BaseAddress = socket.BaseUri };
        client.DefaultRequestHeaders.Add("Authorization", "Bearer " + app.Services.GetRequiredService<IGatewayTokenStore>().IssueAccessToken("user-1"));
        client.DefaultRequestHeaders.Add("Cookie", "session=ignored");
        client.DefaultRequestHeaders.Add("X-Forwarded-For", "127.0.0.1");
        var who = new Uri(socket.BaseUri, "/api/auth/me");
        var pairing = new Uri(socket.BaseUri, "/api/remote/claim");
        using var rejected = await client.GetAsync(who, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        var invitation = devices.Invite("user-1", "user-1", false)!;
        string payload = invitation.ToJsonString();
        using var claim = await client.PostAsync(pairing, new StringContent(payload, Encoding.UTF8, "application/json"), ct);
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        string code = JsonNode.Parse(await claim.Content.ReadAsStringAsync(ct))!["code"]!.GetValue<string>();
        string id = invitation["id"]!.GetValue<string>();
        Assert.True(devices.Approve(id, "user-1", code));
        Assert.Equal("user-1", await client.GetStringAsync(who, ct));
        using var autoRequest = new StringContent("""{"managed":true}""", Encoding.UTF8, "application/json");
        using var automatic = await client.PostAsync(new Uri(socket.BaseUri, "/api/remote/invitations"), autoRequest, ct);
        Assert.Equal(HttpStatusCode.Forbidden, automatic.StatusCode);
        using var denied = await client.GetAsync(new Uri(socket.BaseUri, "/api/internal/example"), ct);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        for (int attempt = 2; attempt <= 11; attempt++)
        {
            using var replay = await client.PostAsync(pairing, new StringContent(payload, Encoding.UTF8, "application/json"), ct);
            Assert.Equal(attempt == 11 ? HttpStatusCode.TooManyRequests : HttpStatusCode.Conflict, replay.StatusCode);
        }
        Assert.True(devices.Remove(id, "user-1", false));
        using var revoked = await client.GetAsync(who, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
        await app.StopAsync(ct);
    }

    internal sealed class Fixture : IDisposable
    {
        internal string Root { get; } = Directory.CreateTempSubdirectory("ra").FullName;
        internal KautukaDatabase Database { get; }

        internal Fixture()
        {
            Database = new KautukaDatabase(new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["Kautuka:ContainerStateRoot"] = Root }).Build());
            Database.EnsureReady();
            using var db = new SqliteConnection(Database.ConnectionString);
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                INSERT INTO runtime_users(username,user_id,role,created_at,updated_at)
                VALUES ('user-1','user-1','admin','',''),('member','member','user','',''),('other-admin','other-admin','admin','','');
                """;
            cmd.ExecuteNonQuery();
        }

        public void Dispose()
        {
            SqliteTestPoolCleanup.ClearPoolsUnderDirectory(Root);
            Directory.Delete(Root, recursive: true);
        }
    }
}
