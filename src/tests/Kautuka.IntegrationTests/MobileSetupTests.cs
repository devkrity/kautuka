using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;

namespace Kautuka.IntegrationTests;

public sealed class MobileSetupTests
{
    private const string Token = "tskey-api-review-temporary";
    private static readonly byte[] Proof = new byte[32];

    [Theory]
    [InlineData("default", "new")]
    [InlineData("existing", "shared")]
    [InlineData("keys", "shared")]
    [InlineData("custom", "shared")]
    [InlineData("compatible", "compatible")]
    public async Task ReviewNeverWritesOrExposesCredentials(string scenario, string expected)
    {
        using var handler = new ControlPlane(scenario);
        using var client = new HttpClient(handler);
        var ct = TestContext.Current.CancellationToken;
        var review = await MobileSetup.ReviewAsync(client, Token, "owner", Proof, ct);
        Assert.Equal(expected, review["state"]!.GetValue<string>());
        Assert.DoesNotContain(Token, review.ToJsonString(), StringComparison.Ordinal);
        var other = await MobileSetup.ReviewAsync(client, Token, "other", Proof, ct);
        Assert.NotEqual(review["revision"]!.GetValue<string>(), other["revision"]!.GetValue<string>());
        Assert.Equal(0, handler.Writes);
    }

    [Fact]
    public async Task OnlyValidatedDefaultPolicyCanBeChanged()
    {
        using var handler = new ControlPlane("default");
        using var client = new HttpClient(handler);
        await MobileSetup.ApplyPolicyAsync(client, Token, TestContext.Current.CancellationToken);
        Assert.Equal(1, handler.Writes);
    }

