using Kautuka.Gateway.Domain.Execution;

namespace Kautuka.Gateway.Infrastructure.Agents;

internal readonly record struct ToolMetadataKey(
    string ConnectorId, string Configuration, string? Endpoint, string AgentId, string? UserId, string CredentialRevision);

internal sealed class ToolMetadataCache
{
    private sealed class Entry
    {
        internal readonly TaskCompletionSource<AgentToolSurfaceEntry[]> Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal long Expires = long.MaxValue;
    }

    private readonly Lock gate = new();
    private readonly Dictionary<ToolMetadataKey, Entry> items = [];

    internal async Task<AgentToolSurfaceEntry[]> GetAsync(
        ToolMetadataKey key, Func<Task<AgentToolSurfaceEntry[]>> load, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Entry? entry;
        bool owner = false;
        lock (gate)
        {
            long now = Environment.TickCount64;
            if (!items.TryGetValue(key, out entry) || entry.Expires <= now)
            {
                items.Remove(key);
                if (items.Count >= 64)
                {
                    foreach (var old in items.Where(pair => pair.Value.Expires <= now).ToArray())
                        items.Remove(old.Key);
                }
                if (items.Count < 64)
                {
                    entry = new Entry();
                    items.Add(key, entry);
                    owner = true;
                }
                else entry = null;
            }
        }

        if (entry is null) return await load().ConfigureAwait(false);
        if (owner)
        {
            try
            {
                var data = await load().ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                lock (gate)
                {
                    if (data.Length == 0 || data.Length > 256 ||
                        data.Sum(static item => (long)item.Description.Length + item.JsonSchema.Length + item.Name.Length) > 131072)
                        items.Remove(key);
                    else entry.Expires = Environment.TickCount64 + 15000;
                }
                entry.Ready.SetResult(data);
            }
            catch (Exception error)
            {
                lock (gate) items.Remove(key);
                entry.Ready.SetException(error);
                // The owner propagates the original failure even if there are no waiters.
                _ = entry.Ready.Task.Exception;
                throw;
            }
        }

        try
        {
            var result = await entry.Ready.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return Array.ConvertAll(result, static item => item.Copy());
        }
        catch (OperationCanceledException) when (!owner && !cancellationToken.IsCancellationRequested)
        {
            // The discovering caller left. This caller still owns a fresh authorized client.
            return await load().ConfigureAwait(false);
        }
    }
}
