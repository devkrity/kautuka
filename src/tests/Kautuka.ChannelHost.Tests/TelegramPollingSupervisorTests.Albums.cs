using System.Text.Json.Nodes;

using Kautuka.ChannelHost.Hosting;
using Kautuka.Protos;

namespace Kautuka.ChannelHost.Tests;

#pragma warning disable CA2007 // Async fixture disposal intentionally retains xUnit's test context.
public sealed partial class TelegramPollingSupervisorTests
{
    [Theory]
    [InlineData(21)]
    [InlineData(23)]
    public async Task FiveFilesAcrossPollsReachGatewayOnceWithTheirCaptionAndReply(int captionedUpdate)
    {
        const string prompt = "Compare all five reports.";
        string Part(int id) => Document(id, "album", id == captionedUpdate ? prompt : null, reply: id == 23 ? 11 : null);

        var clock = new AlbumClock();
        await using var fixture = new Fixture(1, clock: clock);
        fixture.Start();
        await WaitForAsync(() => fixture.Handler.Active("1000") == 1).ConfigureAwait(true);
        fixture.Handler.Batch("1000", Part(21), Part(22));
        await WaitForAsync(() => fixture.Handler.LastOffset("1000") == 23).ConfigureAwait(true);

        clock.Advance(1);
        fixture.Handler.Batch("1000", Part(23), Part(24), Part(25));
        await WaitForAsync(() => fixture.Handler.LastOffset("1000") == 26).ConfigureAwait(true);
        // Two seconds since the first delivery, only one since the most recent sibling.
        clock.Advance(1);
        using var timeout = AlbumTimeout();
        await using var stream = fixture.Ingress.StreamAsync(ChannelIngressStore.GatewaySubscriberId, timeout.Token)
            .GetAsyncEnumerator(timeout.Token);
        Task<bool> first = stream.MoveNextAsync().AsTask();
        bool deliveredEarly = first.IsCompleted;
        clock.Advance(1);
        Assert.True(await first.ConfigureAwait(true));
        Assert.False(deliveredEarly);
        ChannelInboundEventMessage album = stream.Current;
        Assert.Equal("telegram:1000:21", album.EventId);
        Assert.Equal("121", album.SourceTransportMessageId);
        Assert.Equal("11", album.ReplySourceTransportMessageId);
        Assert.Equal(prompt, album.Text);
        Assert.Equal(Enumerable.Range(21, 5).Select(static id => $"report-{id}.pdf"),
            album.InboundMedia.Select(static file => file.FileName));
        foreach (int id in Enumerable.Range(21, 5))
            Assert.True(fixture.Ingress.ContainsAdmittedMedia(Fixture.Id(0), album.EventId, $"file-{id}"));
        Assert.False(fixture.Ingress.ContainsAdmittedMedia(Fixture.Id(0), album.EventId, "file-26"));
        Assert.True(fixture.Ingress.Acknowledge(ChannelIngressStore.GatewaySubscriberId, album.EventId, album.DeliveryLeaseId));
        Assert.Empty(fixture.EventIds());
    }

    [Fact]
    public async Task SeparateSendsAndDifferentConversationsCannotShareAnAlbum()
    {
        var clock = new AlbumClock();
        await using var fixture = new Fixture(1, clock: clock);
        fixture.Start();
        await WaitForAsync(() => fixture.Handler.Active("1000") == 1).ConfigureAwait(true);
        fixture.Handler.Batch("1000",
            Document(1, "same", "First"), Document(2, "same", "Second"), Document(3, "same", "First"),
            Document(4, "other", "Other album"), Document(5, null, "Separate"), Document(6, null, "Separate"),
            Document(7, "same", "Other sender", sender: 2), Document(8, "same", "Other chat", chat: 2));
        await WaitForAsync(() => fixture.Handler.LastOffset("1000") == 9).ConfigureAwait(true);
        clock.Advance(2);
        using var timeout = AlbumTimeout();
        await using var stream = fixture.Ingress.StreamAsync(ChannelIngressStore.GatewaySubscriberId, timeout.Token)
            .GetAsyncEnumerator(timeout.Token);
        foreach ((string caption, int start, int count) in new[]
        {
            ("First\nSecond", 1, 3), ("Other album", 4, 1), ("Separate", 5, 1), ("Separate", 6, 1),
            ("Other sender", 7, 1), ("Other chat", 8, 1),
        })
        {
            Assert.True(await stream.MoveNextAsync().ConfigureAwait(true));
            ChannelInboundEventMessage message = stream.Current;
            Assert.Equal(caption, message.Text);
            Assert.Equal(Enumerable.Range(start, count).Select(static id => $"file-{id}"),
                message.InboundMedia.Select(static media => media.MediaId));
            Assert.True(fixture.Ingress.Acknowledge(ChannelIngressStore.GatewaySubscriberId, message.EventId, message.DeliveryLeaseId));
        }
        Assert.Empty(fixture.EventIds());
    }

