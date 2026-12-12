using Kautuka.Gateway.Domain.Memory;
using Kautuka.Gateway.Domain.Channels;

using System.Text.Json.Nodes;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kautuka.IntegrationTests;

public sealed class RetainedChatAudienceTests
{
    [Theory]
    [InlineData("narad", null, true)]
    [InlineData("narad", "stage", false)]
    [InlineData("channel", null, false)]
    [InlineData("agent_tool", null, false)]
    [InlineData("workflow", null, false)]
    [InlineData("hitl", null, false)]
    [InlineData(null, null, false)]
    public void OnlyAuthenticatedDirectMessagesEstablishPrivateAudience(string? source, string? stage, bool expected)
        => Assert.Equal(expected, RetainedChatSearch.IsPrivateReply(source, stage));

    [Theory]
    [InlineData("slack", "D123", "D123", "U123", "alice", true)]
    [InlineData("slack", "D123", "D123", "", "alice", false)]
    [InlineData("slack", "C123", "C123", "U123", "alice", false)]
    [InlineData("slack", "D123", "D456", "U123", "alice", false)]
    [InlineData("slack", "D123", "D123", "U123", "bob", false)]
    [InlineData("telegram", "-100123", "", "", "alice", false)]
    [InlineData("telegram", "12345", "", "", "alice", false)]
    public void PrivateEvidenceRequiresVerifiedMirrorRecipient(string protocol, string routed, string paired,
        string externalUser, string registrationOwner, bool expected)
    {
        var settings = new JsonObject { ["slack_dm_channel_id"] = paired, ["slack_owner_user_id"] = externalUser };
        var registration = new GatewayChannelRegistration("reg", protocol, registrationOwner, "bot", true, settings, "", "");
        Assert.Equal(expected, ChannelOutboundDestinations.IsOwnerOnlyMirror(registration, routed, "alice"));
    }

