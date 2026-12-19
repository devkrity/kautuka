using System.Text.Json;

using Narad.Contracts;

namespace Kautuka.Gateway.Domain.Execution;

internal static class AgentToolCallReplayGuard
{
    internal static bool RepeatedFailure(IReadOnlyList<NaradPersistedEvent> history, string runId, string name, JsonElement args)
    {
        // Count only serial, completed attempts. Parallel calls or missing starts are ambiguous.
        string? failedId = null;
        int failures = 0;
        for (int i = history.Count - 1; i >= 0; i--)
        {
            NaradPersistedEvent item = history[i];
            if (item.RunId != runId || item.EventType is not (NaradEventTypes.ToolCallStarted or NaradEventTypes.ToolCallFinished))
                continue;
            JsonElement body = NaradPersistedEventReader.ParseBody(item);
            string? id = NaradPersistedEventReader.String(body, "toolCallId");
            if (string.IsNullOrEmpty(id))
                return false;
            if (item.EventType == NaradEventTypes.ToolCallFinished)
            {
                if (failedId is not null || NaradPersistedEventReader.String(body, "outcome") != "error")
                    return false;
                failedId = id;
                continue;
            }
            if (id != failedId || NaradPersistedEventReader.String(body, "toolName") != name
                || !body.TryGetProperty("args", out JsonElement previous) || !JsonElement.DeepEquals(previous, args))
                return false;
            if (++failures == 3)
                return true;
            failedId = null;
        }
        return false;
    }

    public static bool IsAlreadyStarted(IRuntimeEventHistoryReader? historyReader, NaradEventContext context, GatewayChatToolCall toolCall)
    {
        NaradPersistedEvent? prior = historyReader?.ReadToolHistory(context.RootRunId, context.RunId).LastOrDefault(item => item.RunId == context.RunId
            && item.EventType is NaradEventTypes.ToolCallStarted or NaradEventTypes.ToolCallFinished
            && NaradPersistedEventReader.String(NaradPersistedEventReader.ParseBody(item), "toolCallId") == toolCall.ToolCallId);
        if (prior is null) return false;
        JsonElement body = NaradPersistedEventReader.ParseBody(prior);
        JsonElement proposed = AgentExecutionNaradToolBodies.ToolCallStarted(toolCall);
        if (prior.EventType != NaradEventTypes.ToolCallStarted
            || NaradPersistedEventReader.String(body, "toolName") != toolCall.ToolName
            || !JsonElement.DeepEquals(body.GetProperty("args"), proposed.GetProperty("args")))
            throw new InvalidOperationException("Tool call identity cannot be reused with different arguments or after completion.");
        return true;
    }
}
