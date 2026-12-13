using Kautuka.Gateway.Domain.Channels;

using System.Text.RegularExpressions;

namespace Kautuka.Gateway.Domain.Memory;

internal static partial class RetainedChatSearch
{
    // Possession in a permission question ("Can I bring my own ...?") and acting
    // independently ("on my own") do not by themselves express a personal preference.
    internal static bool CanSearchOrganization(string question)
        => !PersonalPreference().IsMatch(question)
            && (!PersonalPossession().IsMatch(question) || PermissionQuestion().IsMatch(question));

    [GeneratedRegex(@"(?<!on )\bmy own\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex PersonalPossession();

    [GeneratedRegex(@"\b(?:(?:can|may|could|must|should) (?:I|we)|(?:do I|do we) (?:have|need) to|(?:am I|are we) (?:allowed|permitted|required))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex PermissionQuestion();

    internal static bool IsSelfQuestion(string question) => SelfQuestion().IsMatch(question);

    [GeneratedRegex(@"\b(?:how (?:do|did|would) I|(?:what|which)(?: [\p{L}-]+){0,5} (?:do|did|would) I|what(?: is| was|['\u2019]s) my|about (?:me|mine))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex SelfQuestion();

    [GeneratedRegex(@"\b(?:my (?:favo[u]?rite|preferred|usual|personal)|I (?:prefer|like|usually)|about (?:me|mine))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex PersonalPreference();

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
        var results = repository.SearchHistory(destination, agentId, owner, session, query, automatic, originalQuestion: ownerQuestion).ToList();
        var sharedFacts = new List<InjectedMemoryFact>();
        var limits = configuration.Memory;
        string question = string.IsNullOrWhiteSpace(ownerQuestion) ? query : ownerQuestion;
        // A broad tool search must still identify the object the owner asked about.
        string factQuery = question.TrimStart().StartsWith("where ", StringComparison.OrdinalIgnoreCase) ? question : query;
        // The same private audience guard applies to published knowledge, independently of
        // the caller's sharing choices. A workplace rule cannot establish a personal preference.
        var organization = !CanSearchOrganization(question) ? []
            : state.OrganizationKnowledge.Search(factQuery, limits.MaxInjectedFacts);
        var access = state.MemoryPreferences.ForRecall(owner, agentId);
        InjectedMemoryFact[] personal = !access.UsePersonal ? [] : state.PersonalMemory.Search(owner, factQuery, IsSelfQuestion(question), limits.MaxInjectedFacts)
            .Select(f => new InjectedMemoryFact("user", f.Id, f.Title, f.Content, "personal memory", f.UpdatedAt)).ToArray();
        var sources = access.Consume ? configuration.Agents : [];
        foreach (var source in sources)
        {
            if (source.Id == agentId || !source.Enabled || !source.Session.HistoryEnabled
                || !GatewayOwnershipAccess.CallerCanUse(owner, source.Scope, source.OwnerUserId)) continue;
            string locator = state.ResolveAgentRuntimeStorageLocator("agent", source.Id);
            // An individually shared chat is independent of broad sharing of saved notes.
            int noteLimit = access.Sources.Contains(source.Id) ? Math.Clamp(limits.MaxInjectedFacts, 0, 100) : 0;
            var (chats, current) = repository.SearchShared(locator, source.Id, owner, session, query, automatic, ownerQuestion,
                factQuery, limits.FactInjectThreshold, noteLimit, IsSelfQuestion(question));
            results.AddRange(chats);
            foreach (var fact in current)
            {
                if (personal.Any(p => p.SourceId == PersonalMemoryStore.IdFor(fact))) continue;
                sharedFacts.Add(new InjectedMemoryFact("agent", source.Id, fact.Title, fact.Content,
                    "shared memory", fact.UpdatedAt, ObservedAt: ReferencedMemory.ObservationDate(fact.Source)));
            }
        }
        // A current owner correction from a shared source has the same precedence as a local one.
        // Leave all remaining quotations in the repositories' relevance order.
        return [.. personal, .. organization, .. sharedFacts.OrderByDescending(f => f.UpdatedAt, StringComparer.Ordinal),
            .. results.Where(hit => hit.IsConversationUpdate).OrderByDescending(hit => hit.UpdatedAt, StringComparer.Ordinal),
            .. results.Where(hit => !hit.IsConversationUpdate)];
    }
}
