using Kautuka.Gateway.Domain.Connectors;

namespace Kautuka.Gateway.Domain.Skills;

internal sealed class EffectiveSkillManifestResolver(IToolExecutionPolicyService? policy = null, IConnectorUserEnablement? enablement = null) : IEffectiveSkillManifestResolver
{
    public IReadOnlyList<EffectiveSkillManifestEntry> Resolve(
        PlatformConfiguration configuration,
        AgentDefinition agentDefinition,
        string? actingUserId)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(agentDefinition);

        Dictionary<string, SkillDefinition> skills = SkillIdentity.Index(configuration.Skills, static skill => skill.SkillId);
        Dictionary<string, AgentSkillAttachmentDefinition> attachments = SkillIdentity.Index(
            agentDefinition.SkillAttachments.Where(static attachment => attachment.Mode != SkillAttachmentMode.Disabled),
            static attachment => attachment.SkillId);
        List<EffectiveSkillManifestEntry> manifest = [.. attachments.Values
            .Select(attachment => TryCreateAgentEntry(agentDefinition.Id, attachment, skills, actingUserId))
            .Where(static entry => entry is not null)
            .Cast<EffectiveSkillManifestEntry>()];

        if (policy is null
            || !policy.EvaluateExposure(ToolPolicyCategory.Connector, agentDefinition).Allowed)
            return manifest;

        foreach (var binding in agentDefinition.McpBindings.DistinctBy(static b => b.ConnectorId))
        {
            var server = configuration.McpServers.FirstOrDefault(s => s.Id == binding.ConnectorId);
            if (server is not { Transport: McpTransport.Container, LocalSkills.Length: > 0 }
                || !ConnectorImportRequests.IsCanonicalImageDigest(server.LocalImageDigest)
                // A prebuilt image has no source bundle. Bundled connectors still need both identities.
                || ((!string.IsNullOrWhiteSpace(server.BundlePath) || server.LocalArtifactDigest is not null)
                    && !ConnectorImportRequests.IsCanonicalSourceDigest(server.LocalArtifactDigest))
                || !string.Equals(server.LocalArtifactDigest, server.RuntimeArtifactSourceDigest, StringComparison.OrdinalIgnoreCase)
                || !(enablement?.IsEnabled(actingUserId, server.Id, server.Enabled) ?? server.Enabled)
                || !GatewayOwnershipAccess.CallerCanUse(actingUserId, server.Scope, server.OwnerUserId)
                || !policy.EvaluateConnectorExposure(agentDefinition, McpAgentToolProvider.NormalizeBindingContext(binding.Context)).Allowed)
                continue;

            foreach (var skill in server.LocalSkills)
            {
                manifest.Add(new EffectiveSkillManifestEntry
                {
                    SkillId = $"mcp:{server.Id}:{skill.Name}",
                    SourceScope = EffectiveSkillSourceScope.Connector,
                    SourceOwnerId = server.Id,
                    Name = $"{server.Name} / {skill.Name}",
                    Description = skill.Description,
                    Mode = SkillAttachmentMode.Trusted, // Documentation only. Execution always goes through connector policy.
                    PackageHash = server.LocalArtifactDigest ?? server.LocalImageDigest!,
                    HasResources = skill.References.Count > 0,
                    ConnectorSkill = skill,
                });
            }
        }
        return manifest;
    }

    private static EffectiveSkillManifestEntry? TryCreateAgentEntry(
        string agentId,
        AgentSkillAttachmentDefinition attachment,
        Dictionary<string, SkillDefinition> skills,
        string? actingUserId)
    {
        if (!skills.TryGetValue(attachment.SkillId, out SkillDefinition? skill))
        {
            return null;
        }

        if (!skill.Enabled)
        {
            return null;
        }

        if (!GatewayOwnershipAccess.CallerCanUse(actingUserId, skill.Scope, skill.OwnerUserId))
        {
            return null;
        }

        return new EffectiveSkillManifestEntry
        {
            SkillId = skill.SkillId,
            SourceScope = EffectiveSkillSourceScope.Agent,
            SourceOwnerId = agentId,
            Mode = attachment.Mode,
            Context = attachment.Context,
            HasResources = skill.HasResources,
            HasScripts = skill.HasScripts,
            Name = skill.Name,
            Description = skill.Description,
            PackageHash = skill.PackageHash,
            ImportTimestamp = skill.ImportTimestamp,
        };
    }

}
