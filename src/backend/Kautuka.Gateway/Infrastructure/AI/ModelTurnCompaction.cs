using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Sessions;

using Microsoft.Agents.AI.Compaction;
using Microsoft.Extensions.AI;

namespace Kautuka.Gateway.Infrastructure.AI;

/// <summary>Bound the provider view without rewriting the session or the function loop's history.</summary>
internal sealed partial class ModelTurnCompaction(SessionContextLimits limits, MemorySettings memory, ILogger? logger = null,
    Func<bool>? isSuspended = null)
{
    private bool? suspended;
    private int lastEstimate;
    private int lastTools;
    private int correction;
    private bool calibrated;
    private int prompt;

    internal Action<int>? SavePromptEstimate { get; set; }

    public void Observe(int inputTokens)
    {
        if (inputTokens <= 0) return;
        correction = Math.Max(0, inputTokens - lastEstimate);
        calibrated = true;
        // Admission for the next run must include tools disclosed during this run.
        SavePromptEstimate?.Invoke(prompt + correction);
        if (logger is not null) LogActual(logger, lastEstimate, inputTokens);
    }

    public async ValueTask<IEnumerable<ChatMessage>> PrepareAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options, CancellationToken ct)
    {
        var input = messages as IReadOnlyList<ChatMessage> ?? messages.ToArray();
        int instructions = SessionContextEstimator.EstimateTextTokens(options?.Instructions);
        int tools = SessionContextEstimator.EstimateTools(options?.Tools);
        prompt = instructions + tools;

        // ConnectorImageChatClient appends a transient image-only user message. Count it
        // in the budget but don't let it start a new MAF turn and evict the actual request.
        bool hasPreview = input.Count > 1 && input[^2].Role == ChatRole.Tool && input[^1].Role == ChatRole.User
            && input[^1].Contents.Count > 0 && input[^1].Contents.All(static c => c is DataContent);
        int preview = hasPreview ? SessionContextEstimator.EstimateMessageTokens(input[^1], memory) : 0;
        var history = hasPreview ? input.Take(input.Count - 1).ToArray() : input;
        int Estimate(IEnumerable<ChatMessage> list) => SessionContextEstimator.Measure(list).Estimate(memory, prompt + preview);
        var size = SessionContextEstimator.Measure(history);
        lastEstimate = size.Estimate(memory, prompt + preview);
        // The baseline uses four UTF-8 bytes per token. Allow three on a cold request
        // and on newly disclosed schemas until provider usage calibrates the estimate.
        int delta = Math.Max(0, tools - lastTools);
        int Margin(int estimate) => calibrated ? correction + delta / 3 : estimate / 3;
        int margin = Margin(lastEstimate);
        lastTools = tools;
        long before = (long)lastEstimate + margin;
        int reserve = Math.Max(limits.WindowTokens / 16, options?.MaxOutputTokens ?? 0);
        int ceiling = limits.WindowTokens - reserve;
        int target = Math.Min(limits.ThresholdTokens, ceiling);
        if (logger is not null) LogBudget(logger, instructions, tools, size.TextTokens, size.ImageCount, preview, margin, target);
        if (before < target || AgentChatService.ReadOpenToolCallIds(history).Count != 0)
            return input;

        bool Fits(IEnumerable<ChatMessage> list)
        {
            int estimate = Estimate(list);
            return (long)estimate + Margin(estimate) < target;
        }
        IReadOnlyList<ChatMessage> reduced = history;
        if (suspended ??= isSuspended?.Invoke() ?? false) return input;
        // Keep original files in the session. Under pressure omit prior image bytes
        // from this provider request only, preserving text, metadata and the latest user input.
        reduced = WithoutPriorImages(history);
        if (!Fits(reduced))
        {
            var strategy = new ToolResultCompactionStrategy(CompactionTriggers.Always, minimumPreservedGroups: 1,
                target: index => Fits(index.GetIncludedMessages()))
            {
                ToolCallFormatter = static group => "[Earlier tool exchange omitted: " + string.Join(", ",
                    group.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Select(c => c.Name)) + "]",
            };
            reduced = (await CompactionProvider.CompactAsync(strategy, reduced, logger, ct).ConfigureAwait(false)).ToArray();
        }
        if (!Fits(reduced))
        {
            var window = new SlidingWindowCompactionStrategy(CompactionTriggers.Always, minimumPreservedTurns: 1,
                target: index => Fits(index.GetIncludedMessages()));
            reduced = (await CompactionProvider.CompactAsync(window, reduced, logger, ct).ConfigureAwait(false)).ToArray();
        }
        int after = Estimate(reduced);
        // Recompute the cold margin after trimming. Never send an oversized protected
        // request or cut a function call away from its result.
        long projected = (long)after + Margin(after);
        if (projected > ceiling)
            throw new ModelToolCallException("context_budget_exceeded", RunFailureNotice.For("context_budget_exceeded"));
        if (after >= lastEstimate) return input;
        lastEstimate = after;
        if (logger is not null) LogReduced(logger, before, projected, target);
        await ModelTurnProgressContext.RecordCompactionAsync(ct).ConfigureAwait(false);
        return hasPreview ? reduced.Append(input[^1]) : reduced;
    }

    private static IReadOnlyList<ChatMessage> WithoutPriorImages(IReadOnlyList<ChatMessage> history)
    {
        ChatMessage[]? copy = null;
        bool latest = true;
        for (int i = history.Count - 1; i >= 0; i--)
        {
            var message = history[i];
            if (message.Role != ChatRole.User) continue;
            if (latest)
            {
                latest = false;
                continue;
            }
            static bool IsImage(AIContent c) => c is DataContent d && d.MediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase);
            if (!message.Contents.Any(IsImage)) continue;
            copy ??= [.. history];
            var view = message.Clone();
            view.RawRepresentation = null;
            view.Contents = [.. message.Contents.Where(static c => !IsImage(c)), new TextContent("[Earlier image omitted]")];
            copy[i] = view;
        }
        return copy ?? history;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Model turn context reduced from {Before} to {After} estimated tokens at threshold {Threshold}.")]
    private static partial void LogReduced(ILogger logger, long before, long after, int threshold);

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Turn budget: instructions {Instructions}, schemas {Schemas}, history {History}, images {Images}, preview {Preview}, margin {Margin}, target {Target}.")]
    private static partial void LogBudget(ILogger logger, int instructions, int schemas, long history, long images, int preview, int margin, int target);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Turn input: estimated {Estimated}, provider {Actual}.")]
    private static partial void LogActual(ILogger logger, int estimated, int actual);
}
