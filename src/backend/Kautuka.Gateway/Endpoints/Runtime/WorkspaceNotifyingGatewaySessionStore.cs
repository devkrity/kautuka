using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Stores;

namespace Kautuka.Gateway.Endpoints.Runtime;

internal sealed class WorkspaceNotifyingGatewaySessionStore(
    GatewaySessionStore inner,
    INaradWorkspaceWatchHub workspaceWatch) : IGatewaySessionStore
{
    public GatewaySession CreateSession(string targetType, string targetId, string ownerUserId, string? originator = null)
    {
        GatewaySession session = inner.CreateSession(targetType, targetId, ownerUserId, originator);
        workspaceWatch.NotifySessionCreated(session);
        return session;
    }

    public GatewaySession CreateSessionOnce(string targetType, string targetId, string ownerUserId, string? originator, string requestId, out bool created)
    {
        GatewaySession session = inner.CreateSessionOnce(targetType, targetId, ownerUserId, originator, requestId, out created);
        if (created) workspaceWatch.NotifySessionCreated(session);
        return session;
    }

    public GatewaySession EnsureSession(string targetType, string targetId, string sessionId, string ownerUserId, string? originator = null)
        => NotifyUpdated(inner.EnsureSession(targetType, targetId, sessionId, ownerUserId, originator));

    public IReadOnlyList<GatewaySession> ListSessions(string targetType, string targetId, string ownerUserId, bool includeArchived = false)
        => inner.ListSessions(targetType, targetId, ownerUserId, includeArchived);

    public IReadOnlyList<SessionDirectoryEntry> ListSessionDirectory(string agentId, string ownerUserId, bool includeArchived,
        string? beforeUpdatedAt, string? beforeId, int limit)
        => inner.ListSessionDirectory(agentId, ownerUserId, includeArchived, beforeUpdatedAt, beforeId, limit);

    public GatewaySession? UpdateSessionTitle(string sessionId, string title)
    {
        GatewaySession? updated = inner.UpdateSessionTitle(sessionId, title);
        if (updated is not null)
        {
            workspaceWatch.NotifySessionUpdated(updated);
        }

        return updated;
    }

    public GatewaySession? ArchiveSession(string sessionId)
    {
        GatewaySession? archived = inner.ArchiveSession(sessionId);
        if (archived is not null)
        {
            workspaceWatch.NotifySessionArchived(archived);
        }

        return archived;
    }

    public IReadOnlyList<GatewaySession> ListRecentSessions(string ownerUserId, int limit)
        => inner.ListRecentSessions(ownerUserId, limit);

    public IReadOnlyList<string> PruneSessions(string targetType, string targetId, string ownerUserId, int retainCount, string preserveSessionId)
    {
        IReadOnlyList<string> removed = inner.PruneSessions(targetType, targetId, ownerUserId, retainCount, preserveSessionId);
        if (removed.Count > 0) workspaceWatch.Invalidate(ownerUserId);
        return removed;
    }

    public bool TryGetSession(string sessionId, out GatewaySession? session)
        => inner.TryGetSession(sessionId, out session);

    public bool DeleteSession(string sessionId)
    {
        inner.TryGetSession(sessionId, out GatewaySession? session);
        bool deleted = inner.DeleteSession(sessionId);
        if (deleted && session is not null) workspaceWatch.Invalidate(session.OwnerUserId);
        return deleted;
    }

    public GatewaySession? CompactSession(string sessionId, string? reason = null, string? summary = null)
        => inner.CompactSession(sessionId, reason, summary);

    public GatewaySession AppendUserMessage(string sessionId, GatewayMessage userMessage, IReadOnlyList<string>? userAssetIds = null, string? userId = null)
        => NotifyUpdated(inner.AppendUserMessage(sessionId, userMessage, userAssetIds, userId));

    public GatewaySession AppendAssistantMessage(string sessionId, GatewayMessage assistantMessage, string? userId = null)
        => NotifyUpdated(inner.AppendAssistantMessage(sessionId, assistantMessage, userId));

    public GatewayMemoriesResponse GetMemories(string targetType, string targetId, string ownerUserId)
        => inner.GetMemories(targetType, targetId, ownerUserId);

    public bool DeleteMemoryFact(string factId)
        => inner.DeleteMemoryFact(factId);

    public bool UpdateMemoryFact(string factId, string title, string content, string category)
        => inner.UpdateMemoryFact(factId, title, content, category);

    public IReadOnlyList<GatewayRun> ListRuns()
        => inner.ListRuns();

    public bool TryGetRun(string runId, out GatewayRun? run)
        => inner.TryGetRun(runId, out run);

    public GatewaySession AppendMessages(string sessionId, GatewayMessage userMessage, GatewayMessage assistantMessage, IReadOnlyList<string>? userAssetIds = null, string? userId = null)
        => NotifyUpdated(inner.AppendMessages(sessionId, userMessage, assistantMessage, userAssetIds, userId));

    private GatewaySession NotifyUpdated(GatewaySession session)
    {
        workspaceWatch.NotifySessionUpdated(session);
        return session;
    }

    public GatewayRun AppendRun(string targetType, string targetId, string userId, string? sessionId, string input, string output, GatewayMetrics? metrics = null, EffectiveRunBehavior? effectiveBehavior = null, string? runId = null, string? error = null, string? traceId = null)
        => inner.AppendRun(targetType, targetId, userId, sessionId, input, output, metrics, effectiveBehavior, runId, error, traceId);

    public GatewayRun CreateInteractionRun(string targetType, string targetId, string userId, string? sessionId, string interactionId, string prompt, IReadOnlyList<string> options)
        => inner.CreateInteractionRun(targetType, targetId, userId, sessionId, interactionId, prompt, options);

    public GatewayRun? UpdateInteractionRun(string interactionId, string status, Dictionary<string, object?> output, string? error = null)
        => inner.UpdateInteractionRun(interactionId, status, output, error);
}

// Queue edits can come from another phone, the browser or a channel while the
// root is unchanged. Wake only the owning workspace and keep prompts off the watch.
internal sealed class WorkspaceQueueProjection(
    IGatewaySessionStore sessions,
    INaradWorkspaceWatchHub workspace) : ISessionTurnProjection
{
    public ValueTask<ISessionTurnSink?> PrepareAsync(QueuedSessionTurn turn, CancellationToken cancellationToken)
        => ValueTask.FromResult<ISessionTurnSink?>(null);

    public ValueTask QueueChangedAsync(QueuedSessionTurn turn, CancellationToken cancellationToken)
    {
        if (sessions.TryGetSession(turn.SessionId, out var session) && session is not null
            && session.TargetType == "agent" && session.TargetId == turn.TargetId && session.ArchivedAt is null)
            workspace.NotifySessionUpdated(session);

        return ValueTask.CompletedTask;
    }

    public ValueTask FailedAsync(QueuedSessionTurn turn, CancellationToken cancellationToken)
        => QueueChangedAsync(turn, cancellationToken);
}
