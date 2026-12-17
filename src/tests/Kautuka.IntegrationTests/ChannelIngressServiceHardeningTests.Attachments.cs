using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.ChannelContracts.Channels;
using Kautuka.Gateway.Domain.Assets;
using Kautuka.Gateway.Domain.Channels;
using Kautuka.Gateway.Domain.Execution;

namespace Kautuka.IntegrationTests;

public sealed partial class ChannelIngressServiceHardeningTests
{
    [Theory]
    [InlineData("telegram")]
    [InlineData("slack")]
    public async Task NormalizedAttachmentsStayWithTheirOwnCaptionThroughQueueAndChat(string provider)
    {
        using var fixture = new ChannelIngressFixture();
        fixture.SeedRegistration(new JsonObject { ["channel_device_id"] = "chat-1" }, provider);
        GatewaySession session = fixture.SessionStore.CreateSession("agent", "agent-1", "user-1");
        GatewaySession other = fixture.SessionStore.CreateSession("agent", "agent-1", "user-1");
        fixture.ConversationMapStore.GetOrCreatePermanentTopic(provider, fixture.RegistrationId,
            "agent", "agent-1", fixture.ApprovalChatId, "target:AGENT:agent-1", session.Id);
        CancellationToken ct = TestContext.Current.CancellationToken;
        (string Caption, int First, int Count)[] sends =
        [
            ("Compare the five files together.", 1, 5),
            ("Read this one separately.", 6, 1),
            ("Read this one separately.", 7, 1),
        ];
        static string Text(int index) => $"File {index} contains distinct UTF-8 bytes: café.\n";
        foreach ((string caption, int first, int count) in sends)
        {
            var files = new List<ChannelInboundMediaDescriptor>();
            foreach (int index in Enumerable.Range(first, count))
            {
                string id = $"file-{index}";
                string name = $"report-{index}.txt";
                fixture.ChannelHostGrpc.SeedInboundMedia(id, name, "text/plain", Text(index));
                files.Add(new ChannelInboundMediaDescriptor(id, "document", name, "text/plain", Encoding.UTF8.GetByteCount(Text(index))));
            }
            var message = new ChannelInboundEvent($"event-{first}", provider, fixture.RegistrationId, "user-1", "tg-user-1",
                fixture.ApprovalChatId, null, "message", caption, null, null, first, JsonSerializer.SerializeToElement(new { }), files);
            ChannelIngressResult result = await fixture.Ingress.AdmitInboundEventAsync(message, ct);
            Assert.Equal("queued", result.Status);
            Assert.Equal(session.Id, result.SessionId);
        }

        SessionTurnQueueStore queue = fixture.Ingress.PendingTurns;
        IReadOnlyList<QueuedSessionTurn> turns = queue.ListSession("user-1", session.Id);
        Assert.Equal(sends.Length, turns.Count);
        Assert.Empty(queue.ListSession("user-2", session.Id));
        Assert.Empty(queue.ListSession("user-1", other.Id));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach ((QueuedSessionTurn turn, (string caption, int first, int count)) in turns.Zip(sends))
        {
            using JsonDocument persisted = JsonDocument.Parse(turn.PayloadJson);
            JsonElement request = persisted.RootElement.GetProperty("request");
            Assert.Equal(caption, request.GetProperty("message").GetString());
            IReadOnlyList<string> ids = [.. request.GetProperty("assets").EnumerateArray().Select(static id => id.GetString()!)];
            Assert.Equal(count, ids.Count);
            for (int i = 0; i < count; i++)
            {
                string id = ids[i];
                Assert.True(seen.Add(id));
                Assert.False(fixture.AssetStore.TryOpenAsset(session.Id, id, "user-2", out _));
                Assert.False(fixture.AssetStore.TryOpenAsset(other.Id, id, "user-1", out _));
                Assert.True(fixture.AssetStore.TryOpenAsset(session.Id, id, "user-1", out AssetDownloadResult? file));
                using Stream content = file!.Content;
                using var bytes = new MemoryStream();
                await content.CopyToAsync(bytes, ct);
                Assert.Equal(Encoding.UTF8.GetBytes(Text(first + i)), bytes.ToArray());
            }

            QueuedSessionTurn lease = Assert.IsType<QueuedSessionTurn>(queue.TryLease(turn));
            await fixture.TurnExecution.ExecuteAsync(lease, ct);
            Assert.Equal(caption, fixture.ChatGateway.LastMessage);
            Assert.Equal(ids, fixture.ChatGateway.LastAssetIds);
            Assert.Equal(provider, fixture.ChatGateway.LastRequestContext?.Channel?.ProviderKey);
            queue.Complete(lease);
        }
        Assert.Equal(sends.Select(static send => send.Caption), fixture.ChatGateway.Messages);
        Assert.True(seen.SetEquals(fixture.AssetStore.ListSessionAssets(session.Id, "user-1").Select(static file => file.Id)));
        Assert.False(queue.HasQueued(session.Id));
    }
}
