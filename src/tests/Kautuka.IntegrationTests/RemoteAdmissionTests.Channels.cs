using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Endpoints.Settings;

namespace Kautuka.IntegrationTests;

public sealed partial class RemoteAdmissionTests
{
    [Theory]
    [InlineData("telegram", """{"bot_token":"123:secret","channel_device_id":"12345"}""", true)]
    [InlineData("telegram", """{"channel_device_id":"-12345"}""", false)]
    [InlineData("telegram", """{"channel_device_id":"123","channel_device_id":"456"}""", false)]
    [InlineData("telegram", """{"app_token":"xapp-secret"}""", false)]
    [InlineData("slack", """{"app_token":"xapp-secret","bot_token":"xoxb-secret"}""", true)]
    [InlineData("slack", """{"channel_device_id":"123"}""", false)]
    [InlineData("slack", """{"bot_token":"xoxp-secret"}""", false)]
    [InlineData("slack", """{"owner_user_id":"other"}""", false)]
    [InlineData("slack", "{}", true)]
    [InlineData("unknown", "{}", false)]
    public void RemoteAccountChannelOnlyAcceptsProviderSpecificSettings(string provider, string settings, bool expected)
    {
        using var document = JsonDocument.Parse($$"""
            {"settings":{{settings}},"defaultTargetType":"agent","defaultTargetId":"mine","hitlTetherMode":"mirror"}
            """);
        Assert.Equal(expected, GatewaySettingsEndpointMappings.IsAccountChannelUpdate(provider, document.RootElement));
        var altered = JsonNode.Parse(document.RootElement.GetRawText())!.AsObject();
        altered["attachmentSubject"] = "other";
        using var injected = JsonDocument.Parse(altered.ToJsonString());
        Assert.False(GatewaySettingsEndpointMappings.IsAccountChannelUpdate(provider, injected.RootElement));
    }

    [Fact]
    public void RemoteAccountChannelNeverExposesCredentialsOrExternalAddress()
    {
        var channel = new GatewayUserChannelPayload("slack", "Slack", "slack:owner:default", "external-secret", "agent",
            "assistant", "hitl", new JsonObject { ["channel_device_id"] = "private-id", ["bot_token"] = "xoxb-secret" },
            ["bot_token", "app_token"], [], "ACTIVE");
        var safe = GatewaySettingsEndpointMappings.MobileChannel(channel);
        Assert.True(safe["paired"]!.GetValue<bool>());
        Assert.True(safe["botConfigured"]!.GetValue<bool>());
        Assert.True(safe["appConfigured"]!.GetValue<bool>());
        Assert.Equal("assistant", safe["defaultTargetId"]!.GetValue<string>());
        Assert.DoesNotContain("secret", safe.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("private-id", safe.ToJsonString(), StringComparison.Ordinal);
    }
}
