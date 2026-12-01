using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace Kautuka.Gateway.Infrastructure.Agents;

/// <summary>
/// MAF session JSON helpers for Native AOT.
/// </summary>
/// <remarks>
/// MAF 1.28 uses <see cref="AgentRequestMessageSourceAttribution"/> in the message's
/// <c>AdditionalProperties["_attribution"]</c> to track its source during the run.
/// The options used by MAF's in-memory history provider,
/// <see cref="AgentAbstractionsJsonUtilities.DefaultOptions"/>, are read-only. Their
/// source-generated resolvers lack metadata for that value, and Native AOT does not
/// use the reflection resolver. Remove the run-scoped tag before saving history.
/// </remarks>
internal static class MafSessionJson
{
    /// <summary>
    /// Clears run-scoped <c>_attribution</c> tags that MAF cannot AOT-serialize.
    /// </summary>
    public static void StripAgentRequestMessageAttributions(AIAgent agent, AgentSession session)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(session);

        StripFromMessages(GetHistory(agent, session));
    }

    internal static IReadOnlyList<ChatMessage> GetHistory(AIAgent agent, AgentSession session)
    {
        if (agent is ChatClientAgent { ChatHistoryProvider: InMemoryChatHistoryProvider history })
            return history.GetMessages(session);

        // Default InMemoryChatHistoryProvider state key (provider type name).
        return session.StateBag.TryGetValue("InMemoryChatHistoryProvider", out InMemoryChatHistoryProvider.State? state,
            AgentAbstractionsJsonUtilities.DefaultOptions) && state?.Messages is { } messages ? messages : [];
    }

    private static void StripFromMessages(IEnumerable<ChatMessage> messages)
    {
        foreach (ChatMessage message in messages)
        {
            message.AdditionalProperties?.Remove(AgentRequestMessageSourceAttribution.AdditionalPropertiesKey);
        }
    }
}
