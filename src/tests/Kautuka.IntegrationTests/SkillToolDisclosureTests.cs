using Kautuka.Gateway.Domain.Connectors;
using Kautuka.Gateway.Domain.Execution;

using Microsoft.Extensions.AI;

namespace Kautuka.IntegrationTests;

public sealed class SkillToolDisclosureTests
{
    private const string SkillId = "mcp:office:create-pptx";
    private static readonly EffectiveSkillManifestEntry skill = new()
    {
        SourceOwnerId = "office",
        SkillId = SkillId,
        ConnectorSkill = new ConnectorSkill("create-pptx", "Slides", """
            ---
            name: create-pptx
            description: Slides
            metadata:
              kautuka-tools: "create_pptx render_document foreign disabled load_skill"
            ---
            Use a title slide.
            """, []),
    };

    private static (SkillToolDisclosure Disclosure, ChatOptions Options) Configure(List<string> active, bool revoked = false)
    {
        var disclosure = new SkillToolDisclosure();
        var catalogue = new AgentToolSurfaceCatalogue();
        var options = new ChatOptions { Tools = [] };
        foreach (string name in new[] { "load_skill", "create_pptx", "render_document", "foreign", "disabled", "ordinary" })
        {
            catalogue.Entries.Add(new AgentToolSurfaceEntry
            {
                Name = name,
                Source = name == "load_skill" ? AgentToolSurfaceSources.Skill : AgentToolSurfaceSources.Mcp,
                SourceId = name == "foreign" ? "other" : "office",
            });
            if (name == "disabled" || (revoked && name == "create_pptx"))
                continue;
            AIFunction tool = AIFunctionFactory.Create(() => "ok", name);
            options.Tools.Add(name == "create_pptx" ? new ApprovalRequiredAIFunction(tool) : tool);
        }
        Assert.True(disclosure.Configure([skill], catalogue, options, active));
        return (disclosure, options);
    }

    [Fact]
    public void ActivationKeepsPolicyAndOnlyExposesOwnedFunctionsOnNextIteration()
    {
        List<string> active = [];
        var (scope, options) = Configure(active);
        Assert.Equal(["load_skill", "foreign", "ordinary"], options.Tools!.Select(t => t.Name));
        var turn = new FunctionInvocationContext { Options = options, Iteration = 1 };
        Assert.Throws<InvalidOperationException>(() => scope.CheckInvocation("create_pptx", turn));
        scope.Activate("mcp:other:create-pptx", turn);
        Assert.Empty(active);
        scope.Activate(SkillId, turn);
        scope.Activate(SkillId, turn);
        Assert.Equal([SkillId], active);
        Assert.Equal(["load_skill", "foreign", "ordinary", "create_pptx", "render_document"], options.Tools!.Select(t => t.Name));
        Assert.IsType<ApprovalRequiredAIFunction>(options.Tools![3]);
        Assert.Throws<InvalidOperationException>(() => scope.CheckInvocation("create_pptx", turn));
        turn.Iteration++;
        scope.CheckInvocation("create_pptx", turn);
        Assert.DoesNotContain(Configure([]).Options.Tools!, t => t.Name == "create_pptx");
    }

    [Fact]
    public void SingleSharedFunctionIsPublishedOnceAcrossConcurrentSkillLoads()
    {
        var disclosure = new SkillToolDisclosure();
        var catalogue = new AgentToolSurfaceCatalogue
        {
            Entries = [new() { Source = AgentToolSurfaceSources.Mcp, SourceId = "office", Name = "render_document" }],
        };
        var options = new ChatOptions { Tools = [AIFunctionFactory.Create(() => "ok", "render_document")] };
        var second = new EffectiveSkillManifestEntry
        {
            SkillId = "mcp:office:edit-pptx",
            SourceOwnerId = "office",
            ConnectorSkill = skill.ConnectorSkill,
        };
        List<string> active = [];
        Assert.True(disclosure.Configure([skill, second], catalogue, options, active));
        Assert.Empty(options.Tools!);
        var turn = new FunctionInvocationContext { Options = options, Iteration = 1 };
        Parallel.Invoke(() => disclosure.Activate(SkillId, turn), () => disclosure.Activate(second.SkillId, turn));
        Assert.Equal(2, active.Count);
        Assert.Equal("render_document", Assert.Single(options.Tools!).Name);
    }

    [Fact]
    public void RestoreOnlyKnownSkillsFromSessionState()
    {
        using var saved = System.Text.Json.JsonDocument.Parse($$"""
            {"stateBag":{"KautukaActiveConnectorSkills":["{{SkillId}}","removed"]} }
            """);
        var restored = SkillToolDisclosure.ReadActive(saved.RootElement);
        var (_, options) = Configure(restored);
        Assert.Equal([SkillId], restored);
        Assert.Contains(options.Tools!, t => t.Name == "create_pptx");
        Assert.Empty(SkillToolDisclosure.ReadActive(null));
    }

    [Fact]
    public void ResumeIntersectsActiveSkillsWithCurrentGrant()
    {
        var (scope, options) = Configure([SkillId]);
        Assert.IsType<ApprovalRequiredAIFunction>(options.Tools!.Single(t => t.Name == "create_pptx"));
        scope.CheckInvocation("create_pptx", new FunctionInvocationContext { Options = options, Iteration = 1 });
        Assert.DoesNotContain(Configure([SkillId], true).Options.Tools!, t => t.Name == "create_pptx");
    }
}
