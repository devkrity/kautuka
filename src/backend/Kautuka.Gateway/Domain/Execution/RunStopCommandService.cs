using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Hitl;

using Narad.Contracts;

namespace Kautuka.Gateway.Domain.Execution;

internal enum RunStopCommandStatus
{
    Accepted,
    AlreadyRequested,
    AlreadyTerminal,
    NotFound,
}

internal sealed record RunStopCommand(
    string AgentId,
    string ThreadId,
    string RootRunId,
    string UserId,
    string Actor,
    string Channel);

internal interface IRunStopCommandService
{
    ValueTask<RunStopCommandStatus> RequestStopAsync(
        RunStopCommand command,
        CancellationToken cancellationToken);
}

/// <summary>
/// Persists the user's stop intent before waking the in-process execution cancellation path.
/// The runtime event is the command of record; <see cref="IRunStopRegistry"/> is only a signal.
/// </summary>
internal sealed class RunStopCommandService(
    IRuntimeEventHistoryReader history,
    IRuntimeEventPublisher publisher,
    IRunStopRegistry stopSignals) : IRunStopCommandService
{
    // Order accepted stops against result delivery and the terminal commit. Never
    // own this lease while waiting for the model, an approval, or a tool call.
    internal static ValueTask<IDisposable> EnterDecisionAsync(string rootRunId, CancellationToken token)
        => SessionExecutionGate.EnterAsync("run-decision\0" + rootRunId, token);

    internal static CancellationTokenSource ObserveStop(
        string? rootRunId, string? runId, IRunStopRegistry? registry, IRuntimeEventHistoryReader? resumeHistory)
    {
        // Subscribe before reading the journal. Child-specific graph commands
        // cancel only that child. Root commands also reach every active child.
        CancellationToken root = rootRunId is null ? default : registry?.GetStopToken(rootRunId) ?? default;
        CancellationToken child = runId is null || runId == rootRunId ? default : registry?.GetStopToken(runId) ?? default;
        if (rootRunId is not null && resumeHistory is not null)
        {
            foreach (NaradPersistedEvent item in resumeHistory.ReadRootHistory(rootRunId))
            {
                if (item.EventType == NaradEventTypes.RunStopRequested && item.RunId is { } stopped
                    && (stopped == rootRunId || stopped == runId))
                {
                    registry?.RegisterStop(stopped);
                    return CancellationTokenSource.CreateLinkedTokenSource(new CancellationToken(canceled: true));
                }
            }
        }
        return CancellationTokenSource.CreateLinkedTokenSource(root, child);
    }

    public async ValueTask<RunStopCommandStatus> RequestStopAsync(
        RunStopCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        IReadOnlyList<NaradPersistedEvent> rootHistory = history.ReadRootHistory(command.RootRunId);
        NaradPersistedEvent? run = rootHistory.FirstOrDefault(runtimeEvent =>
            string.Equals(runtimeEvent.RunId, command.RootRunId, StringComparison.Ordinal)
            && string.Equals(runtimeEvent.EventType, NaradEventTypes.RunStarted, StringComparison.Ordinal));
        if (run is null)
        {
            IReadOnlyList<NaradPersistedEvent> sessionHistory = history.ReadSessionHistory(
                command.AgentId,
                command.ThreadId);
            run = sessionHistory.FirstOrDefault(runtimeEvent =>
                string.Equals(runtimeEvent.RunId, command.RootRunId, StringComparison.Ordinal)
                && string.Equals(runtimeEvent.SessionId, command.ThreadId, StringComparison.Ordinal)
                && string.Equals(runtimeEvent.EventType, NaradEventTypes.RunStarted, StringComparison.Ordinal));
            if (run is null)
            {
                return RunStopCommandStatus.NotFound;
            }
        }

        if (string.Equals(command.Channel, "chat", StringComparison.Ordinal)
            && !string.Equals(run.SessionId, command.ThreadId, StringComparison.Ordinal))
        {
            return RunStopCommandStatus.NotFound;
        }

        // Resolve child targets first. Read authority again under the same
        // root lease used by delivery, since a terminal may have just won.
        string rootRunId = run.RootRunId ?? command.RootRunId;
        using IDisposable decision = await EnterDecisionAsync(rootRunId, cancellationToken).ConfigureAwait(false);
        rootHistory = history.ReadRootHistory(rootRunId);
        if (!rootHistory.Any(item => item.RunId == command.RootRunId && item.EventType == NaradEventTypes.RunStarted))
        {
            rootHistory = history.ReadSessionHistory(command.AgentId, command.ThreadId);
        }
        if (rootHistory.Any(runtimeEvent =>
            string.Equals(runtimeEvent.RunId, command.RootRunId, StringComparison.Ordinal)
            && NaradEventTypes.IsRootRunTerminalEventType(runtimeEvent.EventType)))
        {
            return RunStopCommandStatus.AlreadyTerminal;
        }

        string eventId = $"run-stop:{command.RootRunId}";
        bool alreadyRequested = rootHistory.Any(runtimeEvent =>
            (string.Equals(runtimeEvent.EventId, eventId, StringComparison.Ordinal)
                || string.Equals(runtimeEvent.EventType, NaradEventTypes.RunStopRequested, StringComparison.Ordinal))
            && string.Equals(runtimeEvent.RunId, command.RootRunId, StringComparison.Ordinal));
        if (!alreadyRequested)
        {
            var context = BuildContext(run, command.UserId, command.Channel);
            await publisher.PublishWithIdAsync(
                eventId,
                NaradEventTypes.RunStopRequested,
                // runId/rootRunId live on the Narad envelope (NaradEventContext), not the body —
                // reserved envelope keys in the body fail NaradJournalValidation and block stop.
                JsonSerializer.SerializeToElement(new JsonObject
                {
                    ["targetRunId"] = command.RootRunId,
                    ["threadId"] = command.ThreadId,
                    ["agentId"] = command.AgentId,
                    ["requestedByUserId"] = command.UserId,
                    ["actor"] = command.Actor,
                    ["channel"] = command.Channel,
                    ["reason"] = "user_requested",
                }, KautukaJsonContext.Default.JsonObject),
                context,
                cancellationToken).ConfigureAwait(false);
        }

        // This must remain after the durable append above. A request disconnect is not a stop.
        stopSignals.RegisterStop(command.RootRunId);
        return alreadyRequested ? RunStopCommandStatus.AlreadyRequested : RunStopCommandStatus.Accepted;
    }

    private static NaradEventContext BuildContext(
        NaradPersistedEvent runEvent,
        string userId,
        string channel)
    {
        string agentId = NaradStreamObservation.ReadString(runEvent, "agentId")
            ?? NaradStreamObservation.ReadBodyString(runEvent, "agentId")
            ?? "system";
        string sessionId = runEvent.SessionId;
        string runId = runEvent.RunId ?? runEvent.RootRunId
            ?? throw new InvalidOperationException($"Run event '{runEvent.EventId}' has no run id.");
        string rootRunId = runEvent.RootRunId ?? runId;
        return new NaradEventContext(
            agentId,
            sessionId,
            userId,
            runId,
            rootRunId,
            SourceChannel: channel,
            RootAgentId: agentId);
    }
}
