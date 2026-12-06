using Kautuka.Gateway.Domain.Observability;

namespace Kautuka.Gateway.Domain.Memory;


internal interface IChatMemoryAssembler
{
    Task<IReadOnlyList<InjectedMemoryFact>> AssembleAsync(string targetType, string targetId, string? queryText, string? actingUserId, CancellationToken cancellationToken = default);
}

internal sealed partial class ChatMemoryAssembler(
    IAgentMemoryFactRepository repository,
    IMemoryScopePolicy scopePolicy,
    IPlatformConfigurationProvider configProvider,
    GatewayState state,
    KautukaAiClientFactory aiClientFactory,
    IAgentDefinitionStore agentDefinitionStore,
    ILogger<ChatMemoryAssembler> logger) : IChatMemoryAssembler
{


    public async Task<IReadOnlyList<InjectedMemoryFact>> AssembleAsync(string targetType, string targetId, string? queryText, string? actingUserId, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<GatewayMemoryScope> scopes = scopePolicy.GetReadScopes(targetType, targetId);
        if (string.IsNullOrWhiteSpace(actingUserId) || string.IsNullOrWhiteSpace(queryText)) return [];
        MemorySettings limits = configProvider.GetCurrent().Memory;
        var facts = new List<InjectedMemoryFact>();
        foreach (GatewayMemoryScope scope in scopes)
        {
            string locator = state.AgentStorageLocators.TryGetValue(scope.TargetId, out string? registered)
                ? registered : agentDefinitionStore.GetStorageLocatorKey(scope.TargetId);
            int limit = Math.Clamp(limits.MaxInjectedFacts, 0, 100);
            var candidates = repository.Search(locator, scope.TargetId, actingUserId, queryText, limits.FactInjectThreshold, limit, []);
            var profile = MemorySearchModel.Resolve(state, limits);
            if (limit > 0 && candidates.Count == 0 && profile is not null && limits.EmbeddingStatus == "ready"
                && profile.Key == limits.EmbeddingIndexKey)
            {
                try
                {
#pragma warning disable CA2000 // Scoped using disposes the linked timeout after the awaited lookup.
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
#pragma warning restore CA2000
                    timeout.CancelAfter(TimeSpan.FromMilliseconds(800));
                    var hits = await FindMemoryHitsAsync(profile, scope.TargetId, locator, queryText, actingUserId, limits.EmbeddingCutoff, timeout.Token).ConfigureAwait(false);
                    if (hits.Count > 0 && MemorySearchModel.Resolve(state, configProvider.GetCurrent().Memory)?.Key == profile.Key)
                        candidates = repository.Search(locator, scope.TargetId, actingUserId, queryText, limits.FactInjectThreshold, 1, hits);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested && (IsRecoverableEmbeddingFailure(ex, cancellationToken)
                    || ex is System.ClientModel.ClientResultException or IOException or InvalidOperationException))
                {
                    profile.Publish(state, "unavailable", limits.EmbeddingCutoff);
                    GatewayFailureDiagnostics.Record(logger, "memory.retrieve", ex, scope.TargetId);
                }
            }
            foreach (GatewayMemoryFact fact in candidates)
            {
                facts.Add(new InjectedMemoryFact(
                    SourceScope: fact.TargetType,
                    SourceId: fact.TargetId,
                    Title: fact.Title,
                    Content: fact.Content,
                    Category: fact.Category,
                    UpdatedAt: fact.UpdatedAt,
                    ObservedAt: ReferencedMemory.ObservationDate(fact.Source)));
            }
        }

        return [.. facts.DistinctBy(BuildDedupeKey, StringComparer.OrdinalIgnoreCase)];
    }

    private async Task<IReadOnlyList<string>> FindMemoryHitsAsync(MemorySearchModel profile, string targetId, string locator,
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
        return hits.Where(h => 1 - Math.Pow(1 - h.Score, 2) / 2 >= cutoff).Select(h => h.FactId).ToArray();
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
            fact.Content);

    [LoggerMessage(EventId = 163, Level = LogLevel.Debug, Message = "Embedding retrieval unavailable for agent {AgentId} using model {ModelName}; falling back to non-vector memory injection")]
    private static partial void LogEmbeddingRetrievalUnavailable(ILogger logger, string agentId, string modelName);

}
