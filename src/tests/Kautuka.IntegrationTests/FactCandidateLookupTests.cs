namespace Kautuka.IntegrationTests;

public sealed class FactCandidateLookupTests
{
    [Fact]
    public void PreviousStoreUpgradesWithoutInventingSourceQuotes()
    {
        string path = Path.GetTempFileName();
        try
        {
            using var connection = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            { DataSource = path, Pooling = false }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            // Begin before quote tracking and sharing with a retained, unquoted fact.
            int cut = SqliteEmbeddedSql.AgentStoreCurrent.LastIndexOf(SqliteEmbeddedSql.AgentMemoryRevisions, StringComparison.Ordinal);
#pragma warning disable CA2100 // Only version-controlled embedded schema scripts.
            command.CommandText = SqliteEmbeddedSql.AgentStoreCurrent[..cut];
#pragma warning restore CA2100
            command.ExecuteNonQuery();
            command.CommandText = "SELECT schema_id FROM agent_store_schema";
            Assert.Equal("agent-store-2026-12-12.1", command.ExecuteScalar());
            command.CommandText = """
                INSERT INTO runtime_memory_facts(id,target_type,target_id,owner_user_id,title,content,category,source,confidence,created_at,updated_at)
                VALUES('old','agent','diary','owner','Weaving','I take the ferry.','routine','model-extraction',0.9,'2026-12-09','2026-12-09')
                """;
            command.ExecuteNonQuery();
            SqliteAgentStoreSchema.EnsureCurrent(connection);
            command.CommandText = "SELECT schema_id FROM agent_store_schema";
            Assert.Equal("agent-store-2026-12-12.4", command.ExecuteScalar());
            command.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE name='memory_shared_facts'";
            Assert.Equal(0L, command.ExecuteScalar());
            command.CommandText = "SELECT id FROM memory_search JOIN runtime_memory_facts f ON memory_search.rowid=f.rowid WHERE memory_search MATCH 'ferry'";
            Assert.Equal("old", command.ExecuteScalar());
            command.CommandText = "SELECT COUNT(*) FROM memory_quote_search WHERE memory_quote_search MATCH 'ferry'";
            Assert.Equal(0L, command.ExecuteScalar());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void PriorOwnerWordingCanFindActiveFactAmongManyRelatedRecords()
    {
        using var fixture = new ChatMemoryAssemblerTests.MemoryFixture();
        var store = fixture.Repository;
        const string query = "Since the Moss Loom studio moved, I cycle to my Thursday weaving class now.";
        const string quote = "I get to my Thursday weaving class at Moss Loom by ferry.";
        static GatewayMemoryFact Fact(string id, string content, string words)
            => new(id, "agent", "diary", "owner", "Record", content, "routine", "model-extraction", .9,
                "2026-12-12T01:00:00Z", "2026-12-12T01:00:00Z")
            { SourceQuote = words, SubjectKey = "self" };
        var ferry = Fact("ferry", "I travel by boat.", quote);
        var unrelated = Enumerable.Range(0, 14).Select(i => Fact($"other-{i}", $"My Moss Loom register {i}.", $"Moss Loom register {i}."));
        store.UpsertMemoryFacts("diary", [.. unrelated, ferry,
            ferry with { Id = "foreign", OwnerUserId = "another-owner" },
            ferry with { Id = "other-target", TargetId = "someone-else" },
            ferry with { Id = "manual", Source = "owner" }], extractionJobId: "setup");
        var ordinary = store.Search("diary", "diary", "owner", query, 0, 8, []);
        Assert.DoesNotContain(ordinary, x => x.Id == "ferry");
        var candidates = store.Search("diary", "diary", "owner", query, 0, 8, [], extractedOnly: true);
        Assert.Equal(8, candidates.Count);
        Assert.Contains(candidates.Take(4), x => x.Id == "ferry");
        Assert.All(candidates, x =>
        {
            Assert.Equal("owner", x.OwnerUserId);
            Assert.Equal("diary", x.TargetId);
            Assert.Equal("model-extraction", x.Source);
        });
        var quoted = Assert.Single(store.Search("diary", "diary", "owner", "ferry", 0, 8, [], extractedOnly: true));
        Assert.Equal("ferry", quoted.Id);
        store.UpsertMemoryFacts("diary", [ferry with { Id = "revision", Content = "I cycle.", SourceQuote = "I now cycle.", Replaces = quoted }], extractionJobId: "update");
        Assert.Empty(store.Search("diary", "diary", "owner", "ferry", 0, 8, [], extractedOnly: true));
    }
}
