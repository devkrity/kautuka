namespace Kautuka.Manager.RuntimeContainer.Sandbox.Models;

/// <summary>
/// Runtime context for a sandbox container managed by the configured container runtime.
/// </summary>
public sealed record ContainerContext(
    string ScopeType,
    string ScopeId,
    string? UserId,
    string HostWorkspacePath,
    string ContainerWorkspacePath,
    string Image,
    int DefaultCpuLimit,
    string DefaultMemoryLimit,
    int DefaultTimeoutSeconds,
    IReadOnlyList<string> BaseCapabilities,
    IReadOnlyDictionary<string, string> ContainerEnvironment)
{
    public bool IsSkillScope() => ScopeType == "skill" || UsesAgentFiles();

    public bool UsesAgentFiles() => ScopeType is "skill-with-agent-files" or "skill-edit-agent-files";

    public bool CanEditAgentFiles() => ScopeType == "skill-edit-agent-files";

    public bool HasReadOnlyWorkspace() => ScopeType == "skill-with-agent-files";

    public string? AgentId { get; init; }

    public long DesiredStateVersion { get; init; }

    public string SpecFingerprint { get; init; } = string.Empty;

    /// <summary>Configured workspace authority root supplied by the Manager desired-state store.</summary>
    public string? WorkspaceBaseRoot { get; init; }
}
