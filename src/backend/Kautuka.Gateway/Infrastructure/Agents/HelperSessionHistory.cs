using System.Text.Json;

using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Compaction;
using Microsoft.Extensions.AI;

namespace Kautuka.Gateway.Infrastructure.Agents;

internal static class HelperSessionHistory
{
    internal static readonly string SummaryKey = CompactionMessageGroup.SummaryPropertyKey;

    internal static bool IsSummary(ChatMessage message)
        => message.AdditionalProperties?.ContainsKey(SummaryKey) == true;

    internal static ChatMessage? CreateMissingSummary(IReadOnlyList<ChatMessage> messages, GatewaySession stored)
    {
        if (!stored.Compacted || string.IsNullOrWhiteSpace(stored.CompactSummary) || messages.Any(IsSummary))
            return null;

        return new ChatMessage(ChatRole.Assistant, "[Summary]\n" + stored.CompactSummary)
        {
            AdditionalProperties = new AdditionalPropertiesDictionary { [SummaryKey] = true },
        };
    }

    // A restored transcript can include another copy of an assistant message
    // even after intervening exchanges. A new call with identical arguments is still a new
    // decision. Preserve it unless identity and the entire message both match.
    internal static void RemoveReplayedMessages(InMemoryChatHistoryProvider history, AgentSession session)
    {
        var messages = history.GetMessages(session);
        var seen = new Dictionary<string, ChatMessage>(StringComparer.Ordinal);
        List<ChatMessage>? cleaned = null;
        for (int i = 0; i < messages.Count; i++)
        {
            ChatMessage current = messages[i];

            if (current.Role == ChatRole.Assistant && !string.IsNullOrEmpty(current.MessageId)
                && !seen.TryAdd(current.MessageId, current)
                && SameMessage(seen[current.MessageId], current))
            {
                cleaned ??= [.. messages.Take(i)];
                continue;
            }
            cleaned?.Add(current);
        }
        if (cleaned is not null) history.SetMessages(session, cleaned);
    }

    private static bool SameMessage(ChatMessage first, ChatMessage second)
    {
        if (ReferenceEquals(first, second)) return true;
        var type = KautukaJsonContext.Default.ChatMessage;
        return JsonElement.DeepEquals(JsonSerializer.SerializeToElement(first, type),
            JsonSerializer.SerializeToElement(second, type));
    }

    internal static void SeedSummary(InMemoryChatHistoryProvider history, AgentSession session, GatewaySession stored)
    {
        // Stable releases kept the summary in the Gateway record even after MAF gained more turns.
        var messages = history.GetMessages(session);
        if (CreateMissingSummary(messages, stored) is { } summary)
            history.SetMessages(session, [summary, .. messages]);
    }
}
