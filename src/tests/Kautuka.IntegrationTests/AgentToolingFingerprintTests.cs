using System.Text.Json.Nodes;

namespace Kautuka.IntegrationTests;

public sealed class AgentToolingFingerprintTests
{
    [Fact]
    public void PersonaSystemPromptAndTestConnectionMetadataDoNotChangeFingerprint()
    {
        AgentDefinition baseline = CreateAgent();
        PlatformConfiguration config = CreateConfig("ghcr.io/example/mcp:v1", toolCount: 2, toolNames: ["search"]);

        AgentDefinition personaChanged = CreateAgent(systemPrompt: "other prompt", personaTone: "formal");
        PlatformConfiguration metadataChanged = CreateConfig("ghcr.io/example/mcp:v1", toolCount: 9, toolNames: ["other"], updatedAt: "2026-08-27T00:00:00.0000000+00:00");

        Assert.Equal(AgentToolingFingerprint.Compute(baseline, config), AgentToolingFingerprint.Compute(personaChanged, config));
        Assert.Equal(AgentToolingFingerprint.Compute(baseline, config), AgentToolingFingerprint.Compute(baseline, metadataChanged));
    }

    [Fact]
    public void BindingOrConnectorImageChangesFingerprint()
    {
        AgentDefinition agent = CreateAgent();
        PlatformConfiguration config = CreateConfig("ghcr.io/example/mcp:v1");
        string original = AgentToolingFingerprint.Compute(agent, config);

        AgentDefinition rebound = CreateAgent(connectorId: "other-mcp");
        PlatformConfiguration imageChanged = CreateConfig("ghcr.io/example/mcp:v2");

        Assert.NotEqual(original, AgentToolingFingerprint.Compute(rebound, config));
        Assert.NotEqual(original, AgentToolingFingerprint.Compute(agent, imageChanged));
    }

    [Theory]
    [InlineData("""[{"skillId":"roll-dice","mode":2}]""", SkillExecutionContext.Isolated)]
    [InlineData("""[{"skillId":"roll-dice","mode":2,"context":null}]""", SkillExecutionContext.Isolated)]
    [InlineData("""[{"skillId":"roll-dice","mode":2,"context":"AgentContext"}]""", SkillExecutionContext.AgentSandbox)]
    [InlineData("""[{"skillId":"roll-dice","mode":2,"context":"OwnContextWithAgentFiles"}]""", SkillExecutionContext.WithEditableAgentFiles)]
    [InlineData("""[{"skillId":"roll-dice","mode":2,"context":"OwnContextWithReadOnlyAgentFiles"}]""", SkillExecutionContext.WithAgentFiles)]
    [InlineData("""[{"skillId":"roll-dice","mode":2,"context":"OwnContextWithEditableAgentFiles"}]""", SkillExecutionContext.WithEditableAgentFiles)]
    public void SavedSkillUsesItsExplicitContextOrTheIsolatedDefault(string attachmentJson, string expectedContext)
    {
        var agent = new AgentDefinition { Id = "agent-alpha", Name = "Agent Alpha" };
        var saved = AgentDefinitionSerializer.Serialize(agent) with
        {
            SkillAttachmentsJson = attachmentJson,
        };
        var config = new PlatformConfiguration
        {
            Skills = [new SkillDefinition { SkillId = "roll-dice", PackageHash = "dice" }],
        };

        AgentDefinition restored = AgentDefinitionSerializer.Deserialize(saved);
        AgentDefinition explicitContext = AgentDefinitionSerializer.Deserialize(saved with
        {
            SkillAttachmentsJson = $$"""[{"skillId":"roll-dice","mode":2,"context":"{{expectedContext}}"}]""",
        });

        Assert.Equal(AgentToolingFingerprint.Compute(explicitContext, config), AgentToolingFingerprint.Compute(restored, config));
        AgentSkillAttachmentDefinition attachment = Assert.Single(restored.SkillAttachments);
        Assert.Equal(SkillAttachmentMode.RequireApproval, attachment.Mode);
        Assert.Equal(expectedContext, attachment.Context);
    }

    [Fact]
    public void CaseVariantSkillIdsAreRejected()
    {
        var unrelated = new AgentDefinition
        {
            Id = "plain-agent",
            Name = "Plain",
            SkillAttachments =
            [
                new AgentSkillAttachmentDefinition
                {
                    SkillId = "roll-dice",
                    Mode = SkillAttachmentMode.Trusted,
                },
            ],
        };
        var config = new PlatformConfiguration
        {
            Skills =
            [
                new SkillDefinition { SkillId = "AuditSkill", PackageHash = "audit-upper" },
                new SkillDefinition { SkillId = "auditskill", PackageHash = "audit-lower" },
                new SkillDefinition { SkillId = "roll-dice", PackageHash = "dice" },
            ],
        };

        Assert.Throws<InvalidOperationException>(() => AgentToolingFingerprint.Compute(unrelated, config));
    }

    [Fact]
    public void CallerAndEndpointChangeTheCacheFingerprint()
    {
        AgentDefinition agent = CreateAgent();
        PlatformConfiguration config = CreateConfig("ghcr.io/example/mcp:v1");
        string shared = AgentToolingFingerprint.Compute(agent, config);

        string first = AgentToolingFingerprint.WithCaller(shared, "user-a", [("docs-mcp", "https://a.example/mcp")]);
        string second = AgentToolingFingerprint.WithCaller(shared, "user-b", [("docs-mcp", "https://b.example/mcp")]);

        Assert.Equal(shared, AgentToolingFingerprint.WithCaller(shared, null, []));
        Assert.NotEqual(shared, first);
        Assert.NotEqual(first, second);
    }

    private static AgentDefinition CreateAgent(string connectorId = "docs-mcp", string systemPrompt = "hello", string personaTone = "warm")
        => new()
        {
            Id = "agent-alpha",
            Name = "Agent Alpha",
            SystemPrompt = systemPrompt,
            Persona = new JsonObject { ["tone"] = personaTone },
            McpBindings =
            [
                new AgentMcpBindingDefinition
                {
                    ConnectorId = connectorId,
                    Context = "OwnContext",
                },
            ],
        };

    private static PlatformConfiguration CreateConfig(
        string image,
        int? toolCount = 1,
        IReadOnlyList<string>? toolNames = null,
        string updatedAt = "2026-01-01T00:00:00.0000000+00:00")
        => new()
        {
            McpServers =
            [
                new McpServerDefinition
                {
                    Id = "docs-mcp",
                    Name = "Docs",
                    Transport = McpTransport.Container,
                    ContainerImage = image,
                    Enabled = true,
                    ToolCount = toolCount,
                    ToolNames = toolNames,
                    UpdatedAt = updatedAt,
                },
                new McpServerDefinition
                {
                    Id = "other-mcp",
                    Name = "Other",
                    Transport = McpTransport.Container,
                    ContainerImage = image,
                    Enabled = true,
                },
            ],
        };
}
