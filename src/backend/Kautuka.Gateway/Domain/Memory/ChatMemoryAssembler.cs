using System.Text.RegularExpressions;

using Kautuka.Gateway.Domain.Observability;

namespace Kautuka.Gateway.Domain.Memory;


internal interface IChatMemoryAssembler
{
    Task<IReadOnlyList<InjectedMemoryFact>> AssembleAsync(string targetType, string targetId, string? queryText, string? actingUserId, string? currentSession = null, bool privateReply = false, CancellationToken cancellationToken = default);
}

internal sealed partial class ChatMemoryAssembler(
    IAgentMemoryFactRepository repository,
    IMemoryScopePolicy scopePolicy,
    IPlatformConfigurationProvider configProvider,
    GatewayState state,
    KautukaAiClientFactory aiClientFactory,
    IAgentDefinitionStore agentDefinitionStore,
    ILogger<ChatMemoryAssembler> logger,
    Kautuka.Gateway.Domain.Channels.IChannelAttachmentRegistry? channels = null,
    OrganizationDocumentIndex? documentIndex = null) : IChatMemoryAssembler
{


    public async Task<IReadOnlyList<InjectedMemoryFact>> AssembleAsync(string targetType, string targetId, string? queryText, string? actingUserId, string? currentSession = null, bool privateReply = false, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<GatewayMemoryScope> scopes = scopePolicy.GetReadScopes(targetType, targetId);
        if (string.IsNullOrWhiteSpace(actingUserId) || string.IsNullOrWhiteSpace(queryText)) return [];
        MemorySettings limits = configProvider.GetMemorySettings();
        var facts = new List<InjectedMemoryFact>();
        foreach (GatewayMemoryScope scope in scopes)
        {
            string locator = state.AgentStorageLocators.TryGetValue(scope.TargetId, out string? registered)
                ? registered : agentDefinitionStore.GetStorageLocatorKey(scope.TargetId);
            int limit = Math.Clamp(limits.MaxInjectedFacts, 0, 100);
            bool eligiblePrivateSession = scope.TargetId == targetId && currentSession is not null && RetainedChatSearch.CanReadInSession(
                repository, state, channels, configProvider.GetCurrent(), targetId, actingUserId, currentSession, privateReply);
            string? followUp = eligiblePrivateSession
                ? ResolveSelfFollowUp(locator, targetId, actingUserId, currentSession!, queryText, limits.FactInjectThreshold, limit) : null;
            if (followUp is { Length: 0 }) continue;
            string searchText = followUp ?? queryText;
            var candidates = repository.Search(locator, scope.TargetId, actingUserId, searchText, limits.FactInjectThreshold, limit, [],
                selfOnly: followUp is not null, includeSourceQuotes: eligiblePrivateSession);
            float[]? queryVector = null;
            bool providerFailed = false;
            var profile = MemorySearchModel.Resolve(state, limits);
            if (followUp is null && limit > 0 && candidates.Count == 0 && profile is not null && limits.EmbeddingStatus == "ready"
                && profile.Key == limits.EmbeddingIndexKey && agentDefinitionStore.HasMemoryEmbeddings(locator, profile.Key, actingUserId))
            {
                try
                {
#pragma warning disable CA2000 // Scoped using disposes the linked timeout after the awaited lookup.
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
#pragma warning restore CA2000
                    timeout.CancelAfter(TimeSpan.FromMilliseconds(800));
                    var (hits, vector) = await FindMemoryHitsAsync(profile, scope.TargetId, locator, queryText, actingUserId, limits.EmbeddingCutoff, timeout.Token).ConfigureAwait(false);
                    queryVector = vector;
                    if (hits.Count > 0 && MemorySearchModel.Resolve(state, configProvider.GetMemorySettings())?.Key == profile.Key)
                        candidates = repository.Search(locator, scope.TargetId, actingUserId, queryText, limits.FactInjectThreshold, 1, hits, includeSourceQuotes: eligiblePrivateSession);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested && (IsRecoverableEmbeddingFailure(ex, cancellationToken)
                    || ex is System.ClientModel.ClientResultException or IOException or InvalidOperationException))
                {
                    providerFailed = true;
                    profile.Publish(state, "unavailable", limits.EmbeddingCutoff);
                    GatewayFailureDiagnostics.Record(logger, "memory.retrieve", ex, scope.TargetId);
                }
            }
            if (eligiblePrivateSession && HistoricalFactRequest().IsMatch(searchText))
                facts.AddRange(repository.PriorVersions(locator, targetId, actingUserId, candidates.Select(f => f.Id).ToArray(),
                    limits.FactInjectThreshold, limit));
            IReadOnlyList<InjectedMemoryFact> retained = followUp is null && eligiblePrivateSession && limit > 0
                ? RetainedChatSearch.Search(repository, state, channels, configProvider.GetCurrent(), targetId, actingUserId,
                    currentSession!, queryText, automatic: true, privateReply: privateReply) : [];
            if (documentIndex is not null && eligiblePrivateSession && limit > 0 && followUp is null
                && profile is not null && limits.OrganizationEmbeddingProfileKey == profile.Key
                && !providerFailed && RetainedChatSearch.CanSearchOrganization(searchText)
                && !retained.Any(hit => hit.SourceScope == "organization"))
            {
                var passages = await documentIndex.SearchAsync(searchText, actingUserId, targetId, limit,
                    cancellationToken, queryVector).ConfigureAwait(false);
                if (passages.Count > 0)
                {
                    var current = configProvider.GetCurrent();
                    if (current.Memory.OrganizationEmbeddingGeneration == limits.OrganizationEmbeddingGeneration
                        && current.Memory.OrganizationEmbeddingProfileKey == profile.Key
                        && MemorySearchModel.Resolve(state, current.Memory)?.Key == profile.Key
                        && RetainedChatSearch.CanReadInSession(repository, state, channels, current, targetId,
                            actingUserId, currentSession, privateReply))
                        retained = [.. passages, .. retained];
                }
            }
            var personal = retained.Where(hit => hit.SourceScope == "user").ToArray();
            facts.AddRange(personal);
            foreach (GatewayMemoryFact fact in candidates)
            {
                if (personal.Any(p => p.SourceId == PersonalMemoryStore.IdFor(fact))) continue;
                facts.Add(new InjectedMemoryFact(
                    SourceScope: fact.TargetType,
                    SourceId: fact.TargetId,
                    Title: fact.Title,
                    Content: fact.SourceQuote ?? fact.Content,
                    Category: fact.Category,
                    UpdatedAt: fact.UpdatedAt,
                    ObservedAt: ReferencedMemory.ObservationDate(fact.Source),
                    EvidenceSession: fact.SourceQuote is null ? null : fact.SessionId));
            }
            facts.AddRange(retained.Where(hit => hit.SourceScope != "user"));
        }

        return [.. facts.DistinctBy(BuildDedupeKey, StringComparer.OrdinalIgnoreCase)];
    }

    [GeneratedRegex(@"\b(?:before|previously|previous|originally|original|formerly|earlier|at first|used to|use to|in the past|back then|prior to|what changed|has changed)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HistoricalFactRequest();

    private async Task<(IReadOnlyList<string> Hits, float[] Vector)> FindMemoryHitsAsync(MemorySearchModel profile, string targetId, string locator,
        string query, string owner, double cutoff, CancellationToken ct)
    {
        using IDisposable? scope = Kautuka.NetworkAccess.Client.NetworkAccessContext.Current is null
            ? Kautuka.NetworkAccess.Client.NetworkAccessContext.BeginScope(userId: owner, agentId: targetId, purpose: "memory-retrieval", service: "ai-model") : null;
        using var generator = await aiClientFactory.TryCreateEmbeddingGeneratorAsync(profile.Provider.Id, profile.Provider.Type,
            profile.Provider.Settings, profile.Model.ModelName, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Memory search model unavailable.");
        var generated = await generator.GenerateAsync([profile.Query(query)], cancellationToken: ct).WaitAsync(ct).ConfigureAwait(false);
        var vector = MemorySearchModel.UnitVector(generated.Single().Vector);
        var hits = agentDefinitionStore.SearchMemoryEmbeddings(locator, profile.Key, vector, 1, owner);
        return (hits.Where(h => 1 - Math.Pow(1 - h.Score, 2) / 2 >= cutoff).Select(h => h.FactId).ToArray(), vector);
    }

    internal static bool IsEmbeddingRankingEnabled(bool embeddingsEnabled, string targetType, string? queryText)
        => embeddingsEnabled
            && !string.IsNullOrWhiteSpace(queryText)
            && string.Equals(targetType, "agent", StringComparison.OrdinalIgnoreCase);

    internal static bool IsRecoverableEmbeddingFailure(Exception exception, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        return exception switch
        {
            OperationCanceledException => true,
            TimeoutException => true,
            System.Net.Http.HttpRequestException => true,
            AggregateException aggregate when aggregate.InnerExceptions.Count > 0
                => aggregate.InnerExceptions.All(inner => IsRecoverableEmbeddingFailure(inner, cancellationToken)),
            _ => false,
        };
    }

    private static string BuildDedupeKey(InjectedMemoryFact fact)
        => string.Join("|",
            fact.SourceScope,
            fact.SourceId,
            fact.Category,
            fact.Title,
            fact.Content,
            fact.ReplacedAt);

    [LoggerMessage(EventId = 163, Level = LogLevel.Debug, Message = "Embedding retrieval unavailable for agent {AgentId} using model {ModelName}; falling back to non-vector memory injection")]
    private static partial void LogEmbeddingRetrievalUnavailable(ILogger logger, string agentId, string modelName);

}
