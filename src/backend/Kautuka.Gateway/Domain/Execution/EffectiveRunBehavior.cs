using System.Text.Json.Serialization;

namespace Kautuka.Gateway.Domain.Execution;

internal sealed record EffectiveSamplingPolicy(
    float Temperature,
    float TopP,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool DisableThinking = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reasoning = null);

internal sealed record EffectivePersonaProfile(
    string Style,
    string Tone,
    string Verbosity);

internal sealed record EffectiveRuntimeGrounding(
    string CurrentUtc,
    string CurrentLocal,
    string Locale,
    string TimeZone);

internal sealed record EffectiveSystemContextSection(
    string Name,
    string Content);

internal sealed record EffectiveToolingSnapshot(
    string[] ToolNames,
    string ToolMode,
    bool AllowMultipleToolCalls,
    bool AllowConcurrentInvocation = false,
    int MaxParallelTools = 0,
    AgentToolSurfaceCatalogue? Definitions = null,
    string? DefinitionsHash = null,
    List<string>? ActiveConnectorSkills = null);

internal sealed record EffectiveRunBehavior(
    string AgentId,
    string AgentName,
    string ProviderId,
    string ProviderType,
    string ProviderBaseUrl,
    string ModelId,
    string ModelName,
    EffectivePersonaProfile Persona,
    EffectiveRuntimeGrounding RuntimeGrounding,
    EffectiveSamplingPolicy SamplingPolicy,
    EffectiveSystemContextSection[] SystemContextSections,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CombinedSystemContext,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SerializedModelVisibleContext,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SkillAdvertisingContext,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ScopeContractContext,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MemoryContext,
    int MemoryFactCount,
    EffectiveToolingSnapshot Tooling,
    HelperPromptSnapshot? PromptSnapshot = null);
