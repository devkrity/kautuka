using System.Globalization;
using System.Text.Json;
using System.Threading.Channels;

using Microsoft.Extensions.AI;

using Narad.Contracts;

namespace Kautuka.Gateway.Domain.Execution;

/// <summary>
/// Ambient publisher so the long-lived chat client can emit Narad
/// <c>progress.recorded</c> facts for each provider generation without taking a
/// run-scoped writer in <see cref="AgentRuntimeFactory"/>.
/// </summary>
internal static class ModelTurnProgressContext
{
    private static readonly AsyncLocal<Scope?> current = new();

    public static IDisposable Begin(
        IRuntimeEventPublisher publisher,
        NaradEventContext context,
        ChannelWriter<NaradPersistedEvent>? streamWriter = null,
        Func<ValueTask>? completeDeltas = null,
        Action<ModelTurnTiming>? observe = null)
    {
        ArgumentNullException.ThrowIfNull(publisher);
        ArgumentNullException.ThrowIfNull(context);
        Scope? prior = current.Value;
        current.Value = new Scope(publisher, context, streamWriter, completeDeltas, observe);
        return new Restore(prior);
    }

    public static void Observe(ModelTurnTiming timing) => current.Value?.Observe?.Invoke(timing);

    public static bool IsActive => current.Value is not null;

    // MEAI represents an unknown function as an ordinary string result. Require both
    // the framework diagnostic and absence from this request's catalog. A registered
    // tool returning the same text is still an ordinary result.
    public static bool IsMissingFunction(string name, object? result)
        => result is string text && text == $"Error: Requested function \"{name}\" not found."
            && current.Value is { } scope && scope.Tools?.Any(tool =>
                string.Equals(tool.Name, name, StringComparison.OrdinalIgnoreCase)) != true;

    public static async Task RecordCompactionAsync(CancellationToken ct)
    {
        if (current.Value is not { } scope || scope.CompactionReported) return;
        scope.CompactionReported = true;
        await scope.PublishAsync($"compaction:{scope.Context.RunId}", "Context compacted", "completed",
            "Older tool exchanges were shortened for this request. Saved history is unchanged.", null, ct,
            category: "context.compaction").ConfigureAwait(false);
    }

    public static async Task RecordTurnStartedAsync(IList<AITool>? tools, CancellationToken cancellationToken)
    {
        Scope? scope = current.Value;
        if (scope is null)
        {
            return;
        }

        scope.Tools = tools;
        await scope.PublishAsync(
            BuildProgressId(scope.Context.RunId, ++scope.Ordinal),
            BuildLabel(scope.Context.ParentRunId, scope.Ordinal),
            "active",
            detail: null,
            usage: null,
            cancellationToken,
            started: true).ConfigureAwait(false);
    }

    public static async Task RecordTurnFinishedAsync(
        string status,
        ModelTurnToolCallSnapshot toolCalls,
        int tokenIn = 0,
        int tokenOut = 0,
        CancellationToken cancellationToken = default)
    {
        Scope? scope = current.Value;
        string? progressId = scope?.ActiveProgressId;
        string? label = scope?.ActiveLabel;
        if (scope is null || string.IsNullOrWhiteSpace(progressId) || label is null)
        {
            return;
        }

        // A provider can finish inside MoveNext before the agent emits the next tool boundary.
        if (scope.CompleteDeltas is not null)
            await scope.CompleteDeltas().ConfigureAwait(false);

        scope.ActiveProgressId = null;
        scope.ActiveLabel = null;
        JsonElement? usage = tokenIn > 0 || tokenOut > 0
            ? NaradEventBodies.Usage(tokenIn, tokenOut)
            : null;
        await scope.PublishAsync(
            progressId,
            label,
            status,
            BuildDetail(toolCalls),
            usage,
            cancellationToken).ConfigureAwait(false);
    }

    internal static string BuildProgressId(string runId, long ordinal)
        => string.Create(CultureInfo.InvariantCulture, $"agent-turn:{runId}:{ordinal}");

    internal static string BuildLabel(string? parentRunId, long ordinal)
    {
        string prefix = string.IsNullOrWhiteSpace(parentRunId) ? "Agent turn" : "Nested agent turn";
        return string.Create(CultureInfo.InvariantCulture, $"{prefix} {ordinal}");
    }

