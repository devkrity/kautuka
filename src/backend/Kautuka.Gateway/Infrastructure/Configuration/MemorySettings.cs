namespace Kautuka.Gateway.Infrastructure.Configuration;

/// <summary>
/// Thresholds and limits governing memory fact persistence and injection.
/// Stored as individual key-value entries under the "memory.*" prefix in system_settings.
/// </summary>
internal sealed class MemorySettings
{
    /// <summary>
    /// Enables experimental embedding generation for persisted memory facts.
    /// When false, facts are still extracted and stored, but vectors are not generated.
    /// </summary>
    public string? EmbeddingModelId { get; init; }
    public string? OrganizationEmbeddingProfileKey { get; init; }
    public string OrganizationEmbeddingGeneration { get; init; } = string.Empty;
    public string? EmbeddingIndexKey { get; init; }
    public string EmbeddingStatus { get; init; } = "building";
    public double EmbeddingCutoff { get; init; } = 2;

    public bool EmbeddingsEnabled { get; init; }

    /// <summary>
    /// Minimum confidence score required for a memory fact to be persisted.
    /// Range 0-1. Default 0.7.
    /// </summary>
    public double FactPersistThreshold { get; init; } = 0.70;

    /// <summary>
    /// Minimum confidence score required for a persisted memory fact to be injected
    /// into the next request's context.
    /// Range 0-1. Default 0.6.
    /// </summary>
    public double FactInjectThreshold { get; init; } = 0.60;

    /// <summary>Maximum number of memory facts injected per request.</summary>
    public int MaxInjectedFacts { get; init; } = 10;

    /// <summary>
    /// Approximate token budget allocated to injected memory facts.
    /// Facts are trimmed to fit when the budget is exceeded.
    /// </summary>
    public int InjectionTokenBudget { get; init; } = 1024;

    public int NoteLength { get; init; } = 320;

    public string NoteCategories { get; init; } = "general, preference, environment, workflow, identity, constraint";

    public const int DefaultCompactionRecentExchanges = 4;
    public int CompactionRecentExchanges { get; init; } = DefaultCompactionRecentExchanges;

    public const int DefaultCompactionSummaryTokens = 512;
    public int CompactionSummaryTokens { get; init; } = DefaultCompactionSummaryTokens;

    public int CompactionImageTokens { get; init; } = 512;

    public int CompactionPdfPageTokens { get; init; } = 768;

    public int CompactionDefaultWindowTokens { get; init; } = 32_000;

    public int CompactionAutoTimeoutSeconds { get; init; } = 60;

    public int CompactionAutoRequestLimit { get; init; } = 6;

    /// <summary>Optional summarization model. Defaults to the assigned helper model.</summary>
    public string? SessionCompactionModelId { get; init; }
}
