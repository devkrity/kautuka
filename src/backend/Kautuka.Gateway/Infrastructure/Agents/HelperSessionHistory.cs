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

    internal static void SeedSummary(InMemoryChatHistoryProvider history, AgentSession session, GatewaySession stored)
    {
        // Stable releases kept the summary in the Gateway record even after MAF gained more turns.
        var messages = history.GetMessages(session);
        if (CreateMissingSummary(messages, stored) is { } summary)
            history.SetMessages(session, [summary, .. messages]);
    }
}
