using Kautuka.Gateway.Domain.Channels;

using System.Text.RegularExpressions;

namespace Kautuka.Gateway.Domain.Memory;

internal static partial class RetainedChatSearch
{
    internal static bool IsSelfQuestion(string question) => SelfQuestion().IsMatch(question);

    [GeneratedRegex(@"\b(?:how (?:do|did|would) I|what (?:do|did|would) I|what(?: is| was|['\u2019]s) my|about (?:me|mine))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex SelfQuestion();

    // The authenticated workspace message endpoint sets this value itself. Channel,
    // workflow, delegated and unknown callers cannot establish a private reply.
    internal static bool IsPrivateReply(string? executionSource, string? stageTransitionId)
        => stageTransitionId is null && string.Equals(executionSource, "narad", StringComparison.Ordinal);

    internal static bool CanReadInSession(IAgentMemoryFactRepository repository, GatewayState state,
        IChannelAttachmentRegistry? channels, PlatformConfiguration configuration, string agentId, string owner,
        string? session, bool privateReply)
    {
        if (!privateReply || channels is null || string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(session)) return false;
        if (ChannelOutboundDestinations.OwnerMirrors(channels, owner, agentId)
            .Any(mirror => !ChannelOutboundDestinations.IsOwnerOnlyMirror(mirror.Registration, mirror.ChatId, owner))) return false;
        var target = configuration.Agents.FirstOrDefault(agent => agent.Id == agentId);
        if (target is null || !target.Enabled || !target.Session.HistoryEnabled
            || !GatewayOwnershipAccess.CallerCanUse(owner, target.Scope, target.OwnerUserId)) return false;

        string destination = state.ResolveAgentRuntimeStorageLocator("agent", agentId);
        return repository.IsPrivateChat(destination, agentId, owner, session);
    }

    public static IReadOnlyList<InjectedMemoryFact> Search(IAgentMemoryFactRepository repository,
        GatewayState state, IChannelAttachmentRegistry? channels, PlatformConfiguration configuration, string agentId, string owner,
        string session, string query, bool automatic, bool privateReply, string? ownerQuestion = null)
    {
        if (!CanReadInSession(repository, state, channels, configuration, agentId, owner, session, privateReply)) return [];
        string destination = state.ResolveAgentRuntimeStorageLocator("agent", agentId);
        return repository.SearchHistory(destination, agentId, owner, session, query, automatic, originalQuestion: ownerQuestion);
    }
}