    [Theory]
    [InlineData("validation", 0)]
    [InlineData("concurrent", 1)]
    public async Task RejectsValidationWarningsAndConcurrentPolicyEdits(string scenario, int attempts)
    {
        using var handler = new ControlPlane(scenario);
        using var client = new HttpClient(handler);
        await Assert.ThrowsAnyAsync<Exception>(() => MobileSetup.ApplyPolicyAsync(client, Token, TestContext.Current.CancellationToken));
        Assert.Equal(attempts, handler.Writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SeparateBasicAndCleanupCredentials(bool cleanup)
    {
        using var handler = new ControlPlane("default");
        using var client = new HttpClient(handler);
        var ct = TestContext.Current.CancellationToken;
        var grant = await MobileSetup.CreateClientAsync(client, Token, cleanup, ct);
        Assert.Equal("mobile", grant.Id);
        Assert.Equal(cleanup, handler.CanDeleteDevices);
        string marker = cleanup ? new string('c', 64) : string.Empty;
        var server = await MobileSetup.CreateServerKeyAsync(client, Token, marker, ct);
        Assert.Equal("server", server.Id);
        Assert.Equal(cleanup, handler.ServerMarked);
        Assert.Equal("100.70.2.4", await MobileSetup.DiscoverAsync(client, Token, marker, ct));
        Assert.Null(await MobileSetup.DiscoverAsync(client, Token, new string('a', 64), ct));
    }

    [Fact]
    public async Task RevocationAcceptsNonJsonSuccessAndRejectsDeniedRequests()
    {
        using var handler = new ControlPlane("plain");
        using var client = new HttpClient(handler);
        Assert.True(await MobileSetup.RevokeAsync(client, Token, "mobile"));
        Assert.False(await MobileSetup.RevokeAsync(client, Token, "denied"));
        Assert.False(await MobileSetup.RevokeAsync(client, Token, "../unsafe"));
    }

    [Fact]
    public async Task ExcessAuthorityIsRevoked()
    {
        using var handler = new ControlPlane("broad");
        using var client = new HttpClient(handler);
        await Assert.ThrowsAsync<InvalidOperationException>(() => MobileSetup.CreateClientAsync(client, Token, false, TestContext.Current.CancellationToken));
        Assert.True(handler.Revoked);
    }

    [Theory]
    [InlineData("repair", "server", "100.70.2.4", false, "rotate")]
    [InlineData("repair", "other", "100.70.2.4", false, null)]
    [InlineData("repair", "server", "100.70.2.5", false, null)]
    [InlineData("repair", "", "100.70.2.4", true, "migrate")]
    [InlineData("custom", "", "100.70.2.4", true, null)]
    [InlineData("retry", "", "", false, "retry")]
    [InlineData("retry", "", "100.70.2.4", false, null)]
    [InlineData("compatible", "", "", false, null)]
    [InlineData("repair", "server", "100.70.2.4", true, null)]
    public async Task RecoveryRequiresOriginalInstallation(string scenario, string node, string peer, bool legacy, string? expected)
    {
        using var handler = new ControlPlane(scenario);
        using var http = new HttpClient(handler);
        var saved = new JsonObject { ["clientId"] = "mobile", ["peer"] = peer, ["nodeId"] = node };
        var plan = await MobileSetup.InspectRepairAsync(http, Token, "owner", saved, Proof, legacy, TestContext.Current.CancellationToken);
        Assert.Equal(expected, plan?.State);
        Assert.Equal(0, handler.Writes);
        if (plan is null) return;
        var other = await MobileSetup.InspectRepairAsync(http, Token, "other", saved, Proof, legacy, TestContext.Current.CancellationToken);
        Assert.NotEqual(plan.Revision, other!.Revision);
        Assert.DoesNotContain(Token, plan.Revision, StringComparison.Ordinal);
    }

    private sealed class ControlPlane(string scenario) : HttpMessageHandler
    {
        public int Writes { get; private set; }
        public bool CanDeleteDevices { get; private set; }
        public bool ServerMarked { get; private set; }
        public bool Revoked { get; private set; }
        private bool registered;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("api.tailscale.com", request.RequestUri!.Host);
            Assert.Equal("https", request.RequestUri.Scheme);
            Assert.Equal("Bearer " + Token, request.Headers.Authorization!.ToString());
            string path = request.RequestUri.PathAndQuery;
            string body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            switch (path)
            {
                case "/api/v2/tailnet/-/acl/validate":
                    Assert.Equal(MobileSetup.Policy, body);
                    return Reply(scenario == "validation" ? """{"message":"test failed"}""" : "{}");
                case "/api/v2/tailnet/-/acl" when request.Method == HttpMethod.Post:
                    Writes++;
                    Assert.Equal("\"ts-default\"", Assert.Single(request.Headers.IfMatch).Tag);
                    Assert.Equal(MobileSetup.Policy, body);
                    return scenario == "concurrent" ? new HttpResponseMessage(HttpStatusCode.PreconditionFailed) : Reply("{}");
                case "/api/v2/tailnet/-/acl":
                    var response = Reply(scenario is "compatible" or "repair" or "retry" || Writes != 0 ? MobileSetup.Policy :
                        scenario == "custom" ? """{"acls":[]}""" : """{"grants":[{"src":["*"],"dst":["*"],"ip":["*"]}]}""");
                    response.Headers.ETag = new EntityTagHeaderValue("\"revision\"");
                    return response;
                case "/api/v2/tailnet/-/keys?all=true":
                    if (scenario is "repair" or "retry") return Reply("""{"keys":[{"keyType":"client","id":"mobile","tags":["tag:kautuka-mobile"]}]}""");
                    return Reply(scenario == "keys" ? """{"keys":[{},{}]}""" : """{"keys":[{"id":"review","keyType":"api"}]}""");
                case "/api/v2/tailnet/-/devices":
                    return Reply(registered || scenario is "existing" or "repair" ?
                        """{"devices":[{"nodeId":"server","connectedToControl":true,"authorized":true,"isExternal":false,"tags":["tag:kautuka-remotehost"],"addresses":["100.70.2.4"]}]}""" :
                        """{"devices":[]}""");
                case "/api/v2/device/server/attributes":
                    return Reply(new JsonObject { ["attributes"] = new JsonObject { ["custom:kautuka-server"] = new string('c', 64) } }.ToJsonString());
                case "/api/v2/tailnet/-/keys/denied":
                    return new HttpResponseMessage(HttpStatusCode.Forbidden);
                case "/api/v2/tailnet/-/keys/mobile":
                    Assert.Equal(HttpMethod.Delete, request.Method);
                    Revoked = true;
                    return Reply(scenario == "plain" ? "OK" : "{}");
                case "/api/v2/tailnet/-/keys":
                    Writes++;
                    var data = JsonNode.Parse(body)!.AsObject();
                    if (data["keyType"]?.GetValue<string>() == "client")
                    {
                        CanDeleteDevices = body.Contains("\"devices:core\"", StringComparison.Ordinal);
                        data["id"] = "mobile";
                        data["key"] = "tskey-client-mobile-fixture";
                        if (scenario == "broad") data["scopes"] = new JsonArray("all");
                    }
                    else
                    {
                        ServerMarked = body.Contains("custom:kautuka-server", StringComparison.Ordinal);
                        registered = true;
                        data["id"] = "server";
                        data["key"] = "tskey-auth-server-fixture";
                        data["expires"] = DateTimeOffset.UtcNow.AddMinutes(10);
                    }
                    return Reply(data.ToJsonString());
                default: throw new InvalidOperationException("Unexpected API request.");
            }
        }

        private static HttpResponseMessage Reply(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text) };
    }
}
