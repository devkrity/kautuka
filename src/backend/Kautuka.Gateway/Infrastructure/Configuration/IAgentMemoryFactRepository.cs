namespace Kautuka.Gateway.Infrastructure.Configuration;

/// <summary>
/// Authoritative store for durable agent memory facts. GatewayMemoryStore is a reconstructible projection.
/// </summary>
internal interface IAgentMemoryFactRepository
{
    bool WasExtractionApplied(string storageLocatorKey, string jobId);

    IReadOnlyList<GatewayMemoryFact> ListMemoryFacts(string storageLocatorKey);

    IReadOnlyList<GatewayMemoryFact> UpsertMemoryFacts(string storageLocatorKey, IReadOnlyList<GatewayMemoryFact> facts, string? queuedAt = null, bool explicitCommand = false, string? extractionJobId = null);

    IReadOnlyList<GatewayMemoryFact> Search(string locator, string targetId, string owner, string query, double confidence, int limit, IReadOnlyList<string> hitIds, bool extractedOnly = false, bool selfOnly = false, bool includeSourceQuotes = false, bool sharedOnly = false);

    IReadOnlyList<InjectedMemoryFact> SearchSavedFacts(string locator, string agent, string owner, string session,
        string query, string originalQuestion, double confidence, int limit, bool selfOnly);

    IReadOnlyList<InjectedMemoryFact> PriorVersions(string locator, string agent, string owner, IReadOnlyList<string> activeIds, double confidence, int limit);

    IReadOnlyList<InjectedMemoryFact> SearchHistory(string locator, string agent, string owner, string session, string query, bool automatic, bool sharedOnly = false, string? originalQuestion = null);

    (IReadOnlyList<InjectedMemoryFact> Chats, IReadOnlyList<GatewayMemoryFact> Notes) SearchShared(
        string locator, string agent, string owner, string session, string query, bool automatic, string? originalQuestion,
        string factQuery, double confidence, int noteLimit, bool selfOnly);

    bool IsPrivateChat(string locator, string agent, string owner, string session);

    bool SetHistorySharing(string locator, string agent, string owner, string session, bool shared);

    string[] ListSharedChats(string locator, string agent, string owner);

    SkippedMemoryExtraction[] ListSkippedExtractions(string locator, string owner);

    bool DeleteMemoryFact(string storageLocatorKey, string factId);
}
