using System.Diagnostics;
using System.Runtime.CompilerServices;

using Kautuka.Gateway.Domain.Execution;

using Microsoft.Extensions.AI;

namespace Kautuka.Gateway.Infrastructure.AI;

/// <summary>
/// Emits one Narad agent-turn progress fact per inner <see cref="IChatClient"/>
/// request. Must sit inside MAF function-invocation middleware so HITL conversion
/// happens after the generation completes.
/// </summary>
internal sealed class ModelTurnProgressChatClient(IChatClient inner, ModelTurnCompaction? compaction = null) : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> chatMessages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (compaction is not null)
            chatMessages = await compaction.PrepareAsync(chatMessages, options, cancellationToken).ConfigureAwait(false);
        if (compaction is null && !ModelTurnProgressContext.IsActive)
        {
            return await base.GetResponseAsync(chatMessages, options, cancellationToken).ConfigureAwait(false);
        }

        await ModelTurnProgressContext.RecordTurnStartedAsync(options?.Tools, cancellationToken).ConfigureAwait(false);
        string status = "failed";
        var stats = new ToolCallStats();
        try
        {
            ChatResponse response = await base.GetResponseAsync(chatMessages, options, cancellationToken)
                .ConfigureAwait(false);
            stats.FinishReason = response.FinishReason;
            stats.Observe(response.Messages.SelectMany(static message => message.Contents));
            stats.ObserveUsage(response.Usage);
            status = "completed";
            return response;
        }
        catch (OperationCanceledException)
        {
            status = "cancelled";
            throw;
        }
        finally
        {
            compaction?.Observe(stats.TokenIn);
            ModelTurnProgressContext.Observe(stats.Timing());
            await ModelTurnProgressContext.RecordTurnFinishedAsync(
                    status,
                    stats.ToSnapshot(),
                    stats.TokenIn,
                    stats.TokenOut,
                    CancellationToken.None)
                .ConfigureAwait(false);
        }
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> chatMessages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (compaction is not null)
            chatMessages = await compaction.PrepareAsync(chatMessages, options, cancellationToken).ConfigureAwait(false);
        if (compaction is null && !ModelTurnProgressContext.IsActive)
        {
            await foreach (ChatResponseUpdate update in base.GetStreamingResponseAsync(
                chatMessages, options, cancellationToken).ConfigureAwait(false))
            {
                yield return update;
            }

            yield break;
        }

        await ModelTurnProgressContext.RecordTurnStartedAsync(options?.Tools, cancellationToken).ConfigureAwait(false);
        string status = "failed";
        var stats = new ToolCallStats();
        try
        {
            await foreach (ChatResponseUpdate update in base.GetStreamingResponseAsync(
                chatMessages, options, cancellationToken).ConfigureAwait(false))
            {
                stats.FinishReason = update.FinishReason ?? stats.FinishReason;
                stats.Observe(update.Contents);
                yield return update;
            }

            status = "completed";
        }
        finally
        {
            if (status != "completed")
            {
                status = cancellationToken.IsCancellationRequested ? "cancelled" : "failed";
            }

            compaction?.Observe(stats.TokenIn);
            ModelTurnProgressContext.Observe(stats.Timing());
            await ModelTurnProgressContext.RecordTurnFinishedAsync(
                    status,
                    stats.ToSnapshot(),
                    stats.TokenIn,
                    stats.TokenOut,
                    CancellationToken.None)
                .ConfigureAwait(false);
        }
    }

    private sealed class ToolCallStats
    {
        private readonly long started = Stopwatch.GetTimestamp();
        private long? firstReasoning, firstText, firstTool;
        public ChatFinishReason? FinishReason { get; set; }
        private long ElapsedMs => (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        public ModelTurnTiming Timing() => new(ElapsedMs, firstReasoning, firstText, firstTool,
            FinishReason == ChatFinishReason.Length, TokenIn, TokenOut);

        private readonly List<string> uniqueSummaries = [];
        private readonly HashSet<string> uniqueKeys = new(StringComparer.Ordinal);

        public int StreamedCount { get; private set; }

        public int TokenIn { get; private set; }

        public int TokenOut { get; private set; }

        public void Observe(IEnumerable<AIContent> contents)
        {
            foreach (AIContent content in contents)
            {
                if (content is TextReasoningContent { Text.Length: > 0 }) firstReasoning ??= ElapsedMs;
                if (content is TextContent { Text.Length: > 0 }) firstText ??= ElapsedMs;
                if (content is UsageContent usage)
                {
                    ObserveUsage(usage.Details);
                    continue;
                }

                if (content is not FunctionCallContent functionCall)
                {
                    continue;
                }

                firstTool ??= ElapsedMs;
                StreamedCount++;
                string key = string.IsNullOrWhiteSpace(functionCall.CallId)
                    ? "name:" + functionCall.Name
                    : "id:" + functionCall.CallId;
                if (uniqueKeys.Add(key))
                {
                    uniqueSummaries.Add(functionCall.Name);
                }
            }
        }

        public void ObserveUsage(UsageDetails? usage)
        {
            if (usage is null)
            {
                return;
            }

            if (usage.InputTokenCount is long input)
            {
                TokenIn = (int)input;
            }

            if (usage.OutputTokenCount is long output)
            {
                TokenOut = (int)output;
            }
        }

        public ModelTurnToolCallSnapshot ToSnapshot()
            => new(StreamedCount, uniqueSummaries.ToArray());
    }
}