    internal static string BuildDetail(ModelTurnToolCallSnapshot toolCalls)
    {
        if (toolCalls.UniqueToolSummaries.Count == 0)
        {
            return "no tool calls";
        }

        string names = string.Join(", ", toolCalls.UniqueToolSummaries);
        string unique = toolCalls.UniqueToolSummaries.Count == 1
            ? "1 tool call"
            : string.Create(CultureInfo.InvariantCulture, $"{toolCalls.UniqueToolSummaries.Count} tool calls");
        if (toolCalls.StreamedCount <= toolCalls.UniqueToolSummaries.Count)
        {
            return unique + ": " + names;
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{unique}: {names} [streamed {toolCalls.StreamedCount}]");
    }

    private sealed class Scope(
        IRuntimeEventPublisher publisher,
        NaradEventContext context,
        ChannelWriter<NaradPersistedEvent>? streamWriter,
        Func<ValueTask>? completeDeltas,
        Action<ModelTurnTiming>? observe)
    {
        public NaradEventContext Context { get; } = context;
        public Func<ValueTask>? CompleteDeltas { get; } = completeDeltas;

        public Action<ModelTurnTiming>? Observe { get; } = observe;
        public IList<AITool>? Tools { get; set; }
        public int Ordinal;
        public bool CompactionReported { get; set; }

        public string? ActiveProgressId { get; set; }

        public string? ActiveLabel { get; set; }

        [System.Diagnostics.CodeAnalysis.SuppressMessage(
            "Design",
            "CA1031:Do not catch general exception types",
            Justification = "Turn progress is observational; a journal failure must not fail the model request.")]
        public async Task PublishAsync(
            string progressId,
            string label,
            string status,
            string? detail,
            JsonElement? usage,
            CancellationToken cancellationToken,
            bool started = false,
            string category = NaradProgressCategories.AgentTurn)
        {
            try
            {
                NaradAuthorityEventDraft draft = NaradAuthorityEventDraftFactory.CreateNew(
                    NaradEventTypes.ProgressRecorded,
                    NaradEventBodies.ProgressRecorded(
                        progressId,
                        category,
                        label,
                        status,
                        "public",
                        detail,
                        usage),
                    Context);
                NaradPersistedEvent persisted = started
                    ? await publisher.PublishModelTurnStartAsync(draft, Context, cancellationToken).ConfigureAwait(false)
                    : await publisher.PublishAsync(draft, Context, cancellationToken).ConfigureAwait(false);
                if (started)
                {
                    JsonElement body = NaradPersistedEventReader.ParseBody(persisted);
                    ActiveProgressId = body.GetProperty("progressId").GetString();
                    ActiveLabel = body.GetProperty("label").GetString();
                }
                if (streamWriter is not null)
                {
                    await streamWriter.WriteAsync(persisted, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _ = ex;
            }
        }
    }

    private sealed class Restore(Scope? prior) : IDisposable
    {
        private bool disposed;

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            current.Value = prior;
        }
    }
}

internal readonly record struct ModelTurnToolCallSnapshot(
    int StreamedCount,
    IReadOnlyList<string> UniqueToolSummaries);

internal readonly record struct ModelTurnTiming(long ElapsedMs, long? FirstReasoningMs, long? FirstTextMs,
    long? FirstToolMs, bool ReachedLength, int InputTokens, int OutputTokens)
{
    public void Record(System.Diagnostics.Activity? run)
    {
        if (run?.IsAllDataRequested != true) return;
        var tags = new System.Diagnostics.ActivityTagsCollection
        {
            ["duration_ms"] = ElapsedMs,
            ["length_limit"] = ReachedLength,
            ["input_tokens"] = InputTokens,
            ["output_tokens"] = OutputTokens,
        };
        if (FirstReasoningMs.HasValue) tags["first_reasoning_ms"] = FirstReasoningMs.Value;
        if (FirstTextMs.HasValue) tags["first_text_ms"] = FirstTextMs.Value;
        if (FirstToolMs.HasValue) tags["first_tool_ms"] = FirstToolMs.Value;
        run.AddEvent(new System.Diagnostics.ActivityEvent("model.turn", tags: tags));
    }
}
