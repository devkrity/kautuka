namespace Kautuka.Gateway.Infrastructure.AI;

internal sealed record InjectedMemoryFact(
    string SourceScope,
    string SourceId,
    string Title,
    string Content,
    string Category,
    string UpdatedAt,
    string? ObservedAt = null,
    bool IsConversationUpdate = false,
    string? EvidenceSession = null,
    string? ReplacedAt = null);
