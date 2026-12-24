using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Assets;
using Kautuka.Gateway.Domain.Execution;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kautuka.IntegrationTests;

public sealed class ConnectorDeliveryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeliveryAddsAuthoritativeNamesWithoutReplacingConnectorContent(bool partial)
    {
        JsonObject payload = JsonNode.Parse("""
            {"content":[{"type":"text","text":"first"},{"type":"text","text":"second"}],
             "meta":{"internal":"private"},"savedFiles":["forged"],
             "structured_content":{"fileReceipt":true,"stats":{"count":3},"files":[{"base64":"binary"}],
              "view":{"blocks":[{"type":"file","role":"primary","path":"view-files/one"},
                               {"type":"file","role":"primary","path":"view-files/two"}]}}}
            """)!.AsObject();
        JsonObject view = payload["structured_content"]!["view"]!.AsObject();
        string detail = new('d', 2100);
        payload["structured_content"]!["explanation"] = detail;
        Dictionary<string, GatewayConversationAsset> assets = new(StringComparer.Ordinal);
        if (!partial) assets.Add("view-files/two", File("Plan (2).pdf"));
        assets.Add("view-files/one", File("Plan (1).pdf"));
        string? receipt = AgentChatService.CreateFileReceipt(payload, view, assets, partial ? "Disk full" : null);
        Assert.Equal(payload.ToJsonString(), receipt);
        Assert.Equal("first", payload["content"]![0]!["text"]!.ToString());
        Assert.Equal("second", payload["content"]![1]!["text"]!.ToString());
        Assert.Equal(3, payload["structured_content"]!["stats"]!["count"]!.GetValue<int>());
        Assert.Equal(detail, payload["structured_content"]!["explanation"]!.ToString());
        Assert.Equal("Plan (1).pdf", payload["savedFiles"]![0]!.ToString());
        Assert.Equal(partial ? 1 : 2, payload["savedFiles"]!.AsArray().Count);
        Assert.Equal(partial, ToolResultInspection.IsReportedFailure(payload));
        if (partial) Assert.Equal("Disk full", payload["result"]!.ToString());
        else Assert.Equal("Plan (2).pdf", payload["savedFiles"]![1]!.ToString());
        Assert.DoesNotContain("view-files", receipt, StringComparison.Ordinal);
        Assert.DoesNotContain("binary", receipt, StringComparison.Ordinal);
        Assert.DoesNotContain("private", receipt, StringComparison.Ordinal);
        Assert.Equal(2, view["blocks"]!.AsArray().Count);

        static GatewayConversationAsset File(string name) => new("id", name, "application/pdf", 8,
            "agentOutput", "attachment", "private", "now");
    }

    [Fact]
    public void ApprovedImageSurvivesSerializationOnlyForItsOwnerAndOnlyOnce()
    {
        string request = Guid.NewGuid().ToString("N");
        var payload = (JsonObject)ConnectorImageChatClient.Extract(JsonNode.Parse("""
            {"content":[{"type":"text","text":"completed"},{"type":"image","data_base64":"/9j/AAECAwQF","mime_type":"image/jpeg"}]}
            """))!;
        ConnectorImageHandoff.HoldForApproval(payload, "session", "owner", request);
        var approval = new ToolApprovalResponseInfo(request, "same", "example", "{}", true, null, ResultJson: payload.ToJsonString());
        Assert.DoesNotContain("base64", approval.ResultJson, StringComparison.Ordinal);
        List<ChatMessage> Resume(string session, string user) => ConnectorImageChatClient.Attach(
            AgentChatService.BuildApprovalTurnMessages(session, user, "", approval, NullLogger.Instance), true);
        Assert.Equal(ChatRole.Tool, Resume("other", "owner").Last().Role);
        Assert.Equal(ChatRole.Tool, Resume("session", "other").Last().Role);
        Assert.Single(Resume("session", "owner").Last().Contents.OfType<DataContent>());
        Assert.Equal(ChatRole.Tool, Resume("session", "owner").Last().Role);
    }
}
