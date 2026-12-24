using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Channels;
using Kautuka.Protos;

using Microsoft.Extensions.Configuration;

namespace Kautuka.IntegrationTests;

public sealed partial class ChannelRuntimeEventProjectorTests
{
    [Fact]
    public async Task PublicationReplayAcrossProjectorsCreatesOneDurableActionPerDestination()
    {
        string root = Directory.CreateTempSubdirectory("kautuka-mirror-").FullName;
        try
        {
            var database = new KautukaDatabase(new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Kautuka:ContainerStateRoot"] = root }).Build());
            database.EnsureReady();
            var attachments = new FakeChannelAttachmentRegistry
            {
                Registrations = [RoutedChat("slack", true), RoutedChat("telegram", true)],
            };
            var prompt = CreateEvent("event", NaradEventTypes.MessageUserRecorded, "session-1", "run-1",
                JsonSerializer.SerializeToElement(new JsonObject { ["messageId"] = "m1", ["content"] = "Hello" },
                    KautukaJsonContext.Default.JsonObject));
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var projector = CreateProjector(new SqliteChannelOutboxStore(database), attachments, new FakeConversationMapStore(null));
                await projector.ProjectAsync(prompt, TestContext.Current.CancellationToken);
            }

            var leased = new SqliteChannelOutboxStore(database)
                .LeasePending("test", 10, TimeSpan.FromMinutes(1), DateTimeOffset.UtcNow);
            Assert.Equal(2, leased.Count);
            Assert.Equal(2, leased.Select(item => item.RegistrationId).Distinct().Count());
            Assert.All(leased, item => Assert.Equal("run-1", item.RunId));
        }
        finally
        {
            SqliteTestPoolCleanup.ClearPoolsUnderDirectory(root);
            Directory.Delete(root, recursive: true);
        }
    }

    private static GatewayChannelRegistration RoutedChat(string provider, bool paired = false)
        => new($"{provider}:user-1:default", provider, "user-1", "bot", true, [], "", "")
        {
            Route = new ChannelAttachmentRoute
            {
                ConversationId = $"chat-{provider}",
                ExternalUserId = "owner",
                PairedDirectMessage = paired,
                SupportsThreads = true,
            },
        };

    [Theory]
    [InlineData("matrix", "other")]
    [InlineData("channel", "matrix")]
    [InlineData(null, "matrix")]
    public async Task UnlistedProviderMirrorsPromptWithoutEchoingItToOrigin(string? source, string originator)
    {
        var outbox = new CapturingChannelOutboxStore();
        GatewayChannelRegistration other = RoutedChat("other"), sourceChat = RoutedChat("matrix");
        var attachments = new FakeChannelAttachmentRegistry { Registrations = [sourceChat, other, other] };
        var sessions = new FakeSessionStore(new GatewaySession("s", "agent", "agent-1", "user-1", "Session",
            "", "", [], false, null, Originator: originator));
        var projector = CreateProjector(outbox, attachments, new FakeConversationMapStore(null), sessions);
        JsonElement body = JsonSerializer.SerializeToElement(new JsonObject
        {
            ["sourceChannel"] = source,
            ["messageId"] = "message",
            ["content"] = "New prompt",
        }, KautukaJsonContext.Default.JsonObject);

        await projector.ProjectAsync(CreateEvent("p", NaradEventTypes.MessageUserRecorded, "s", "r", body),
            TestContext.Current.CancellationToken);

        Assert.Equal(other.Id, Assert.Single(outbox.Entries).RegistrationId);
    }

    [Fact]
    public void PrivateRoutingRequiresBothTrustedRecipientFieldsAndIgnoresSettings()
    {
        var chat = RoutedChat("matrix", paired: true);
        chat.Settings["channel_device_id"] = "wrong";
        chat.Settings["slack_dm_channel_id"] = "wrong";
        var attachments = new FakeChannelAttachmentRegistry { Registrations = [chat, RoutedChat("other")] };

        Assert.True(ChannelOutboundDestinations.IsOwnerOnlyMirror(chat, "chat-matrix", "user-1"));
        Assert.True(ChannelOutboundDestinations.MatchesRecipient(chat, "chat-matrix", "owner"));
        Assert.False(ChannelOutboundDestinations.MatchesRecipient(chat, "wrong", "owner"));
        Assert.False(ChannelOutboundDestinations.MatchesRecipient(chat, "chat-matrix", "someone-else"));
        Assert.Empty(ChannelOutboundDestinations.Resolve(attachments, chat, "wrong", null));

        var destinations = ChannelOutboundDestinations.Resolve(attachments, chat, "chat-matrix", "thread");
        Assert.Equal(2, destinations.Length);
        Assert.Equal("thread", destinations[0].ConversationThreadId);
        Assert.Equal("chat-other", destinations[1].ConversationId);
        Assert.Null(destinations[1].ConversationThreadId);
    }

    [Fact]
    public void TopicCapabilityControlsTargetScopedKeysForAnyProvider()
    {
        var chat = RoutedChat("matrix");
        string key = ChannelThreadRouting.ConversationKey(chat, "chat", "thread", "agent", "a");
        Assert.Equal("thread", ChannelThreadRouting.OutboundTopic(chat, "chat", key, "agent", "a"));
        Assert.NotEqual(key, ChannelThreadRouting.ConversationKey(chat, "chat", "thread", "agent", "b"));

        chat.Route.SupportsThreads = false;
        chat.Settings["target_threads"] = new JsonObject { ["agent:a"] = "stale" };
        Assert.Null(ChannelThreadRouting.FindTargetTopic(chat, "agent", "a"));
        Assert.Null(ChannelThreadRouting.OutboundTopic(chat, "chat", key, "agent", "a"));
        Assert.Equal("target:AGENT:a", ChannelThreadRouting.ConversationKey(chat, "chat", "thread", "agent", "a"));
        Assert.Equal("task:1", ChannelThreadRouting.ConversationKey(chat, "chat", "task:1", "agent", "a"));
    }

    [Fact]
    public void IngressPayloadCarriesProviderIdentityWithoutAnAuthorityFlag()
    {
        var payload = new ChannelIngressChatRequest("agent", "a", "hello", "s", "matrix", "user-1");
        JsonElement request = JsonSerializer.SerializeToElement(payload, KautukaJsonContext.Default.ChannelIngressChatRequest);

        Assert.Equal("matrix", request.GetProperty("source").GetString());
        Assert.False(request.TryGetProperty("sourceKind", out _));
    }
}
