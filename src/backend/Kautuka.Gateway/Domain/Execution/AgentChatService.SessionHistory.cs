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

        InMemoryChatHistoryProvider history = runtime.Agent is ChatClientAgent { ChatHistoryProvider: InMemoryChatHistoryProvider provider }
            ? provider
            : new(new InMemoryChatHistoryProviderOptions());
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

    private static async ValueTask<bool> HasExistingSessionHistoryAsync(
        AgentRuntime runtime,
        CancellationToken cancellationToken)
    {
        JsonElement state = JsonDocument.Parse(
            await SerializeSessionStateJsonAsync(runtime, cancellationToken).ConfigureAwait(false)).RootElement;
        return TryGetSessionHistoryMessages(state, out JsonElement messages)
            && messages.GetArrayLength() > 0;
    }

    private static HashSet<string> ReadOpenToolCallIds(AgentRuntime runtime)
        => ReadOpenToolCallIds(MafSessionJson.GetHistory(runtime.Agent, runtime.Session));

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

    private static async ValueTask<string> SerializeSessionStateJsonAsync(
        AgentRuntime runtime,
        CancellationToken cancellationToken)
    {
        MafSessionJson.StripAgentRequestMessageAttributions(runtime.Agent, runtime.Session);
        JsonElement state = await runtime.Agent.SerializeSessionAsync(
            runtime.Session,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        return state.GetRawText();
    }

    private static bool TryGetSessionHistoryMessages(JsonElement state, out JsonElement messages)
    {
        if (state.TryGetProperty("stateBag", out JsonElement stateBag)
            && stateBag.TryGetProperty("InMemoryChatHistoryProvider", out JsonElement historyProvider)
            && historyProvider.TryGetProperty("messages", out messages)
            && messages.ValueKind is JsonValueKind.Array)
        {
            return true;
        }

        messages = default;
        return false;
    }
}
