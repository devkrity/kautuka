using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.RuntimePlane.Projection;

using Narad.Contracts;

namespace Kautuka.Gateway.Endpoints.Runtime;

internal static class NaradSessionWatchDelivery
{
    public static async Task StreamSessionWatchAsync(
        HttpContext context,
        string sessionId,
        GatewayAgent agent,
        IAgentDefinitionStore definitionStore,
        IRuntimeEventStreamHub streamHub,
        long afterSessionSequence,
        CancellationToken cancellationToken)
    {
        NaradSseWriter.ConfigureResponse(context);
        string storageLocatorKey = definitionStore.GetStorageLocatorKey(agent.Id);

        RuntimeEventStreamSubscription subscription = streamHub.SubscribeForSession(sessionId);
        try
        {
            long boundaryRevision = definitionStore.ReadNaradSessionProjectionRevision(storageLocatorKey, sessionId);
            IReadOnlyList<NaradPersistedEvent> backfill = NaradStreamDelivery.LoadBackfillThroughBoundary(
                definitionStore,
                storageLocatorKey,
                sessionId,
                afterSessionSequence,
                boundaryRevision);
            NaradStreamDelivery.ValidateBackfill(backfill);

            NaradSseWriteContext writer = new(context, NaradProfileDiscovery.DefaultHeartbeatIntervalMs);
            try
            {
                await writer.StartAsync(cancellationToken).ConfigureAwait(false);

                foreach (NaradPersistedEvent persistedEvent in backfill)
                {
                    if (RuntimeEventStreamHub.IsSessionWatchInvalidationBoundary(persistedEvent))
                        await WriteWatchRevisionAsync(writer, sessionId, persistedEvent, cancellationToken).ConfigureAwait(false);
                }

                // Keep the same bounded subscriber across the history/live boundary.
                long lastDeliveredSequence = Math.Max(afterSessionSequence, boundaryRevision);
                await foreach (NaradPersistedEvent liveEvent in subscription.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
                {
                    if (!RuntimeEventStreamHub.IsSessionWatchInvalidationBoundary(liveEvent))
                    {
                        continue;
                    }

                    if (!string.Equals(liveEvent.SessionId, sessionId, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (liveEvent.SessionSequence <= lastDeliveredSequence) continue;

                    lastDeliveredSequence = Math.Max(lastDeliveredSequence, liveEvent.SessionSequence);
                    try
                    {
                        _ = NaradStreamObservation.ValidateEventJson(liveEvent);
                        await WriteWatchRevisionAsync(writer, sessionId, liveEvent, cancellationToken).ConfigureAwait(false);
                    }
                    catch (NaradProjectionException ex)
                    {
                        await writer.WriteStreamErrorAsync("invalid_event", ex.Message, cancellationToken).ConfigureAwait(false);
                        return;
                    }
                }
            }
            finally
            {
                await writer.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            subscription.Dispose();
        }
    }

    private static async Task WriteWatchRevisionAsync(
        NaradSseWriteContext writer,
        string sessionId,
        NaradPersistedEvent persistedEvent,
        CancellationToken cancellationToken)
    {
        string watchEventId = NaradSessionProjection.BuildSessionWatchEventId(sessionId, persistedEvent.SessionSequence);
        JsonObject payload = NaradSessionProjection.BuildSessionRevisionWatch(sessionId, persistedEvent);
        await writer.WriteWatchAsync(payload, watchEventId, cancellationToken).ConfigureAwait(false);
    }
}
