namespace Kautuka.Gateway.Infrastructure.Configuration;

/// <summary>
/// Authoritative store for durable agent memory facts. GatewayMemoryStore is a reconstructible projection.
/// </summary>
internal interface IAgentMemoryFactRepository
{
    IReadOnlyList<GatewayMemoryFact> ListMemoryFacts(string storageLocatorKey);

    IReadOnlyList<GatewayMemoryFact> UpsertMemoryFacts(string storageLocatorKey, IReadOnlyList<GatewayMemoryFact> facts, string? queuedAt = null, bool explicitCommand = false);

    IReadOnlyList<GatewayMemoryFact> Search(string locator, string targetId, string owner, string query, double confidence, int limit, IReadOnlyList<string> hitIds);

    SkippedMemoryExtraction[] ListSkippedExtractions(string locator, string owner);

    bool DeleteMemoryFact(string storageLocatorKey, string factId);
}
