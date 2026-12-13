using Kautuka.Gateway.Domain.Channels;
using Kautuka.Gateway.Domain.Memory;

using Microsoft.Extensions.Logging.Abstractions;

namespace Kautuka.IntegrationTests;

public sealed class DurableFactRecallTests
{
    [Fact]
    public async Task CurrentAndPreviousOwnerEvidenceIsScopedAndSurvivesOnlyWhileTheFactIsActive()
    {
        using var fixture = new ChatMemoryAssemblerTests.MemoryFixture();
        var repo = fixture.Repository;
        var definitions = new SqliteAgentDefinitionStore(fixture.Configuration);
        var state = GatewayState.Create(new KautukaDatabase(fixture.Configuration), NullLogger<GatewayState>.Instance,
            definitions, new SqliteAgentRuntimeSessionRepository(fixture.Database), new SqliteAgentRuntimeRunRepository(fixture.Database),
            repo, new GatewayMemoryStore());
        state.Database.EnsureReady();
        var channels = new ChannelAttachmentRegistry(state, null!, null!, NullLogger<ChannelAttachmentRegistry>.Instance);
        var helper = new AgentDefinition { Id = "diary", OwnerUserId = "alice" };
        var config = new Config(new PlatformConfiguration { Agents = [helper] });
        state.AgentStorageLocators["diary"] = "own-store";
        using var db = fixture.Database.OpenCurrentConnection("own-store");
        using var session = db.CreateCommand();
        session.CommandText = "INSERT INTO runtime_sessions(id,target_type,target_id,owner_user_id,originator,created_at,updated_at) VALUES ('fresh','agent','diary','alice','chat','2026-06-01','2026-06-01')";
        await session.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        var old = new GatewayMemoryFact("old", "agent", "diary", "alice", "Travel", "Takes a train", "routine", "model-extraction",
            0.9, "2026-01-01T00:00:00Z", "2026-01-01T00:00:00Z", "original-session")
        { SubjectKey = "self", SourceQuote = "I take the train to ceramics." };
        repo.UpsertMemoryFacts("own-store", [old], extractionJobId: "original");
        var changed = old with
        {
            Id = "new",
            Content = "Travels by bike",
            SourceQuote = "I cycle to ceramics now.",
            SessionId = "change-session",
            UpdatedAt = "2026-05-01T00:00:00Z",
            Replaces = old
        };
        repo.UpsertMemoryFacts("own-store", [changed], extractionJobId: "change");
        var inventory = old with
        {
            Id = "aprons",
            Title = "Studio inventory",
            Content = "The studio keeps aprons by reception.",
            SourceQuote = "We keep spare aprons in the teal cupboard at the studio.",
            SubjectKey = "group"
        };
        repo.UpsertMemoryFacts("own-store", [inventory]);
        var assembler = new ChatMemoryAssembler(repo, new DefaultMemoryScopePolicy(), config, state,
            new KautukaAiClientFactory([], null!), definitions, NullLogger<ChatMemoryAssembler>.Instance, channels);
        var builder = new SourceAwareMemoryContextBuilder(new DefaultMemoryFactFormatter(config), config);
        async Task<string> Ask(string question, string owner = "alice", bool privateReply = true)
            => builder.Build(await assembler.AssembleAsync("agent", "diary", question, owner, "fresh", privateReply, TestContext.Current.CancellationToken));

        string current = await Ask("How do I get to ceramics now?");
        Assert.Contains("I cycle to ceramics now.", current, StringComparison.Ordinal);
        Assert.DoesNotContain("train", current, StringComparison.OrdinalIgnoreCase);
        string historical = await Ask("How did I get to ceramics before?");
        Assert.Contains("Previous, recorded 2026-01-01, replaced 2026-05-01", historical, StringComparison.Ordinal);
        Assert.Contains("I take the train to ceramics.", historical, StringComparison.Ordinal);
        Assert.Contains("Current, recorded 2026-05-01", historical, StringComparison.Ordinal);
        Assert.Empty(await Ask("Where are the microscope lenses?"));
        Assert.Empty(await Ask("Where does the studio keep its first-aid kit?"));
        Assert.Contains("teal cupboard", await Ask("Where can I find a spare apron at the studio?"), StringComparison.Ordinal);
        Assert.Empty(repo.Search("own-store", "diary", "alice", "Where does the studio keep its first-aid kit?", 0.6, 1,
            [inventory.Id], includeSourceQuotes: true));
        Assert.Empty(await Ask("How did I get there before?", "bob"));
        Assert.Empty(await Ask("How did I get to ceramics before?", "bob"));
        Assert.DoesNotContain("train", await Ask("What was my travel routine before?", privateReply: false), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(repo.PriorVersions("own-store", "other-helper", "alice", [old.Id], 0.6, 3));
        Assert.Empty(repo.PriorVersions("own-store", "diary", "bob", [old.Id], 0.6, 3));
        Assert.True(repo.DeleteMemoryFact("own-store", old.Id));
        Assert.Empty(await Ask("How did I get to ceramics before?"));
        Assert.Empty(repo.PriorVersions("own-store", "diary", "alice", [old.Id], 0.6, 3));
    }

    [Fact]
    public async Task SavedFactsSurviveSourcePruningAndRespectOwnerEditsDeletionAndScope()
    {
        using var fixture = new ChatMemoryAssemblerTests.MemoryFixture();
        var repo = fixture.Repository;
        using var db = fixture.Database.OpenCurrentConnection("own-store");
        using var seed = db.CreateCommand();
        seed.CommandText = """
            INSERT INTO runtime_sessions(id,target_type,target_id,owner_user_id,originator,created_at,updated_at)
            VALUES ('fresh','agent','diary','alice','chat','2026-06-01','2026-06-01'),
                   ('source','agent','diary','alice','chat','2026-05-01','2026-05-01');
            INSERT INTO runtime_session_messages(session_id,sequence,message_id,message_json)
            VALUES ('source',1,'m1',json_object('role','user','source','narad','internal',0,'compact',0,'content','I usually ride the tram.','timestamp','2026-05-01T12:00:00Z')),
                   ('source',2,'m2',json_object('role','user','source','narad','internal',0,'compact',0,'content','Nia takes the bus.','timestamp','2026-05-01T12:05:00Z'));
            """;
        await seed.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        var own = new GatewayMemoryFact("own", "agent", "diary", "alice", "Transportation preference", "The owner usually rides the tram.",
            "routine", "model-extraction", 0.9, "2026-05-01", "2026-05-01", "source")
        { SubjectKey = "self", SourceQuote = "I usually ride the tram." };
        var guest = own with { Id = "guest", SubjectKey = "person:nia", Content = "Nia takes the bus.", SourceQuote = "Nia takes the bus." };
        repo.UpsertMemoryFacts("own-store", [own, guest]);
        const string alternatives = "transportation, commute, travel, \"get around\"";
        const string question = "How do I usually get around?";
        var evidence = Assert.Single(repo.SearchSavedFacts("own-store", "diary", "alice", "fresh", alternatives, question, 0.6, 1, true));
        Assert.Equal(own.Content, evidence.Content);
        Assert.Equal("own", evidence.SourceId);
        Assert.Equal(own.UpdatedAt, evidence.UpdatedAt);
        Assert.Empty(repo.SearchSavedFacts("own-store", "diary", "alice", "fresh", alternatives, "What do I usually put in lunchboxes?", 0.6, 4, true));
        Assert.Empty(repo.SearchSavedFacts("own-store", "diary", "alice", "fresh", alternatives, "Where do I keep my first-aid kit?", 0.6, 4, true));
        Assert.Empty(repo.SearchSavedFacts("own-store", "diary", "bob", "fresh", alternatives, question, 0.6, 4, true));
        seed.CommandText = "DELETE FROM runtime_sessions WHERE id='source'";
        await seed.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        var saved = Assert.Single(repo.SearchSavedFacts("own-store", "diary", "alice", "fresh", alternatives, question, 0.6, 4, true));
        Assert.Equal(own.Content, saved.Content);
        var edited = own with { Content = "The owner now cycles.", UpdatedAt = "2026-06-02", SourceQuote = null };
        repo.UpsertMemoryFacts("own-store", [edited]);
        Assert.Empty(repo.SearchSavedFacts("own-store", "diary", "alice", "fresh", alternatives, question, 0.6, 4, true));
        var general = repo.SearchSavedFacts("own-store", "diary", "alice", "fresh", alternatives, "Transportation preference?", 0.6, 4, false);
        saved = Assert.Single(general, f => f.SourceId == own.Id);
        Assert.Null(Assert.Single(repo.Search("own-store", "diary", "alice", "transportation", 0.6, 4, [], includeSourceQuotes: true),
            fact => fact.Id == own.Id).SourceQuote);
        Assert.Equal(edited.Content, saved.Content);
        Assert.Equal(edited.UpdatedAt, saved.UpdatedAt);
        Assert.True(repo.DeleteMemoryFact("own-store", own.Id));
        Assert.Empty(repo.SearchSavedFacts("own-store", "diary", "alice", "fresh", alternatives, question, 0.6, 4, true));
    }

    private sealed class Config(PlatformConfiguration value) : IPlatformConfigurationProvider
    {
        public PlatformConfiguration GetCurrent() => value;
    }
}