    [Fact]
    public async Task RestartKeepsPendingAlbumAndCursorAndReplayAfterAcknowledgementDoesNotResend()
    {
        var clock = new AlbumClock();
        await using var fixture = new Fixture(1, clock: clock);
        fixture.Start();
        await WaitForAsync(() => fixture.Handler.Active("1000") == 1).ConfigureAwait(true);
        fixture.Handler.Batch("1000", Document(1, "group", "Read together"));
        await WaitForAsync(() => fixture.Handler.LastOffset("1000") == 2).ConfigureAwait(true);
        int before = fixture.Handler.Count("1000");
        await fixture.RestartAsync(clock).ConfigureAwait(true);
        await WaitForAsync(() => fixture.Handler.Count("1000") > before).ConfigureAwait(true);
        Assert.Equal(2, fixture.Handler.LastOffset("1000"));
        fixture.Handler.Batch("1000", Document(1, "group", "Read together"), Document(2, "group"));
        await WaitForAsync(() => fixture.Handler.LastOffset("1000") == 3).ConfigureAwait(true);
        clock.Advance(2);
        using var timeout = AlbumTimeout();
        await using var stream = fixture.Ingress.StreamAsync(ChannelIngressStore.GatewaySubscriberId, timeout.Token)
            .GetAsyncEnumerator(timeout.Token);
        Assert.True(await stream.MoveNextAsync().ConfigureAwait(true));
        ChannelInboundEventMessage album = stream.Current;
        Assert.Equal("Read together", album.Text);
        Assert.Equal(["file-1", "file-2"], album.InboundMedia.Select(static media => media.MediaId));

        // A later message must not change the payload even after the Gateway lease expires.
        clock.Advance(31);
        fixture.Handler.Batch("1000", Document(3, "group", "Late"));
        await WaitForAsync(() => fixture.Handler.LastOffset("1000") == 4).ConfigureAwait(true);
        Assert.False(fixture.Ingress.ContainsAdmittedMedia(Fixture.Id(0), album.EventId, "file-3"));
        clock.Advance(2);
        Assert.True(await stream.MoveNextAsync().ConfigureAwait(true));
        ChannelInboundEventMessage replay = stream.Current;
        Assert.NotEqual(album.DeliveryLeaseId, replay.DeliveryLeaseId);
        Assert.False(fixture.Ingress.Acknowledge(ChannelIngressStore.GatewaySubscriberId, album.EventId, album.DeliveryLeaseId));
        album.DeliveryLeaseId = replay.DeliveryLeaseId;
        Assert.Equal(album, replay);
        Assert.True(fixture.Ingress.Acknowledge(ChannelIngressStore.GatewaySubscriberId, replay.EventId, replay.DeliveryLeaseId));
        Assert.True(await stream.MoveNextAsync().ConfigureAwait(true));
        ChannelInboundEventMessage late = stream.Current;
        Assert.NotEqual(album.EventId, late.EventId);
        Assert.Equal("file-3", Assert.Single(late.InboundMedia).MediaId);
        Assert.True(fixture.Ingress.Acknowledge(ChannelIngressStore.GatewaySubscriberId, late.EventId, late.DeliveryLeaseId));
        before = fixture.Handler.Count("1000");
        fixture.Handler.Batch("1000", Document(1, "group"), Document(2, "group"), Document(3, "group"));
        await WaitForAsync(() => fixture.Handler.Count("1000") > before).ConfigureAwait(true);
        Assert.Equal("4", fixture.Cursor("1000"));
        Assert.Empty(fixture.EventIds());
    }

    [Fact]
    public async Task LaterPromptWaitsForTheSendersAlbumWithoutBlockingAnotherChat()
    {
        var clock = new AlbumClock();
        await using var fixture = new Fixture(1, clock: clock);
        fixture.Start();
        await WaitForAsync(() => fixture.Handler.Active("1000") == 1).ConfigureAwait(true);
        fixture.Handler.Batch("1000", Document(1, "pending"),
            """{"update_id":2,"message":{"message_id":102,"from":{"id":1},"chat":{"id":1,"type":"private"},"text":"Use those files"}}""",
            Document(3, null, "Independent", sender: 2, chat: 2));
        await WaitForAsync(() => fixture.Handler.LastOffset("1000") == 4).ConfigureAwait(true);

        using var timeout = AlbumTimeout();
        await using var stream = fixture.Ingress.StreamAsync(ChannelIngressStore.GatewaySubscriberId, timeout.Token)
            .GetAsyncEnumerator(timeout.Token);
        Assert.True(await stream.MoveNextAsync().ConfigureAwait(true));
        Assert.Equal("Independent", stream.Current.Text);
        clock.Advance(2);
        Assert.True(await stream.MoveNextAsync().ConfigureAwait(true));
        Assert.Equal("file-1", Assert.Single(stream.Current.InboundMedia).MediaId);
        Assert.True(await stream.MoveNextAsync().ConfigureAwait(true));
        Assert.Equal("Use those files", stream.Current.Text);
    }

    private static string Document(int id, string? group, string? caption = null, int sender = 1, int chat = 1, int? reply = null)
    {
        var message = new JsonObject
        {
            ["message_id"] = 100 + id,
            ["from"] = new JsonObject { ["id"] = sender },
            ["chat"] = new JsonObject { ["id"] = chat, ["type"] = "private" },
            ["document"] = new JsonObject
            {
                ["file_id"] = $"file-{id}",
                ["file_unique_id"] = $"unique-{id}",
                ["file_name"] = $"report-{id}.pdf",
                ["mime_type"] = "application/pdf",
                ["file_size"] = 512,
            },
        };
        if (group is not null) message["media_group_id"] = group;
        if (caption is not null) message["caption"] = caption;
        if (reply is not null) message["reply_to_message"] = new JsonObject { ["message_id"] = reply.Value };
        return new JsonObject { ["update_id"] = id, ["message"] = message }.ToJsonString();
    }

    private static CancellationTokenSource AlbumTimeout()
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        return timeout;
    }

    private sealed class AlbumClock : TimeProvider
    {
        private long ticks = DateTimeOffset.UtcNow.Ticks;
        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref ticks), TimeSpan.Zero);
        public void Advance(int seconds) => Interlocked.Add(ref ticks, TimeSpan.FromSeconds(seconds).Ticks);
    }
}
