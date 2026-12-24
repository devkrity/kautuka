using System.Text.Json.Nodes;

using Kautuka.Gateway.Endpoints.Runtime;

namespace Kautuka.IntegrationTests;

public sealed class NaradWorkspaceWatchHubTests
{
    private static GatewaySession Session(int number, string owner = "alice")
        => new($"s-{number}", "agent", "agent-1", owner, "Title", "", "", [], false, null);

    private static async Task<List<JsonObject>> DrainAsync(NaradWorkspaceWatchSubscription subscription)
    {
        subscription.Dispose();
        List<JsonObject> events = [];
        await foreach (JsonObject item in subscription.Events.WithCancellation(TestContext.Current.CancellationToken))
            events.Add(item);
        return events;
    }

    [Fact]
    public async Task OverflowAndStaleReconnectInvalidateThroughNewestRevision()
    {
        var hub = new NaradWorkspaceWatchHub(2);
        var slow = hub.Subscribe("alice");
        hub.NotifySessionCreated(Session(1));
        long cursor = Assert.Single(await DrainAsync(hub.Subscribe("alice")))["revision"]!.GetValue<long>();
        for (int i = 2; i <= 101; i++) hub.NotifySessionUpdated(Session(i));
        hub.NotifySessionUpdated(Session(1, "bob"));
        JsonObject? previous = null;
        foreach (var subscription in new[] { slow, hub.Subscribe("alice", cursor), hub.Subscribe("alice") })
        {
            JsonObject refresh = Assert.Single(await DrainAsync(subscription));
            Assert.Equal("workspace.revision", refresh["type"]!.GetValue<string>());
            Assert.Equal(cursor + 100, refresh["revision"]!.GetValue<long>());
            Assert.False(refresh.ContainsKey("session"));
            if (previous is not null) Assert.True(JsonNode.DeepEquals(previous, refresh));
            previous = refresh;
        }
        Assert.Empty(await DrainAsync(hub.Subscribe("alice", cursor + 100)));
    }

    [Fact]
    public async Task ConcurrentChangesAndSubscriptionsHaveNoGapsOrDuplicates()
    {
        var hub = new NaradWorkspaceWatchHub(128);
        var before = hub.Subscribe("alice");
        NaradWorkspaceWatchSubscription[] concurrent = new NaradWorkspaceWatchSubscription[8];
        Parallel.For(0, 100, new ParallelOptions { CancellationToken = TestContext.Current.CancellationToken }, i =>
        {
            if (i < concurrent.Length) concurrent[i] = hub.Subscribe("alice");
            hub.NotifySessionCreated(Session(i));
        });

        var events = await DrainAsync(before);
        Assert.Equal(100, events.Count);
        Assert.Equal(100, events.Select(e => e["sessionId"]!.GetValue<string>()).Distinct().Count());
        long first = events[0]["revision"]!.GetValue<long>();
        foreach (var subscriber in concurrent)
        {
            var observed = await DrainAsync(subscriber);
            Assert.Equal(Enumerable.Range(0, 100).Select(i => first + i),
                observed.Select(e => e["revision"]!.GetValue<long>()));
        }
    }

    [Fact]
    public async Task DeletedSessionMetadataIsRemovedFromCatchUpAndQueuedNotifications()
    {
        var hub = new NaradWorkspaceWatchHub();
        var live = hub.Subscribe("alice");
        hub.NotifySessionCreated(Session(1));
        hub.Invalidate("alice");
        foreach (var subscriber in new[] { live, hub.Subscribe("alice") })
            Assert.Equal("workspace.revision", Assert.Single(await DrainAsync(subscriber))["type"]!.GetValue<string>());
    }
}
