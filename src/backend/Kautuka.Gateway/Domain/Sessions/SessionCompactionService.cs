using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Stores;
using Kautuka.NetworkAccess.Client;

using Microsoft.Agents.AI.Compaction;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;

namespace Kautuka.Gateway.Domain.Sessions;

internal enum CompactionStatus { Applied, Unchanged, Busy, Failed, Missing }

internal sealed record SessionCompactionResult(CompactionStatus Status, string Message, GatewaySession? Session = null);

internal interface ISessionCompactionService
{
    ValueTask<SessionCompactionResult> CompactManualAsync(string sessionId, CancellationToken cancellationToken, string? commandText = null);
    ValueTask<GatewaySession> AutoCompactUnderLeaseAsync(GatewaySession session, int threshold, int upcomingTokens, CancellationToken cancellationToken);
}

internal sealed class SessionCompactionService(
    IGatewaySessionStore sessionStore,
    IPlatformConfigurationProvider configProvider,
    KautukaAiClientFactory aiClientFactory,
    MafSessionStore mafSessionStore,
    IGatewayApprovalStore approvals,
    GatewayState state,
    ILogger<SessionCompactionService> logger) : ISessionCompactionService
{
    public async ValueTask<SessionCompactionResult> CompactManualAsync(string sessionId, CancellationToken cancellationToken, string? commandText = null)
    {
        if (!sessionStore.TryGetSession(sessionId, out GatewaySession? session) || session is null)
            return new(CompactionStatus.Missing, "Session not found.");

        bool canCompact = HelperRunScope.TryAcquireRoot(out HelperRunScope? admission);
        using HelperRunScope? runLease = admission;
        if (!canCompact)
            return new(CompactionStatus.Busy, "Wait for Gateway maintenance to finish, then compact again.");
        runLease?.Enter();
        using IDisposable? lease = SessionExecutionGate.TryEnter($"{session.TargetId}:{session.Id}");
        if (lease is null) return new(CompactionStatus.Busy, "Wait for the current reply to finish, then compact again.");
        if (!sessionStore.TryGetSession(sessionId, out session) || session is null)
            return new(CompactionStatus.Missing, "Session not found.");
        if (approvals.HasPendingToolApproval(session.Id))
            return new(CompactionStatus.Busy, "Answer the pending approval, then compact again.");
        if (HasActiveRun(session))
            return new(CompactionStatus.Busy, "Wait for the current reply to finish, then compact again.");

        SessionCompactionResult result = await CompactAsync(session, "manual", cancellationToken).ConfigureAwait(false);
        if (commandText is not null && result.Status == CompactionStatus.Applied)
        {
            string now = DateTimeOffset.UtcNow.ToString("O");
            sessionStore.AppendMessages(sessionId,
                new GatewayMessage($"msg-{Guid.NewGuid():N}", "user", commandText, now, false, null, null),
                new GatewayMessage($"msg-{Guid.NewGuid():N}", "assistant", result.Message, now, true, null, null));
        }
        return result;
    }

    private bool HasActiveRun(GatewaySession session)
        => state.AgentDefinitionStore.HasActiveRunForSession(state.AgentDefinitionStore.GetStorageLocatorKey(session.TargetId), session.Id);

    public async ValueTask<GatewaySession> AutoCompactUnderLeaseAsync(GatewaySession session, int threshold, int upcomingTokens, CancellationToken cancellationToken)
    {
        int historyTokens = mafSessionStore.EstimateContextTokens(session, configProvider.GetCurrent().Memory.InjectionTokenBudget);
        if ((long)historyTokens + upcomingTokens < threshold || approvals.HasPendingToolApproval(session.Id) || HasActiveRun(session))
            return session;
        return (await CompactAsync(session, "auto-threshold", cancellationToken).ConfigureAwait(false)).Session ?? session;
    }

    private async ValueTask<SessionCompactionResult> CompactAsync(GatewaySession session, string reason, CancellationToken cancellationToken)
    {
        JsonElement? saved = await mafSessionStore.LoadAsync(session.Id, cancellationToken).ConfigureAwait(false);
        PlatformConfiguration config = configProvider.GetCurrent();
        if (saved is null || !MafSessionStore.TryGetHistory(saved.Value, out JsonElement history))
            return new(CompactionStatus.Unchanged, "There are no older exchanges to compact.", session);

        ChatMessage[] messages = history.Deserialize(KautukaJsonContext.Default.ChatMessageArray)!;
        // An exchange begins at a user message. Its assistant/tool loop can contain any number of messages.
        int boundary = messages.Select((message, index) => (message, index))
            .Where(pair => pair.message.Role == ChatRole.User)
            .TakeLast(config.Memory.CompactionRecentExchanges).Select(pair => pair.index).FirstOrDefault();
        ChatMessage[] older = messages[..boundary];
        if (!older.Any(message => message.Role != ChatRole.System && !IsSummary(message)))
            return new(CompactionStatus.Unchanged, "There are no older exchanges to compact.", session);

        string? modelId = config.Memory.SessionCompactionModelId ?? config.Agents.FirstOrDefault(agent => agent.Id == session.TargetId)?.ModelId;
        ModelDefinition? model = config.Models.FirstOrDefault(item => string.Equals(item.Id, modelId, StringComparison.OrdinalIgnoreCase));
        ProviderDefinition? provider = config.Providers.FirstOrDefault(item => string.Equals(item.Id, model?.ProviderId, StringComparison.OrdinalIgnoreCase));
        const string failure = "Could not summarize the older exchanges. The conversation history was kept.";
        if (provider is null || model is null) return new(CompactionStatus.Failed, failure, session);

        ChatMessage? summary;
        ChatMessage[] reduced;
        string displaySummary;
        try
        {
            using IDisposable scope = NetworkAccessContext.BeginScope(userId: session.OwnerUserId, agentId: session.TargetId, purpose: "session-compaction", service: "ai-model");
            IChatClient? client = await aiClientFactory.TryCreateAsync(provider, model.ModelName, cancellationToken).ConfigureAwait(false);
            if (client is null) return new(CompactionStatus.Failed, failure, session);
            using var bounded = new SummaryClient(client, config.Memory.CompactionSummaryTokens);
            var strategy = new SummarizationCompactionStrategy(bounded, static _ => true, minimumPreservedGroups: 0);
            reduced = (await CompactionProvider.CompactAsync(strategy, older, logger, cancellationToken).ConfigureAwait(false)).ToArray();
            summary = reduced.SingleOrDefault(IsSummary);
            if (summary is null || string.IsNullOrWhiteSpace(bounded.SummaryText)) return new(CompactionStatus.Failed, failure, session);
            displaySummary = bounded.SummaryText;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            SessionCompactionServiceLog.SummarizationFailed(logger, ex, session.Id);
            return new(CompactionStatus.Failed, failure, session);
        }

        // Copy untouched messages from their original JSON, including provider-specific content.
        var replacement = new JsonArray();
        foreach (ChatMessage retained in reduced)
        {
            replacement.Add(ReferenceEquals(retained, summary)
                ? JsonSerializer.SerializeToNode(summary, KautukaJsonContext.Default.ChatMessage)
                : JsonNode.Parse(history[Array.IndexOf(older, retained)].GetRawText()));
        }
        for (int i = boundary; i < messages.Length; i++) replacement.Add(JsonNode.Parse(history[i].GetRawText()));
        try
        {
            if (!await mafSessionStore.ReplaceHistoryAsync(session.Id, replacement, cancellationToken).ConfigureAwait(false))
                return new(CompactionStatus.Missing, "Session not found.");
        }
        catch (SqliteException ex)
        {
            SessionCompactionServiceLog.HistoryWriteFailed(logger, ex, session.Id);
            return new(CompactionStatus.Failed, "Could not save the compacted conversation. The original history was kept.", session);
        }

        GatewaySession? compacted;
        try
        {
            compacted = sessionStore.CompactSession(session.Id, reason, displaySummary);
        }
        catch (SqliteException ex)
        {
            SessionCompactionServiceLog.MetadataWriteFailed(logger, ex, session.Id);
            compacted = session with { Compacted = true, CompactSummary = displaySummary };
        }
        return new(CompactionStatus.Applied, "Session compacted. Recent exchanges were kept in full.", compacted);
    }

    internal static bool IsCommand(string text)
        => text.AsSpan().TrimStart().StartsWith("/compact", StringComparison.OrdinalIgnoreCase);

    private static bool IsSummary(ChatMessage message)
        => message.AdditionalProperties?.ContainsKey(HelperSessionHistory.SummaryKey) == true;

    private sealed class SummaryClient(IChatClient inner, int maxTokens) : DelegatingChatClient(inner)
    {
        public string? SummaryText { get; private set; }

        public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            ChatOptions bounded = options?.Clone() ?? new ChatOptions();
            bounded.MaxOutputTokens = maxTokens;
            ChatResponse response = await base.GetResponseAsync(messages, bounded, cancellationToken).ConfigureAwait(false);
            SummaryText = response.Text;
            return response;
        }
    }
}

internal static partial class SessionCompactionServiceLog
{
    [LoggerMessage(EventId = 7015, Level = LogLevel.Warning, Message = "Could not replace the conversation history for {SessionId}.")]
    public static partial void HistoryWriteFailed(ILogger logger, Exception exception, string sessionId);

    [LoggerMessage(EventId = 7014, Level = LogLevel.Warning, Message = "Compacted MAF history for {SessionId}; display metadata could not be updated.")]
    public static partial void MetadataWriteFailed(ILogger logger, Exception exception, string sessionId);

    [LoggerMessage(EventId = 7013, Level = LogLevel.Warning, Message = "Session summary generation failed for {SessionId}.")]
    public static partial void SummarizationFailed(ILogger logger, Exception exception, string sessionId);
}
