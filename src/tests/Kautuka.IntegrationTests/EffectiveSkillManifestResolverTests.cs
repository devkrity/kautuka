using Kautuka.Gateway.Domain.Skills;

namespace Kautuka.IntegrationTests;

public sealed class EffectiveSkillManifestResolverTests
{
    private readonly EffectiveSkillManifestResolver resolver = new();

    [Fact]
    public void ResolveStandaloneIncludesOnlyEnabledAgentSkills()
    {
        PlatformConfiguration configuration = new()
        {
            Skills =
            [
                CreateSkill("docs-skill", hasResources: true, hasScripts: false),
                CreateSkill("shell-skill", hasResources: true, hasScripts: true),
                CreateSkill("disabled-catalog-skill", hasResources: true, hasScripts: true, enabled: false),
            ],
        };

        AgentDefinition agent = new()
        {
            Id = "agent-a",
            SkillAttachments =
            [
                new AgentSkillAttachmentDefinition { SkillId = "docs-skill", Mode = SkillAttachmentMode.Trusted },
                new AgentSkillAttachmentDefinition { SkillId = "shell-skill", Mode = SkillAttachmentMode.RequireApproval },
                new AgentSkillAttachmentDefinition { SkillId = "disabled-catalog-skill", Mode = SkillAttachmentMode.Trusted },
                new AgentSkillAttachmentDefinition { SkillId = "disabled-skill", Mode = SkillAttachmentMode.Disabled },
            ],
        };

        IReadOnlyList<EffectiveSkillManifestEntry> manifest = resolver.Resolve(configuration, agent, actingUserId: null);

        Assert.Collection(
            manifest.OrderBy(entry => entry.SkillId, StringComparer.Ordinal),
            entry =>
            {
                Assert.Equal("docs-skill", entry.SkillId);
                Assert.Equal(EffectiveSkillSourceScope.Agent, entry.SourceScope);
                Assert.Equal(SkillAttachmentMode.Trusted, entry.Mode);
                Assert.True(entry.HasResources);
                Assert.False(entry.HasScripts);
            },
            entry =>
            {
                Assert.Equal("shell-skill", entry.SkillId);
                Assert.Equal(EffectiveSkillSourceScope.Agent, entry.SourceScope);
                Assert.Equal(SkillAttachmentMode.RequireApproval, entry.Mode);
                Assert.True(entry.HasResources);
                Assert.True(entry.HasScripts);
            });
    }

    [Fact]
    public void ResolveOmitsAnotherUsersSkill()
    {
        PlatformConfiguration configuration = new()
        {
            Skills =
            [
                CreateSkill("shared-skill", hasResources: true, hasScripts: false),
                CreateSkill("own-skill", hasResources: true, hasScripts: true, scope: "user", ownerUserId: "user-a"),
                CreateSkill("foreign-skill", hasResources: true, hasScripts: true, scope: "user", ownerUserId: "user-b"),
            ],
        };

        AgentDefinition agent = new()
        {
            Id = "agent-a",
            SkillAttachments =
            [
                new AgentSkillAttachmentDefinition { SkillId = "shared-skill", Mode = SkillAttachmentMode.Trusted },
                new AgentSkillAttachmentDefinition { SkillId = "own-skill", Mode = SkillAttachmentMode.Trusted },
                new AgentSkillAttachmentDefinition { SkillId = "foreign-skill", Mode = SkillAttachmentMode.Trusted },
            ],
        };

        IReadOnlyList<EffectiveSkillManifestEntry> manifest = resolver.Resolve(configuration, agent, "user-a");

        Assert.Equal(["own-skill", "shared-skill"], manifest.Select(entry => entry.SkillId).OrderBy(id => id, StringComparer.Ordinal));
    }

    [Fact]
    public void ResolveRejectsSkillIdsThatDifferOnlyByCase()
    {
        PlatformConfiguration configuration = new()
        {
            Skills =
            [
                CreateSkill("docs-skill", hasResources: true, hasScripts: false),
                CreateSkill("Docs-Skill", hasResources: false, hasScripts: true),
            ],
        };

        AgentDefinition agent = new()
        {
            Id = "agent-a",
            SkillAttachments =
            [
                new AgentSkillAttachmentDefinition { SkillId = "docs-skill", Mode = SkillAttachmentMode.Trusted },
            ],
        };

        Assert.Throws<InvalidOperationException>(() => resolver.Resolve(configuration, agent, actingUserId: null));
    }

