using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Threading.Channels;

using Narad.Contracts;

namespace Kautuka.Gateway.Endpoints.Runtime;

internal interface INaradWorkspaceWatchHub
{
    void NotifySessionCreated(GatewaySession session);
    void NotifySessionUpdated(GatewaySession session);
    void NotifySessionArchived(GatewaySession session);
    void Invalidate(string userId);
    NaradWorkspaceWatchSubscription Subscribe(string userId, long afterRevision = 0);
}

internal sealed record NaradWorkspaceWatchSubscription(
    IAsyncEnumerable<JsonObject> Events,
    Action Dispose);

internal sealed class NaradWorkspaceWatchHub : INaradWorkspaceWatchHub
{
    internal const int DefaultSubscriberCapacity = 64;

    private readonly ConcurrentDictionary<string, WorkspaceState> workspaces = new(StringComparer.Ordinal);
    private readonly int subscriberCapacity;

    public NaradWorkspaceWatchHub()
        : this(DefaultSubscriberCapacity)
    {
    }

    internal NaradWorkspaceWatchHub(int subscriberCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(subscriberCapacity);
        this.subscriberCapacity = subscriberCapacity;
    }

    public void NotifySessionCreated(GatewaySession session) => Get(session.OwnerUserId).Publish("session.created", session);

    public void NotifySessionUpdated(GatewaySession session) => Get(session.OwnerUserId).Publish("session.updated", session);

    public void NotifySessionArchived(GatewaySession session) => Get(session.OwnerUserId).Publish("session.archived", session);

    public void Invalidate(string userId) => Get(userId).Publish("workspace.revision", null);

    public NaradWorkspaceWatchSubscription Subscribe(string userId, long afterRevision = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return Get(userId).Subscribe(afterRevision);
    }

    private WorkspaceState Get(string userId)
        => workspaces.GetOrAdd(userId, static (id, capacity) => new WorkspaceState(id, capacity), subscriberCapacity);

    // Registration, catch-up and fan-out share a per-owner lock. A revision only asks the
    // client to reread the directory. Session authority always comes from the journal.
    private sealed class WorkspaceState(string workspaceId, int capacity)
    {
        private readonly object gate = new();
        private readonly Queue<JsonObject> history = new();
        private readonly HashSet<Channel<JsonObject>> subscribers = [];
        // Start a new watch window on restart without recycling small revision numbers.
        private long revision = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000;
        private string timestamp = DateTimeOffset.UtcNow.ToString("O");

        public NaradWorkspaceWatchSubscription Subscribe(long afterRevision)
        {
            var channel = Channel.CreateBounded<JsonObject>(capacity);
            lock (gate)
            {
                if (afterRevision > revision || (afterRevision > 0 && afterRevision < revision - history.Count)
                    || (afterRevision == 0 && history.Count == capacity))
                {
                    channel.Writer.TryWrite(Revision("workspace.revision"));
                }
                else
                {
                    foreach (JsonObject item in history)
                    {
                        if (item["revision"]!.GetValue<long>() > afterRevision) channel.Writer.TryWrite(item);
                    }
                }

                subscribers.Add(channel);
            }

            return new NaradWorkspaceWatchSubscription(channel.Reader.ReadAllAsync(), () =>
            {
                lock (gate)
                {
                    subscribers.Remove(channel);
                    channel.Writer.TryComplete();
                }
            });
        }

        public void Publish(string type, GatewaySession? session)
        {
            lock (gate)
            {
                revision++;
                // Event identity includes the revision. Its payload must remain identical
                // when a later subscriber is given the same coalesced invalidation.
                timestamp = DateTimeOffset.UtcNow.ToString("O");
                JsonObject payload = Revision(type);
                if (session is not null)
                {
                    payload["sessionId"] = session.Id;
                    payload["session"] = NaradSessionMappings.ToSessionRecord(session);
                }
                else
                {
                    // A deleted session must not be returned to a reconnecting client.
                    history.Clear();
                }

                if (history.Count == capacity) history.Dequeue();
                history.Enqueue(payload);
                foreach (Channel<JsonObject> channel in subscribers)
                {
                    if (session is not null && channel.Writer.TryWrite(payload)) continue;

                    // The writer is serialized and the consumer can only free capacity.
                    // Replace the entire backlog with one invalidation at the newest revision.
                    while (channel.Reader.TryRead(out _)) { }
                    channel.Writer.TryWrite(Revision("workspace.revision"));
                }
            }
        }

        private JsonObject Revision(string type) => new()
        {
            ["type"] = type,
            ["protocolVersion"] = NaradProtocolVersions.V1,
            ["eventId"] = $"workspace-revision:{workspaceId}:{revision}:{type}",
            ["workspaceId"] = workspaceId,
            ["revision"] = revision,
            ["timestamp"] = timestamp,
        };
    }
}
