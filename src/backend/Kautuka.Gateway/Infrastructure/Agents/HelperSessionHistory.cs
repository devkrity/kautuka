using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Compaction;
using Microsoft.Extensions.AI;

namespace Kautuka.Gateway.Infrastructure.Agents;

internal static class HelperSessionHistory
{
    internal static readonly string SummaryKey = CompactionMessageGroup.SummaryPropertyKey;

    internal static void SeedSummary(InMemoryChatHistoryProvider history, AgentSession session, GatewaySession stored)
    {
        // A restored MAF session already owns its history, including approval state.
        if (!stored.Compacted || string.IsNullOrWhiteSpace(stored.CompactSummary) || history.GetMessages(session).Count > 0) return;
        history.SetMessages(session,
        [
            new ChatMessage(ChatRole.Assistant, "[Summary]\n" + stored.CompactSummary)
            {
                AdditionalProperties = new AdditionalPropertiesDictionary { [SummaryKey] = true },
            },
        ]);
    }
}
