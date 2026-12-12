namespace Kautuka.IntegrationTests;

public sealed class MemoryExtractionStorageTests
{
    [Fact]
    public void ReplacementArchivesOriginalAndReplayCannotDuplicateOrReviveIt()
    {
        using var fixture = new ChatMemoryAssemblerTests.MemoryFixture();
        var store = fixture.Repository;
        var original = NewFact("original-0", "Travels by tram.") with { SourceQuote = "I take the tram.", SubjectKey = "self" };
        var guest = NewFact("original-1", "Nia drives.");
        var first = store.UpsertMemoryFacts("diary", [original, guest], extractionJobId: "original");
        Assert.Equal(2, first.Count);
        var correction = NewFact("update-0", "Cycles to class.") with
        {
            SessionId = "new-chat",
            UpdatedAt = "2026-12-12T02:00:00Z",
            SourceQuote = "I cycle now.",
            SubjectKey = "self",
            Replaces = original
        };

        var current = Assert.Single(store.UpsertMemoryFacts("diary", [correction], extractionJobId: "update"));
        Assert.Equal(original.Id, current.Id);
        Assert.Equal(original.CreatedAt, current.CreatedAt);
        Assert.Equal(correction.Content, current.Content);
        Assert.Null(current.Replaces);
        Assert.Equal("self", store.ListMemoryFacts("diary").Single(f => f.Id == current.Id).SubjectKey);
        var reopened = new SqliteAgentMemoryFactRepository(fixture.Database);
        Assert.Empty(reopened.UpsertMemoryFacts("diary", [guest with { Id = "different-retry-output" }], extractionJobId: "update"));
        Assert.Empty(reopened.UpsertMemoryFacts("diary", [correction with { Id = "stale" }], extractionJobId: "stale-job"));
        Assert.Equal(2, reopened.ListMemoryFacts("diary").Count);

        using var db = fixture.Database.OpenCurrentConnection("diary");
        using var query = db.CreateCommand();
        query.CommandText = "SELECT content || '|' || session_id FROM memory_fact_revisions";
        Assert.Equal("Travels by tram.|old-chat", query.ExecuteScalar());
        query.CommandText = "SELECT source_quote FROM memory_fact_revisions";
        Assert.Equal(original.SourceQuote, query.ExecuteScalar());
        query.CommandText = "SELECT source_quote FROM memory_fact_quotes";
        Assert.Equal(correction.SourceQuote, query.ExecuteScalar());
        query.CommandText = "SELECT count(*) FROM history_recall_cutoff";
        Assert.Equal(0L, query.ExecuteScalar());
        Assert.True(reopened.DeleteMemoryFact("diary", current.Id));
        Assert.Empty(reopened.UpsertMemoryFacts("diary", [correction], extractionJobId: "update"));
        query.CommandText = "SELECT count(*) FROM memory_fact_revisions";
        Assert.Equal(0L, query.ExecuteScalar());
        Assert.Equal(guest.Id, Assert.Single(reopened.ListMemoryFacts("diary")).Id);
        Assert.Empty(reopened.UpsertMemoryFacts("diary", [original with { Id = "queued-before-delete" }],
            original.CreatedAt, extractionJobId: "old-claim"));

    }

    [Fact]
    public void ModelCannotReplaceAnotherOwnersOrManuallySavedFact()
    {
        using var fixture = new ChatMemoryAssemblerTests.MemoryFixture();
        var store = fixture.Repository;
        var other = NewFact("other", "A different owner.") with { OwnerUserId = "other" };
        var explicitNote = NewFact("note", "Manually saved.") with { Source = "explicit" };
        store.UpsertMemoryFacts("diary", [other, explicitNote]);
        var change = NewFact("change", "New value.");
        Assert.Empty(store.UpsertMemoryFacts("diary", [change with { Replaces = other }], extractionJobId: "one"));
        Assert.Empty(store.UpsertMemoryFacts("diary", [change with { Replaces = explicitNote }], extractionJobId: "two"));
        Assert.Equal(2, store.ListMemoryFacts("diary").Count);
    }

    [Fact]
    public void CorrectionCannotChangeTheSubjectOrOverwriteAnUnattributedLegacyRow()
    {
        using var fixture = new ChatMemoryAssemblerTests.MemoryFixture();
        var store = fixture.Repository;
        var friend = NewFact("friend-0", "Nia drives.") with { SourceQuote = "My friend Nia drives.", SubjectKey = "named:Nia" };
        var legacy = NewFact("legacy", "A pottery commute by train.");
        store.UpsertMemoryFacts("diary", [friend, legacy]);
        var correction = NewFact("correction", "The owner cycles.") with
        {
            SourceQuote = "I cycle.",
            SubjectKey = "self",
            UpdatedAt = "2026-12-12T02:00:00Z"
        };
        Assert.Empty(store.UpsertMemoryFacts("diary", [correction with { Replaces = friend }], extractionJobId: "one"));
        Assert.Empty(store.UpsertMemoryFacts("diary", [correction with { Replaces = legacy }], extractionJobId: "two"));
        Assert.Equal(new[] { friend.Content, legacy.Content }.Order(), store.ListMemoryFacts("diary").Select(f => f.Content).Order());
    }

    private static GatewayMemoryFact NewFact(string id, string content)
        => new(id, "agent", "diary", "owner", "Pottery", content, "routine", "model-extraction", 0.9,
            "2026-12-12T01:00:00Z", "2026-12-12T01:00:00Z", "old-chat");
}
