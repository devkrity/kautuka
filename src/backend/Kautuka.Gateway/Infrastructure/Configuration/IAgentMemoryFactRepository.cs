namespace Kautuka.Gateway.Infrastructure.Configuration;

/// <summary>
/// Authoritative store for durable agent memory facts. GatewayMemoryStore is a reconstructible projection.
/// </summary>
internal interface IAgentMemoryFactRepository
{
    bool WasExtractionApplied(string storageLocatorKey, string jobId);

    IReadOnlyList<GatewayMemoryFact> ListMemoryFacts(string storageLocatorKey);

    IReadOnlyList<GatewayMemoryFact> UpsertMemoryFacts(string storageLocatorKey, IReadOnlyList<GatewayMemoryFact> facts, string? queuedAt = null, bool explicitCommand = false, string? extractionJobId = null);

    IReadOnlyList<GatewayMemoryFact> Search(string locator, string targetId, string owner, string query, double confidence, int limit, IReadOnlyList<string> hitIds, bool extractedOnly = false);

    SkippedMemoryExtraction[] ListSkippedExtractions(string locator, string owner);

    bool DeleteMemoryFact(string storageLocatorKey, string factId);
}
