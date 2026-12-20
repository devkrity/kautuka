namespace Kautuka.Gateway.Infrastructure.Configuration;

internal sealed class SkillDefinition
{
    public string SkillId { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public string Description { get; init; } = string.Empty;

    public DateTimeOffset ImportTimestamp { get; init; } = DateTimeOffset.UtcNow;

    public string PackageHash { get; init; } = string.Empty;

    public string Status { get; init; } = string.Empty;

    public string PackagePath { get; init; } = string.Empty;

    public bool HasResources { get; init; }

    public bool HasScripts { get; init; }

    public bool Enabled { get; init; } = true;

    public IReadOnlyList<string> EnvKeys { get; init; } = [];

    public string Scope { get; init; } = "system";

    public string? OwnerUserId { get; init; }

    public IReadOnlyDictionary<string, string> SourceMetadata { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

internal enum SkillAttachmentMode
{
    Disabled,
    Trusted,
    RequireApproval,
}

internal sealed class AgentSkillAttachmentDefinition
{
    private string context = SkillExecutionContext.Isolated;

    public string SkillId { get; init; } = string.Empty;

    public SkillAttachmentMode Mode { get; init; } = SkillAttachmentMode.Disabled;

    public string Context
    {
        get => context;
        // Older saved attachments can omit context. Use the same isolated default as Settings.
        init => context = value switch
        {
            null => SkillExecutionContext.Isolated,
            // The original skill file grant migrates to edit. Connector grants are independent.
            "OwnContextWithAgentFiles" => SkillExecutionContext.WithEditableAgentFiles,
            _ => value,
        };
    }
}

internal static class SkillExecutionContext
{
    internal const string Isolated = "OwnContext";
    internal const string WithAgentFiles = "OwnContextWithReadOnlyAgentFiles";
    internal const string WithEditableAgentFiles = "OwnContextWithEditableAgentFiles";
    internal const string AgentSandbox = "AgentContext";
}

internal enum EffectiveSkillSourceScope
{
    Agent,
    Connector,
}

internal sealed class EffectiveSkillManifestEntry
{
    [System.Text.Json.Serialization.JsonIgnore]
    public Kautuka.Gateway.Domain.Connectors.ConnectorSkill? ConnectorSkill { get; init; }

    public string SkillId { get; init; } = string.Empty;

    public EffectiveSkillSourceScope SourceScope { get; init; }

    public string? SourceOwnerId { get; init; }

    public SkillAttachmentMode Mode { get; init; } = SkillAttachmentMode.Disabled;

    public string Context { get; init; } = SkillExecutionContext.Isolated;

    public bool HasResources { get; init; }

    public bool HasScripts { get; init; }

    public string Name { get; init; } = string.Empty;

    public string Description { get; init; } = string.Empty;

    public string PackageHash { get; init; } = string.Empty;

    public DateTimeOffset ImportTimestamp { get; init; } = DateTimeOffset.UtcNow;
}
