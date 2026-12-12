using System.Text.Json;

using Kautuka.Gateway.Domain.Stores;
using Kautuka.Gateway.Domain.Memory;

using Narad.Contracts;

namespace Kautuka.Gateway.Domain.Execution;

internal sealed partial class ChatGatewayService
{
    private async ValueTask<NaradPersistedEvent> PublishCompactAsync(
        string eventType,
        JsonElement body,
        NaradEventContext context,
        CancellationToken cancellationToken)
    {
        NaradAuthorityEventDraft draft = NaradAuthorityEventDraftFactory.CreateNew(eventType, body, context);
        return await runtimeEventPublisher.PublishAsync(draft, context, cancellationToken).ConfigureAwait(false);
    }

    private async Task<List<NaradPersistedEvent>> SaveExplicitMemoryAsync(GatewaySession session, string message, string? note,
        string? requestedRunId, string? requestedMessageId, string? source, CancellationToken ct)
    {
        string runId = requestedRunId ?? Guid.NewGuid().ToString("N");
        string userMessageId = requestedMessageId ?? NaradEventBodies.BuildUserMessageId(runId, runId);
        string assistantId = NaradEventBodies.BuildAssistantMessageId(runId, runId);
        using var lease = await SessionExecutionGate.EnterAsync($"{session.TargetId}:{session.Id}", ct).ConfigureAwait(false);
        string response;
        sessions.TryGetSession(session.Id, out var latest);
        int original = latest is null ? -1 : ReferencedMemory.OriginalTurn(latest.Messages, userMessageId);
        ReferencedMemory.Resolution? resolution = null;
        if (note is null || ReferencedMemory.IsReference(message, note))
        {
            if (latest?.OwnerUserId == session.OwnerUserId && latest.TargetId == session.TargetId)
            {
                // A redelivery must resolve against the original exchange.
                if (original >= 0) latest = latest with { Messages = latest.Messages.Take(original).ToArray() };
                if (original >= 0 || latest.Messages.Count == session.Messages.Count
                    && (latest.Messages.Count == 0 || latest.Messages[^1].Id == session.Messages[^1].Id))
                    resolution = ReferencedMemory.Resolve(latest, note ?? message, followUp: note is null, eventHistory);
            }
            resolution ??= new(null, ReferencedMemory.Missing);
            note = resolution.Selected?.Text;
        }
        if (resolution?.Reply is string clarification) response = clarification;
        else if (string.IsNullOrEmpty(note)) response = "What would you like me to remember?";
        else if (note.Length > 4000) response = "Please keep your note to 4,000 characters.";
        else
        {
            var fact = ExplicitMemory.CreateFact(session.TargetId, session.OwnerUserId, session.Id, userMessageId, note);
            if (resolution?.Selected is { } observation)
                fact = fact with { Source = observation.Source, Title = observation.Label, SubjectKey = null, SourceQuote = null };
            if (state.SaveExplicitNote(fact))
            {
                response = "Saved. You can edit or delete this note in Memories.";
                if (state.MemoryStore.TryGet(fact.Id, out var saved) && saved is not null)
                {
                    memoryEmbeddingService.EnqueuePersistFacts("agent", session.TargetId, [saved]);
                    if (saved.Source.StartsWith(ReferencedMemory.SourcePrefix, StringComparison.Ordinal))
                        response = $"Saved “{saved.Content}” from {saved.Title}. You can edit or delete it in Memories.";
                }
            }
            else response = "This note was already deleted. Send it again if you want to save it.";
        }
        string now = DateTimeOffset.UtcNow.ToString("O");
        if (original < 0) sessions.AppendMessages(session.Id,
            new GatewayMessage(userMessageId, "user", message, now, false, null, null, Source: source),
            new GatewayMessage(assistantId, "assistant", response, now, false, null, null, Source: resolution?.Choices == true ? ReferencedMemory.ChoiceSource : null), userId: session.OwnerUserId);
        var context = new NaradEventContext(session.TargetId, session.Id, session.OwnerUserId, runId, runId, SourceChannel: source ?? "chat");
        (string Type, JsonElement Body)[] reply = [
            (NaradEventTypes.RunStarted, NaradEventBodies.RunStarted(source ?? "chat")),
            (NaradEventTypes.MessageUserRecorded, NaradEventBodies.MessageUserRecorded(userMessageId, message)),
            (NaradEventTypes.MessageTextStarted, NaradEventBodies.MessageTextStarted(assistantId)),
            (NaradEventTypes.MessageTextDelta, NaradEventBodies.MessageTextDelta(assistantId, response)),
            (NaradEventTypes.MessageTextCompleted, NaradEventBodies.MessageTextCompleted(assistantId)),
            (NaradEventTypes.RunFinished, NaradEventBodies.RunFinished(response: response))
        ];
        // Finish the short durable acknowledgement even if the reader disconnects after the commit.
        var events = new List<NaradPersistedEvent>(reply.Length);
        foreach (var (type, body) in reply)
            events.Add(await PublishCompactAsync(type, body, context, CancellationToken.None).ConfigureAwait(false));
        return events;
    }

