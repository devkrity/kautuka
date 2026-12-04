using Kautuka.Gateway.Domain.Observability;

namespace Kautuka.Gateway.Domain.Memory;

using Microsoft.Extensions.AI;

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
    private const int maxVectorFacts = 12;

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
            IReadOnlyList<AgentMemorySearchHit> hits = await FindMemoryHitsAsync(scope.TargetType, scope.TargetId, queryText, actingUserId, cancellationToken).ConfigureAwait(false);
            var candidates = repository.Search(locator, scope.TargetId, actingUserId, queryText, limits.FactInjectThreshold,
                Math.Clamp(limits.MaxInjectedFacts, 0, 100), hits.Select(hit => hit.FactId).ToArray());
            foreach (GatewayMemoryFact fact in candidates)
            {
                facts.Add(new InjectedMemoryFact(
                    SourceScope: fact.TargetType,
                    SourceId: fact.TargetId,
                    Title: fact.Title,
                    Content: fact.Content,
                    Category: fact.Category,
                    UpdatedAt: fact.UpdatedAt));
            }
        }

        return [.. facts.DistinctBy(BuildDedupeKey, StringComparer.OrdinalIgnoreCase)];
    }

    private async Task<IReadOnlyList<AgentMemorySearchHit>> FindMemoryHitsAsync(
        string targetType,
        string targetId,
        string? queryText,
        string? actingUserId,
        CancellationToken cancellationToken)
    {
        if (!IsEmbeddingRankingEnabled(configProvider.GetCurrent().Memory.EmbeddingsEnabled, targetType, queryText)
            || !string.Equals(targetType, "agent", StringComparison.OrdinalIgnoreCase)
            || !state.Agents.TryGetValue(targetId, out GatewayAgent? agent)
            || !state.Models.TryGetValue(agent.ModelId, out GatewayModel? model)
            || !state.Providers.TryGetValue(model.ProviderId, out GatewayProvider? provider)
            || !state.AgentStorageLocators.TryGetValue(targetId, out string? storageLocatorKey))
        {
            return [];
        }

        IEmbeddingGenerator<string, Embedding<float>>? generator = await aiClientFactory
            .TryCreateEmbeddingGeneratorAsync(provider.Id, provider.Type, provider.Settings, model.ModelName, cancellationToken)
            .ConfigureAwait(false);
        if (generator is null)
        {
            LogEmbeddingRetrievalUnavailable(logger, targetId, model.ModelName);
            return [];
        }

        using IDisposable? nacScope = Kautuka.NetworkAccess.Client.NetworkAccessContext.Current is null
            ? Kautuka.NetworkAccess.Client.NetworkAccessContext.BeginScope(
                userId: !string.IsNullOrWhiteSpace(actingUserId)
                    ? actingUserId
                    : (!string.IsNullOrWhiteSpace(agent.OwnerUserId) ? agent.OwnerUserId : "system"),
                agentId: agent.Id,
                purpose: "memory-retrieval",
                service: "ai-model")
            : null;

        GeneratedEmbeddings<Embedding<float>> generated;
        try
        {
            generated = await generator
                .GenerateAsync([queryText!], options: null, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (System.ClientModel.ClientResultException ex)
        {
            GatewayFailureDiagnostics.Record(logger, "memory.retrieve", ex, targetId, GatewayFailureDiagnostics.CaptureEnabled(state?.SystemSettings.CaptureMessageContent ?? false));
            return [];
        }
        catch (InvalidOperationException ex)
        {
            GatewayFailureDiagnostics.Record(logger, "memory.retrieve", ex, targetId, GatewayFailureDiagnostics.CaptureEnabled(state?.SystemSettings.CaptureMessageContent ?? false));
            return [];
        }
        catch (IOException ex)
        {
            GatewayFailureDiagnostics.Record(logger, "memory.retrieve", ex, targetId, GatewayFailureDiagnostics.CaptureEnabled(state?.SystemSettings.CaptureMessageContent ?? false));
            return [];
        }
        catch (Exception ex) when (IsRecoverableEmbeddingFailure(ex, cancellationToken))
        {
            GatewayFailureDiagnostics.Record(logger, "memory.retrieve", ex, targetId, GatewayFailureDiagnostics.CaptureEnabled(state?.SystemSettings.CaptureMessageContent ?? false));
            return [];
        }

        if (generated.Count == 0)
        {
            return [];
        }

        string modelKey = $"{provider.Id}:{model.ModelName}";
        return agentDefinitionStore.SearchMemoryEmbeddings(
            storageLocatorKey, modelKey, generated[0].Vector.Span, maxVectorFacts, actingUserId);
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
