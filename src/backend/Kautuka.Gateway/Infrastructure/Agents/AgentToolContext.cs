using Kautuka.Gateway.Domain.Sandbox;

namespace Kautuka.Gateway.Infrastructure.Agents;

internal sealed record AgentToolContext(
    AgentDefinition AgentDefinition,
    string AgentId,
    string? UserId,
    IWorkspaceRuntimeTool WorkspaceTool,
    WorkspaceSessionBinding WorkspaceBinding,
    IReadOnlyList<EffectiveSkillManifestEntry>? EffectiveSkillManifest = null,
    string SessionId = "",
    int IncludedMemoryTokens = 0,
    bool PrivateReply = false,
    string? OwnerQuestion = null,
    SkillToolDisclosure? Disclosure = null);
