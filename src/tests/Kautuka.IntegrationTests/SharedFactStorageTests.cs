namespace Kautuka.IntegrationTests;

public sealed class SharedFactStorageTests
{
    [Fact]
    public void SharedSelfLookupAcceptsFirstPersonSavesAndEditsWithoutOverridingVerifiedSubjects()
    {
        using var fixture = new ChatMemoryAssemblerTests.MemoryFixture();
        var repo = fixture.Repository;
        var direct = new GatewayMemoryFact("direct", "agent", "diary", "alice", "Commute", "I ride the tram.",
            "general", "owner", 1, "2026-04-01", "2026-04-01");
        var sister = direct with { Id = "sister", Content = "My sister drives." };
        var named = direct with
        {
            Id = "named",
            Source = "model-extraction",
            Content = "I give Nia a lift.",
            SourceQuote = "I give Nia a lift.",
            SubjectKey = "named:Nia"
        };
        repo.UpsertMemoryFacts("store", [direct, sister, named]);
        foreach (var note in new[] { direct, sister, named })
            Assert.True(repo.SetFactSharing("store", "diary", "alice", note.Id, true));
        IReadOnlyList<GatewayMemoryFact> Search(string query)
            => repo.Search("store", "diary", "alice", query, 0.6, 5, [], selfOnly: true, sharedOnly: true);
        Assert.Equal(direct.Id, Assert.Single(Search("commute")).Id);
        Assert.Empty(Search("drives"));
        Assert.Empty(Search("lift"));
        repo.UpsertMemoryFacts("store", [named with { Content = "I cycle.", SourceQuote = null, SubjectKey = null }]);
        Assert.Equal(named.Id, Assert.Single(Search("cycle")).Id);
    }

    [Fact]
    public void GrantsLimitSearchToTheCurrentValueBeforeRankingAndNeverExposeTheSource()
    {
        using var fixture = new ChatMemoryAssemblerTests.MemoryFixture();
        var repo = fixture.Repository;
        var own = new GatewayMemoryFact("own", "agent", "diary", "alice", "Ceramics commute",
            "The owner normally takes the train to ceramics.", "routine", "model-extraction", 0.95,
            "2026-04-01", "2026-04-01", "private-chat")
        { SourceQuote = "From Hawthorn I go by train.", SubjectKey = "self" };
        var guest = own with { Id = "guest", Content = "Nia takes the bus to ceramics.", SubjectKey = "named:Nia", UpdatedAt = "2026-04-02" };
        var hidden = own with { Id = "hidden", Content = "Ceramics ceramics ceramics", UpdatedAt = "2026-04-03" };
        repo.UpsertMemoryFacts("store", [own, guest, hidden]);
        IReadOnlyList<GatewayMemoryFact> Search(string query, bool self = false)
            => repo.Search("store", "diary", "alice", query, 0.6, 1, [], selfOnly: self, includeSourceQuotes: true, sharedOnly: true);

        Assert.Empty(Search("ceramics"));
        Assert.False(repo.SetFactSharing("store", "diary", "bob", own.Id, true));
        Assert.False(repo.SetFactSharing("store", "other", "alice", own.Id, true));
        Assert.True(repo.SetFactSharing("store", "diary", "alice", own.Id, true));
        Assert.True(repo.SetFactSharing("store", "diary", "alice", own.Id, true));
        Assert.Equal([own.Id], repo.ListSharedFacts("store", "diary", "alice"));
        Assert.Empty(repo.ListSharedFacts("store", "diary", "bob"));
        Assert.Empty(repo.ListSharedFacts("store", "other", "alice"));
        Assert.Empty(repo.Search("store", "diary", "bob", "ceramics", 0.6, 1, [], sharedOnly: true));
        Assert.Empty(repo.Search("store", "other", "alice", "ceramics", 0.6, 1, [], sharedOnly: true));
        Assert.Empty(repo.Search("store", "diary", "alice", "irrelevant", 0.6, 1, [own.Id], sharedOnly: true));
        Assert.Empty(Search("Hawthorn"));
        Assert.Empty(Search("routine"));
        Assert.Empty(Search("What do I normally use?"));
        Assert.True(repo.SetFactSharing("store", "diary", "alice", guest.Id, true));
        var found = Assert.Single(Search("ceramics", self: true));
        Assert.Equal(own.Id, found.Id);
        Assert.Equal(own.Content, found.Content);
        Assert.Null(found.SessionId);
        Assert.Null(found.SubjectKey);
        Assert.Null(found.SourceQuote);

        var changed = own with
        {
            Id = "replacement",
            Replaces = own,
            UpdatedAt = "2026-05-01",
            Content = "The owner now cycles to ceramics.",
            SourceQuote = "I cycle now."
        };
        repo.UpsertMemoryFacts("store", [changed], extractionJobId: "change");
        Assert.Empty(Search("train"));
        Assert.Equal(changed.Content, Assert.Single(Search("cycles")).Content);
        Assert.False(repo.SetFactSharing("store", "diary", "bob", own.Id, false));
        Assert.True(repo.SetFactSharing("store", "diary", "alice", own.Id, false));
        Assert.Empty(Search("cycles"));
    }

    [Fact]
    public void GrantFollowsOwnerEditsAndEndsOnDeletionEvenIfTheIdIsReused()
    {
        using var fixture = new ChatMemoryAssemblerTests.MemoryFixture();
        var repo = fixture.Repository;
        var fact = new GatewayMemoryFact("place", "agent", "diary", "alice", "Studio inventory",
            "The studio keeps aprons in the red cupboard.", "general", "owner", 1, "2026-04-01", "2026-04-01");
        repo.UpsertMemoryFacts("store", [fact]);
        Assert.True(repo.SetFactSharing("store", "diary", "alice", fact.Id, true));
        var edited = fact with { Content = "The studio keeps aprons in the blue cupboard." };
        repo.UpsertMemoryFacts("store", [edited]);
        IReadOnlyList<GatewayMemoryFact> Search(string query)
            => repo.Search("store", "diary", "alice", query, 0.6, 1, [], sharedOnly: true);
        Assert.Empty(Search("red"));
        Assert.Empty(Search("Where does the studio keep its first-aid kit?"));
        Assert.Equal(edited.Content, Assert.Single(Search("Where can I find an apron?")).Content);
        Assert.True(repo.DeleteMemoryFact("store", fact.Id));
        repo.UpsertMemoryFacts("store", [edited]);
        Assert.Single(repo.ListMemoryFacts("store"));
        Assert.Empty(repo.ListSharedFacts("store", "diary", "alice"));
        Assert.Empty(Search("blue"));
    }
}
