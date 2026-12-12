using Microsoft.Extensions.AI;

namespace Kautuka.Gateway.Domain.Memory;

internal sealed class ChatMemoryFactExtractor : IMemoryFactExtractor
{
    private readonly ModelMemoryFactExtractor modelExtractor;
    private readonly HeuristicMemoryFactExtractor heuristicExtractor;

    public ChatMemoryFactExtractor(
        ModelMemoryFactExtractor modelExtractor,
        HeuristicMemoryFactExtractor heuristicExtractor)
    {
        this.modelExtractor = modelExtractor;
        this.heuristicExtractor = heuristicExtractor;
    }

    public async Task<IReadOnlyList<GatewayMemoryFact>> ExtractAsync(
        IChatClient? client,
        string targetType,
        string targetId,
        string ownerUserId,
        string userMessage,
        string assistantMessage,
        DateTimeOffset timestamp,
        IReadOnlyList<GatewayMemoryFact>? priorFacts = null,
        CancellationToken cancellationToken = default)
    {
        _ = assistantMessage;

        if (client is null)
            return heuristicExtractor.Extract(targetType, targetId, ownerUserId, userMessage, timestamp);
        return await modelExtractor.ExtractAsync(client, targetType, targetId, ownerUserId, userMessage,
            timestamp, priorFacts, cancellationToken).ConfigureAwait(false);
    }
}
