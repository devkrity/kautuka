using System.Net;
using System.Text.Json.Nodes;

namespace Kautuka.IntegrationTests;

public sealed class RemoteEnrollmentTests
{
    [Theory]
    [InlineData(false, "valid", true)]
    [InlineData(true, "valid", true)]
    [InlineData(false, "reusable", false)]
    [InlineData(false, "longer", false)]
    [InlineData(false, "other-tag", false)]
    [InlineData(false, "redirect", false)]
    [InlineData(false, "wrong-peer", false)]
    public async Task ManagedKeysAreSingleUseAndLimitedToThePhoneTag(bool away, string scenario, bool expected)
    {
        using var handler = new Issuer(away, scenario);
        using var client = new HttpClient(handler);
        var invitation = new JsonObject();
        string peer = scenario == "wrong-peer" ? "192.168.1.1" : "100.64.1.2";
        var config = new JsonObject { ["peer"] = peer, ["clientId"] = "client", ["clientSecret"] = "fixture-only" };
        bool success = await MobileEnrollment.IssueAsync(client, config.ToJsonString(), away, invitation, TestContext.Current.CancellationToken);
        Assert.Equal(expected, success);
        Assert.Equal(scenario == "wrong-peer" ? 0 : scenario == "redirect" ? 1 : 2, handler.Calls);
        Assert.DoesNotContain("fixture-only", invitation.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("access-token", invitation.ToJsonString(), StringComparison.Ordinal);
        if (expected)
        {
            Assert.Equal(peer, invitation["peer"]!.GetValue<string>());
            Assert.Equal("tskey-auth-test", invitation["key"]!.GetValue<string>());
        }
        else Assert.Empty(invitation);
    }

    private sealed class Issuer(bool away, string scenario) : HttpMessageHandler
    {
        internal int Calls { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal(HttpMethod.Post, request.Method);
            string payload = await request.Content!.ReadAsStringAsync(cancellationToken);
            if (Calls == 1)
            {
                Assert.Equal("https://api.tailscale.com/api/v2/oauth/token", request.RequestUri!.AbsoluteUri);
                Assert.Contains("scope=auth_keys", payload, StringComparison.Ordinal);
                Assert.Contains("tags=tag%3Akautuka-mobile", payload, StringComparison.Ordinal);
                Assert.Contains("client_secret=fixture-only", payload, StringComparison.Ordinal);
                if (scenario == "redirect") return new HttpResponseMessage(HttpStatusCode.Redirect);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"access_token":"access-token"}""") };
            }
            Assert.Equal("https://api.tailscale.com/api/v2/tailnet/-/keys", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer access-token", request.Headers.Authorization!.ToString());
            Assert.DoesNotContain("fixture-only", payload, StringComparison.Ordinal);
            var response = JsonNode.Parse(payload)!.AsObject();
            var create = response["capabilities"]!["devices"]!["create"]!;
            int seconds = away ? 86400 : 300;
            Assert.Equal(seconds, response["expirySeconds"]!.GetValue<int>());
            Assert.False(create["reusable"]!.GetValue<bool>());
            Assert.False(create["ephemeral"]!.GetValue<bool>());
            Assert.True(create["preauthorized"]!.GetValue<bool>());
            Assert.Equal("tag:kautuka-mobile", Assert.Single(create["tags"]!.AsArray())!.GetValue<string>());
            var now = DateTimeOffset.UtcNow;
            response["key"] = "tskey-auth-test";
            response["created"] = now;
            response["expires"] = now.AddSeconds(seconds + (scenario == "longer" ? 300 : 0));
            if (scenario == "reusable") create["reusable"] = true;
            if (scenario == "other-tag") create["tags"]![0] = "tag:kautuka-remotehost";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response.ToJsonString()) };
        }
    }
}
