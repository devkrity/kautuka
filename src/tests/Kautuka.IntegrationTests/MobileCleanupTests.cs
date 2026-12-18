using System.Net;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Auth;
using Kautuka.Gateway.Domain.Stores;

using Microsoft.Data.Sqlite;

namespace Kautuka.IntegrationTests;

public sealed class MobileCleanupTests
{
    private static readonly string Marker = new('a', 64);
    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("generation")]
    [InlineData("disabled")]
    [InlineData("removed")]
    [InlineData("cancelled-while-issuing")]
    public void PendingWorkSurvivesRestartAndExcludesActiveDevices(string reason)
    {
        using var fixture = new RemoteAdmissionTests.Fixture();
        var clock = new Clock();
        using (var store = new RemoteDeviceStore(fixture.Database, clock))
        {
            var invite = store.Invite("user-1", "member", false)!;
            string id = invite["id"]!.GetValue<string>();
            Assert.False(store.AttachAuthKey(id, "../device", Marker));
            Assert.False(store.AttachAuthKey(id, "k123", "predictable"));
            if (reason == "cancelled-while-issuing") Assert.True(store.Remove(id, "member", false));
            Assert.True(store.AttachAuthKey(id, "k123", Marker));
            if (reason == "expired") clock.Now = clock.Now.AddMinutes(6);
            else if (reason != "cancelled-while-issuing")
            {
                string code = Assert.IsType<string>(store.Claim(id, invite["secret"]!.GetValue<string>(), "phone", "Android"));
                Assert.True(store.Approve(id, "member", code));
                clock.Now = clock.Now.AddDays(2);
                store.Pause(true);
                Assert.Empty(store.PendingCleanup());
                store.Pause(false);
                switch (reason)
                {
                    case "removed":
                        Assert.True(store.Remove(id, "member", false));
                        break;
                    case "generation":
                        new GatewayTokenStore(fixture.Database, clock, store).RevokeUserSessions("member");
                        break;
                    case "disabled":
                        using (var db = new SqliteConnection(fixture.Database.ConnectionString))
                        {
                            db.Open();
                            using var cmd = db.CreateCommand();
                            cmd.CommandText = "UPDATE runtime_users SET is_active=0 WHERE user_id='member'";
                            cmd.ExecuteNonQuery();
                        }
                        break;
                }
            }
            Assert.DoesNotContain(Marker, store.List("user-1", true).ToJsonString(), StringComparison.Ordinal);
        }
        using var restarted = new RemoteDeviceStore(fixture.Database, clock);
        Assert.Equal(new RemoteCleanup("k123", Marker, null), Assert.Single(restarted.PendingCleanup()));
    }

    [Theory]
    [InlineData("match", true)]
    [InlineData("key-failed", false)]
    public async Task BasicGrantOnlyRevokesIssuedKey(string scenario, bool complete)
    {
        using var fixture = new RemoteAdmissionTests.Fixture();
        using var store = new RemoteDeviceStore(fixture.Database, TimeProvider.System);
        Assert.True(store.AttachAuthKey("removed", "k123", Marker));
        using var handler = new ControlPlane(scenario);
        using var http = new HttpClient(handler);
        await MobileCleanupService.ProcessAsync(http, store, store.PendingCleanup(), true, TestContext.Current.CancellationToken);
        Assert.True(handler.KeyAttempted);
        Assert.False(handler.InventoryAttempted);
        Assert.False(handler.DeviceAttempted);
        Assert.Equal(complete, store.PendingCleanup().Count == 0);
    }

    [Theory]
    [InlineData("match")]
    [InlineData("duplicate")]
    [InlineData("external")]
    [InlineData("retagged")]
    [InlineData("changed")]
    [InlineData("missing")]
    [InlineData("unreadable")]
    [InlineData("delete-failed")]
    [InlineData("key-failed")]
    public async Task OnlyUniqueRevalidatedManagedPhoneIsDeleted(string scenario)
    {
        using var fixture = new RemoteAdmissionTests.Fixture();
        var clock = new Clock();
        using var store = new RemoteDeviceStore(fixture.Database, clock);
        Assert.True(store.AttachAuthKey("removed", "k123", Marker));
        using var handler = new ControlPlane(scenario);
        using var http = new HttpClient(handler);
        async Task SweepAsync() => await MobileCleanupService.ProcessAsync(http, store, store.PendingCleanup(), false, TestContext.Current.CancellationToken);
        if (scenario == "unreadable") await Assert.ThrowsAsync<HttpRequestException>(SweepAsync);
        else await SweepAsync();
        Assert.True(handler.KeyAttempted);
        Assert.Equal(scenario is "match" or "delete-failed", handler.DeviceAttempted);
        if (scenario == "match") Assert.Empty(store.PendingCleanup());
        else
        {
            var item = Assert.Single(store.PendingCleanup());
            Assert.Equal(scenario == "missing", item.AbsentSince.HasValue);
            if (scenario == "missing")
            {
                clock.Now = clock.Now.AddMinutes(6);
                await SweepAsync();
                Assert.Empty(store.PendingCleanup());
                Assert.False(handler.DeviceAttempted);
            }
            if (scenario is "unreadable" or "delete-failed" or "key-failed")
            {
                using var retry = new ControlPlane("match");
                using var recovered = new HttpClient(retry);
                await MobileCleanupService.ProcessAsync(recovered, store, store.PendingCleanup(), false, TestContext.Current.CancellationToken);
                Assert.True(retry.DeviceAttempted);
                Assert.Empty(store.PendingCleanup());
            }
        }
    }

    private sealed class ControlPlane(string scenario) : HttpMessageHandler
    {
        internal bool KeyAttempted { get; private set; }
        internal bool InventoryAttempted { get; private set; }
        internal bool DeviceAttempted { get; private set; }
        private int attributes;

        private static JsonObject Node(string id, bool external = false, bool retagged = false) => new()
        {
            ["nodeId"] = id,
            ["isExternal"] = external,
            ["tags"] = new JsonArray(JsonValue.Create(retagged ? "tag:kautuka-remotehost" : "tag:kautuka-mobile")),
        };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("api.tailscale.com", request.RequestUri!.Host);
            Assert.Equal("https", request.RequestUri.Scheme);
            var path = request.RequestUri.AbsolutePath;
            if (request.Method == HttpMethod.Delete)
            {
                if (path == "/api/v2/tailnet/-/keys/k123")
                {
                    KeyAttempted = true;
                    return Reply(scenario == "key-failed" ? HttpStatusCode.Forbidden : HttpStatusCode.NotFound);
                }
                Assert.Equal("/api/v2/device/n1", path);
                Assert.True(KeyAttempted);
                Assert.True(attributes >= 2);
                DeviceAttempted = true;
                return Reply(scenario == "delete-failed" ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK);
            }
            Assert.Equal(HttpMethod.Get, request.Method);
            InventoryAttempted = true;
            Assert.True(KeyAttempted);
            if (path == "/api/v2/tailnet/-/devices")
                return Reply(HttpStatusCode.OK, new JsonObject { ["devices"] = new JsonArray(Node("n1"), Node("n2")) });
            if (path == "/api/v2/device/n1")
                return Reply(HttpStatusCode.OK, Node("n1", scenario == "external", scenario == "retagged"));
            Assert.True(path is "/api/v2/device/n1/attributes" or "/api/v2/device/n2/attributes");
            if (scenario == "unreadable" && path == "/api/v2/device/n2/attributes") return Reply(HttpStatusCode.Forbidden);
            bool matches = path == "/api/v2/device/n1/attributes"
                ? scenario != "missing" && !(++attributes > 1 && scenario == "changed")
                : scenario == "duplicate";
            return Reply(HttpStatusCode.OK, new JsonObject
            {
                ["attributes"] = new JsonObject { ["custom:kautuka-pairing"] = matches ? Marker : new string('b', 64) },
            });
        }

        private static Task<HttpResponseMessage> Reply(HttpStatusCode status, JsonNode? body = null)
            => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body?.ToJsonString() ?? "") });
    }
}
