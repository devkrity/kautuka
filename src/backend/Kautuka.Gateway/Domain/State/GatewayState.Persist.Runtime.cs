namespace Kautuka.Gateway.Domain.State;

internal sealed partial class GatewayState
{
    internal void CreateAgentRuntimeSession(GatewaySession session)
        => agentRuntimeSessionRepository.CreateRuntimeSession(ResolveAgentRuntimeStorageLocator(session), session);

    internal void UpdateAgentRuntimeSession(GatewaySession session)
        => agentRuntimeSessionRepository.UpdateRuntimeSession(ResolveAgentRuntimeStorageLocator(session), session);

    internal bool DeleteAgentRuntimeSession(GatewaySession session)
        => agentRuntimeSessionRepository.DeleteRuntimeSession(ResolveAgentRuntimeStorageLocator(session), session.Id);

    internal void AppendAgentRuntimeSessionMessages(GatewaySession session, IReadOnlyList<GatewayMessage> appendedMessages)
        => agentRuntimeSessionRepository.AppendRuntimeSessionMessages(ResolveAgentRuntimeStorageLocator(session), session, appendedMessages);

    internal void CreateAgentRuntimeRun(GatewayRun run)
        => agentRuntimeRunRepository.CreateRuntimeRun(ResolveAgentRuntimeStorageLocator(run.TargetType, run.TargetId), run);

    internal void UpdateAgentRuntimeRun(GatewayRun run)
        => agentRuntimeRunRepository.UpdateRuntimeRun(ResolveAgentRuntimeStorageLocator(run.TargetType, run.TargetId), run);

    private readonly object memoryWriteLock = new();

    internal bool WasExtractionApplied(string targetType, string targetId, string jobId)
        => agentMemoryFactRepository.WasExtractionApplied(ResolveAgentRuntimeStorageLocator(targetType, targetId), jobId);

    internal IReadOnlyList<GatewayMemoryFact> FindPriorMemoryFacts(string targetType, string targetId, string ownerUserId, string query, int limit)
        => agentMemoryFactRepository.Search(ResolveAgentRuntimeStorageLocator(targetType, targetId),
            targetId, ownerUserId, query, 0, limit, [], extractedOnly: true);

    internal IReadOnlyList<GatewayMemoryFact> UpsertAgentMemoryFacts(string targetType, string targetId, IReadOnlyList<GatewayMemoryFact> facts, string? queuedAt = null, string? extractionJobId = null)
    {
        string storageLocatorKey = ResolveAgentRuntimeStorageLocator(targetType, targetId);
        lock (memoryWriteLock)
        {
            var saved = agentMemoryFactRepository.UpsertMemoryFacts(storageLocatorKey, facts, queuedAt, extractionJobId: extractionJobId);
            memoryStore.AddRange(targetType, targetId, saved);
            return saved;
        }
    }

    internal bool SaveExplicitNote(GatewayMemoryFact fact)
    {
        lock (memoryWriteLock)
        {
            if (memoryStore.TryGet(fact.Id, out var existing))
                return existing?.OwnerUserId == fact.OwnerUserId;
            // A repeated delivery of the same command cannot undo a subsequent deletion.
            var saved = agentMemoryFactRepository.UpsertMemoryFacts(
                ResolveAgentRuntimeStorageLocator(fact.TargetType, fact.TargetId), [fact], explicitCommand: true);
            memoryStore.AddRange(fact.TargetType, fact.TargetId, saved);
            return saved.Count == 1;
        }
    }

    internal SkippedMemoryExtraction[] ListSkippedMemoryExtractions(string agentId, string ownerUserId)
        => agentMemoryFactRepository.ListSkippedExtractions(ResolveAgentRuntimeStorageLocator("agent", agentId), ownerUserId);

    internal string[] ListSharedChats(string agentId, string owner)
        => agentMemoryFactRepository.ListSharedChats(ResolveAgentRuntimeStorageLocator("agent", agentId), agentId, owner);

    internal bool SetHistorySharing(GatewaySession session, bool shared)
        => agentMemoryFactRepository.SetHistorySharing(ResolveAgentRuntimeStorageLocator(session), session.TargetId, session.OwnerUserId, session.Id, shared);

    internal string[] ListSharedFacts(string agentId, string owner)
        => agentMemoryFactRepository.ListSharedFacts(ResolveAgentRuntimeStorageLocator("agent", agentId), agentId, owner);

    internal bool SetFactSharing(string agentId, string owner, string factId, bool shared)
        => agentMemoryFactRepository.SetFactSharing(ResolveAgentRuntimeStorageLocator("agent", agentId), agentId, owner, factId, shared);

    internal bool DeleteAgentMemoryFact(GatewayMemoryFact fact)
    {
        lock (memoryWriteLock)
        {
            if (!agentMemoryFactRepository.DeleteMemoryFact(ResolveAgentRuntimeStorageLocator(fact.TargetType, fact.TargetId), fact.Id)) return false;
            memoryStore.Remove(fact.Id);
            return true;
        }
    }

    private string ResolveAgentRuntimeStorageLocator(GatewaySession session)
        => ResolveAgentRuntimeStorageLocator(session.TargetType, session.TargetId);

    internal string ResolveAgentRuntimeStorageLocator(string targetType, string targetId)
    {
        if (!string.Equals(targetType, "agent", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Only agent runtime data is stored in per-agent databases.");
        }

        string storageLocatorKey = AgentStorageLocators.TryGetValue(targetId, out string? registeredStorageLocatorKey)
            ? registeredStorageLocatorKey
            : agentDefinitionStore.GetStorageLocatorKey(targetId);
        return storageLocatorKey;
    }

    internal IReadOnlyList<string> RemoveAgentRuntimeState(string agentId)
    {
        List<string> removedSessionIds = [.. sessions.Values
            .Where(session => string.Equals(session.TargetType, "agent", StringComparison.OrdinalIgnoreCase)
                && string.Equals(session.TargetId, agentId, StringComparison.Ordinal))
            .Select(session => session.Id)];

        foreach (string sessionId in removedSessionIds)
        {
            _ = sessions.TryRemove(sessionId, out _);
        }

        lock (runLock)
        {
            _ = runs.RemoveAll(run => string.Equals(run.TargetType, "agent", StringComparison.OrdinalIgnoreCase)
                && string.Equals(run.TargetId, agentId, StringComparison.Ordinal));
        }

        IReadOnlyList<GatewayMemoryFact> remainingFacts = [.. memoryStore.Snapshot()
            .Where(fact => !string.Equals(fact.TargetType, "agent", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(fact.TargetId, agentId, StringComparison.Ordinal))];
        memoryStore.Restore(remainingFacts);

        return removedSessionIds;
    }
}