    [Theory]
    [InlineData(true, "owner", true, true)]
    [InlineData(true, "owner", false, false)]
    [InlineData(false, "owner", true, false)]
    [InlineData(true, "someone-else", true, false)]
    public void ConnectorDocumentationRequiresCurrentGrant(bool enabled, string caller, bool sameImage, bool expected)
    {
        var current = new EffectiveSkillManifestResolver(new Kautuka.Gateway.Infrastructure.Agents.ToolExecutionPolicyService());
        string digest = new('a', 64);
        PlatformConfiguration configuration = new()
        {
            McpServers = [new()
            {
                Id = "bundle", Name = "Documents", Scope = "user", OwnerUserId = "owner",
                Enabled = enabled, Transport = McpTransport.Container,
                LocalArtifactDigest = digest, RuntimeArtifactSourceDigest = sameImage ? digest : new string('b', 64),
                LocalImageDigest = "sha256:" + digest,
                LocalSkills = [new("pptx", "Slides", "Instructions", new(StringComparer.Ordinal))],
            }],
        };
        AgentDefinition agent = new()
        {
            Id = "example",
            SuperExecMode = "disabled",
            McpBindings = [new() { ConnectorId = "bundle", Context = "OwnContext" }],
        };
        var result = current.Resolve(configuration, agent, caller);
        if (!expected)
        {
            Assert.Empty(result);
            return;
        }
        var skill = Assert.Single(result);
        Assert.False(skill.HasScripts);
        Assert.Equal("mcp:bundle:pptx", skill.SkillId);
        Assert.Equal("Instructions", skill.ConnectorSkill?.Instructions);
        Assert.Empty(current.Resolve(configuration, new AgentDefinition { Id = "example" }, caller));
    }

    [Theory]
    [InlineData(null, true, false, false, true)]
    [InlineData(null, false, false, false, false)]
    [InlineData(null, true, true, false, false)]
    [InlineData(null, true, false, true, false)]
    [InlineData("bundle.mcpb", true, false, false, false)]
    [InlineData("bundle.mcpb", true, true, true, true)]
    [InlineData("bundle.mcpb", false, true, true, false)]
    public void ContainerSkillsRequireVerifiedImageAndMatchingPackageWhenBundled(
        string? bundle, bool validImage, bool localSource, bool runtimeSource, bool expected)
    {
        var resolver = new EffectiveSkillManifestResolver(new Kautuka.Gateway.Infrastructure.Agents.ToolExecutionPolicyService());
        string digest = new('a', 64);
        string image = validImage ? "sha256:" + new string('b', 64) : "latest";
        PlatformConfiguration configuration = new()
        {
            McpServers = [new()
            {
                Id = "example", Name = "Example", Scope = "user", OwnerUserId = "owner",
                Enabled = true, Transport = McpTransport.Container, BundlePath = bundle,
                LocalArtifactDigest = localSource ? digest : null, RuntimeArtifactSourceDigest = runtimeSource ? digest : null,
                LocalImageDigest = image,
                LocalSkills = [new("demo", "Description", "Instructions", new(StringComparer.Ordinal))],
            }],
        };
        AgentDefinition agent = new()
        {
            Id = "agent",
            SuperExecMode = "disabled",
            McpBindings = [new() { ConnectorId = "example", Context = "OwnContext" }],
        };
        Assert.Empty(resolver.Resolve(configuration, agent, "someone-else"));
        var result = resolver.Resolve(configuration, agent, "owner");
        if (expected)
            Assert.Equal(localSource ? digest : image, Assert.Single(result).PackageHash);
        else
            Assert.Empty(result);
    }

    private static SkillDefinition CreateSkill(
        string skillId,
        bool hasResources,
        bool hasScripts,
        bool enabled = true,
        string scope = "system",
        string? ownerUserId = null)
        => new()
        {
            SkillId = skillId,
            Name = skillId,
            Description = $"Description for {skillId}",
            ImportTimestamp = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero),
            PackageHash = $"hash-{skillId}",
            Status = "ready",
            PackagePath = $"data/skills/{skillId}",
            HasResources = hasResources,
            HasScripts = hasScripts,
            Enabled = enabled,
            Scope = scope,
            OwnerUserId = ownerUserId,
        };
}
