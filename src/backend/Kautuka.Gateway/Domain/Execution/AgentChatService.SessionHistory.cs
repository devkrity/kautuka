using System.Text.Json;

using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace Kautuka.Gateway.Domain.Execution;

internal sealed partial class AgentChatService
{
    private static void RemoveMalformedToolRequestsFromHistory(AgentRuntime runtime, IReadOnlyList<ToolApprovalRequestContent> requests)
    {
        var malformedIds = requests.Where(static request => request.ToolCall is FunctionCallContent { Exception: not null })
            .Select(static request => request.RequestId).ToHashSet(StringComparer.Ordinal);
        if (malformedIds.Count == 0)
        {
            return;
        }

        var history = runtime.HistoryProvider;
        var messages = new List<ChatMessage>();
        foreach (ChatMessage message in history.GetMessages(runtime.Session))
        {
            var remaining = message.Contents.Where(content =>
                content is not ToolApprovalRequestContent request || !malformedIds.Contains(request.RequestId)).ToList();
            if (remaining.Count == message.Contents.Count)
            {
                messages.Add(message);
            }
            else if (remaining.Count > 0)
            {
                ChatMessage clean = message.Clone();
                clean.Contents = remaining;
                messages.Add(clean);
            }
        }
        history.SetMessages(runtime.Session, messages);
    }

    private static HashSet<string> ReadOpenToolCallIds(AgentRuntime runtime)
        => ReadOpenToolCallIds(runtime.HistoryProvider.GetMessages(runtime.Session));

    internal static HashSet<string> ReadOpenToolCallIds(IEnumerable<ChatMessage> history)
    {
        var open = new HashSet<string>(StringComparer.Ordinal);
        foreach (ChatMessage message in history)
        {
            foreach (AIContent item in message.Contents)
            {
                if (message.Role == ChatRole.Assistant && item is FunctionCallContent call)
                {
                    open.Add(call.CallId);
                }
                else if (message.Role == ChatRole.Tool && item is FunctionResultContent result)
                {
                    open.Remove(result.CallId);
                }
            }
        }
        return open;
    }

    internal static async ValueTask<FunctionCallContent?> ReadCallerToolCallAsync(
        AIAgent agent, string? snapshotJson, string toolCallId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(snapshotJson))
        {
            return null;
        }

        try
        {
            using JsonDocument snapshot = JsonDocument.Parse(snapshotJson);
            if (snapshot.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            AgentSession session = await agent.DeserializeSessionAsync(snapshot.RootElement, cancellationToken: cancellationToken).ConfigureAwait(false);
            return agent.GetService<InMemoryChatHistoryProvider>()?.GetMessages(session)
                .SelectMany(static message => message.Contents)
                .OfType<FunctionCallContent>()
                .FirstOrDefault(call => string.Equals(call.CallId, toolCallId, StringComparison.Ordinal));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async ValueTask<string> SerializeSessionStateJsonAsync(
        AgentRuntime runtime,
        CancellationToken cancellationToken)
    {
        MafSessionJson.StripAgentRequestMessageAttributions(runtime.HistoryProvider.GetMessages(runtime.Session));
        HelperSessionHistory.RemoveReplayedMessages(runtime.HistoryProvider, runtime.Session);
        JsonElement state = await runtime.Agent.SerializeSessionAsync(
            runtime.Session,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        return state.GetRawText();
    }

}