    private static bool IsTerminalOrPaused(string eventType)
        => eventType is NaradEventTypes.RunFinished
            or NaradEventTypes.RunError
            or NaradEventTypes.RunCancelled
            or NaradEventTypes.RunPaused;

    private static GatewayChatStreamDone ResolveStreamTerminalDone(
        NaradPersistedEvent persistedEvent,
        string targetType,
        string targetId,
        string sessionId)
    {
        // Narad run.finished / run.error / run.paused bodies are authority vocabularies, not a
        // legacy GatewayChatStreamDone envelope. Deserializing run.finished as StreamDone (which
        // expected Result.TargetType/TargetId) left those fields empty after Narad cutover and
        // crashed AppendRun with "Runtime sessions must target an agent."
        // Always rebuild chat-result shape from the request context + stamped response text.
        return NaradStreamObservation.BuildTerminalDone(persistedEvent, targetType, targetId, sessionId);
    }

    private static void TryRecordPausedToolCallStarted(
        NaradPersistedEvent persistedEvent,
        string targetId,
        List<GatewayToolCall> pausedOpenToolCalls)
    {
        if (!string.Equals(persistedEvent.EventType, NaradEventTypes.ToolCallStarted, StringComparison.Ordinal))
        {
            return;
        }

        JsonElement body = NaradPersistedEventReader.ParseBody(persistedEvent);
        string? toolCallId = NaradPersistedEventReader.String(body, "toolCallId");
        if (string.IsNullOrWhiteSpace(toolCallId))
        {
            return;
        }

        string toolName = NaradPersistedEventReader.String(body, "toolName") ?? string.Empty;
        string argumentsJson = body.TryGetProperty("args", out JsonElement argsElement)
            ? argsElement.GetRawText()
            : "{}";
        string actionKind = NaradPersistedEventReader.String(body, "executor") ?? "mcp";
        if (pausedOpenToolCalls.Any(call => string.Equals(call.ToolCallId, toolCallId, StringComparison.Ordinal)))
        {
            return;
        }

        pausedOpenToolCalls.Add(new GatewayToolCall(
            toolCallId,
            toolName,
            targetId,
            argumentsJson,
            null,
            "calling",
            actionKind));
    }

    private static bool ReadBooleanProperty(JsonElement body, string propertyName)
        => body.TryGetProperty(propertyName, out JsonElement value)
            && value.ValueKind == JsonValueKind.True;

    private ToolApprovalResponseInfo ResolveApprovalContinuationResponse(
        string sessionId,
        ToolApprovalResponseInfo approvalResponse,
        out RunWaitState? waitState)
    {
        waitState = PackedToolApproval.FindActiveParentWaitForToolResult(runWaitStateStore, sessionId, approvalResponse);
        if (waitState is not null)
        {
            return approvalResponse;
        }

        waitState = PackedToolApproval.FindActiveWait(
            runWaitStateStore,
            approvalResponse.RequestId,
            approvalResponse.ContinuationRunId);
        if (waitState is null)
        {
            return approvalResponse;
        }

        GatewayToolApprovalRequest? saved = approvalStore.GetById(approvalResponse.RequestId);
        if (saved is null || saved.Decision is null || waitState.SessionId != sessionId || saved.SessionId != sessionId
            || saved.AgentId != waitState.AgentId || saved.RunId != waitState.RunId
            || saved.ToolCallId != approvalResponse.ToolCallId || saved.ToolName != approvalResponse.ToolName
            || saved.ArgumentsJson != approvalResponse.ArgumentsJson
            || (saved.Decision is "approved" or "auto_approved") != approvalResponse.Approved)
        {
            throw new InvalidOperationException("The approval does not match the saved tool call.");
        }

        ToolApprovalResponseInfo withContinuation = approvalResponse with { ContinuationRunId = waitState.ContinuationRunId };
        return PackedToolApproval.AttachPackResponses(approvalStore, waitState, withContinuation);
    }
}