    [Fact]
    public async Task ReformulatedPrivateLookupDistinguishesCurrentNotesFromRetainedMessages()
    {
        using var fixture = new ChatMemoryAssemblerTests.MemoryFixture();
        var repo = fixture.Repository;
        var definitions = new SqliteAgentDefinitionStore(fixture.Configuration);
        var state = GatewayState.Create(new KautukaDatabase(fixture.Configuration), NullLogger<GatewayState>.Instance,
            definitions, new SqliteAgentRuntimeSessionRepository(fixture.Database), new SqliteAgentRuntimeRunRepository(fixture.Database),
            repo, new GatewayMemoryStore());
        var channels = new ChannelAttachmentRegistry(state, null!, null!, NullLogger<ChannelAttachmentRegistry>.Instance);
        var agent = new AgentDefinition { Id = "local", OwnerUserId = "alice" };
        var config = new Config(new PlatformConfiguration { Agents = [agent] });
        state.AgentStorageLocators[agent.Id] = "local-store";
        using var db = fixture.Database.OpenCurrentConnection("local-store");
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO runtime_sessions(id,target_type,target_id,owner_user_id,originator,created_at,updated_at)
            VALUES ('old','agent','local','alice','chat','2026-01-01','2026-01-01'),
                   ('fresh','agent','local','alice','chat','2026-02-01','2026-02-01');
            INSERT INTO runtime_session_messages(session_id,sequence,message_id,message_json)
            VALUES ('old',1,'m1',json_object('role','user','source','narad','internal',0,'compact',0,
                'content','I use the river ferry.','timestamp','2026-01-01T09:00:00Z'));
            """;
        var ct = TestContext.Current.CancellationToken;
        await cmd.ExecuteNonQueryAsync(ct);
        var fact = new GatewayMemoryFact("trip", "agent", agent.Id, "alice", "Usual transportation", "Uses a river ferry",
            "routine", "model-extraction", 0.98, "2026-01-01", "2026-01-01", "old")
        { SubjectKey = "self", SourceQuote = "I use the river ferry." };
        repo.UpsertMemoryFacts("local-store", [fact], extractionJobId: "capture");
        var provider = new ChatHistoryToolProvider(repo, state, config, channels);
        var catalogue = new AgentToolCatalog([provider], new SqliteAgentToolSurfaceStore(fixture.Database, definitions), config);
        async Task<string> Ask(string? original, bool direct = true, string search = "transportation, commute, travel")
        {
            var context = new AgentToolContext(agent, agent.Id, "alice", null!, null!, SessionId: "fresh",
                PrivateReply: direct, OwnerQuestion: original);
            var runTools = await catalogue.BuildRunToolsAsync(context, null, ct);
            var function = Assert.Single(runTools.Tools);
            return (await function.InvokeAsync(new AIFunctionArguments { ["query"] = search }, ct))!.ToString()!;
        }
        Assert.Contains("Uses a river ferry", await Ask("How do I usually get around?"), StringComparison.Ordinal);
        Assert.StartsWith("No matching evidence", await Ask("What do I usually put in lunchboxes?"), StringComparison.Ordinal);
        Assert.StartsWith("No matching evidence", await Ask("Where does the studio keep its first-aid kit?"), StringComparison.Ordinal);
        Assert.Contains("Uses a river ferry", await Ask("How do I usually get around?", search: "transportation"), StringComparison.Ordinal);
        Assert.StartsWith("No matching evidence", await Ask("What do I usually put in lunchboxes?", search: "transportation"), StringComparison.Ordinal);
        Assert.StartsWith("No matching evidence", await Ask("Where does the studio keep its first-aid kit?", search: "transportation"), StringComparison.Ordinal);
        Assert.StartsWith("No matching evidence", await Ask("What do I usually put in lunchboxes?", search: "ferry"), StringComparison.Ordinal);
        Assert.StartsWith("No matching evidence", await Ask("Where does the studio keep its first-aid kit?", search: "ferry"), StringComparison.Ordinal);
        Assert.StartsWith("No matching evidence", await Ask(null), StringComparison.Ordinal);
        Assert.StartsWith("No matching evidence", await Ask("How do I usually get around?", false), StringComparison.Ordinal);
        cmd.CommandText = "DELETE FROM runtime_sessions WHERE id='old'";
        await cmd.ExecuteNonQueryAsync(ct);
        string afterRetention = await Ask("How do I usually get around?");
        Assert.StartsWith("Saved note updated", afterRetention, StringComparison.Ordinal);
        Assert.Contains("Uses a river ferry", afterRetention, StringComparison.Ordinal);
        Assert.DoesNotContain("I use the river ferry.", afterRetention, StringComparison.Ordinal);
        var disabled = new AgentDefinition { Id = agent.Id, OwnerUserId = "alice", Session = new() { HistoryEnabled = false } };
        var pinned = await catalogue.BuildRunToolsAsync(new AgentToolContext(agent, agent.Id, "alice", null!, null!,
            SessionId: "fresh", PrivateReply: true, OwnerQuestion: "How do I usually get around?"), null, ct);
        var oldTool = Assert.Single(pinned.Tools);
        config.Current = new PlatformConfiguration { Agents = [disabled] };
        string denied = (await oldTool.InvokeAsync(new AIFunctionArguments { ["query"] = "transportation" }, ct))!.ToString()!;
        Assert.StartsWith("No matching evidence", denied, StringComparison.Ordinal);
        config.Current = new PlatformConfiguration { Agents = [agent] };
        Assert.True(repo.DeleteMemoryFact("local-store", fact.Id));
        Assert.StartsWith("No matching evidence", await Ask("How do I usually get around?"), StringComparison.Ordinal);
    }

    private sealed class Config(PlatformConfiguration value) : IPlatformConfigurationProvider
    {
        public PlatformConfiguration Current { get; set; } = value;
        public PlatformConfiguration GetCurrent() => Current;
    }
}
