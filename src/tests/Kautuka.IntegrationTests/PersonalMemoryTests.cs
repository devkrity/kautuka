using Kautuka.Gateway.Domain.Memory;

using Microsoft.Data.Sqlite;

namespace Kautuka.IntegrationTests;

public sealed class PersonalMemoryTests
{
    [Fact]
    public void PersonalCopySurvivesReopenAndIsScopedVersionedAndIndependentlyIndexed()
    {
        using var fixture = new ChatMemoryAssemblerTests.MemoryFixture();
        var database = new KautukaDatabase(fixture.Configuration);
        database.EnsureReady();
        using var connection = new SqliteConnection(database.ConnectionString);
        connection.Open();
        using var setup = connection.CreateCommand();
        setup.CommandText = """
            PRAGMA foreign_keys=ON;
            INSERT INTO runtime_users(username,user_id,created_at,updated_at) VALUES
                ('alice','alice','now','now'),('bob','bob','now','now');
            """;
        setup.ExecuteNonQuery();
        var store = new PersonalMemoryStore(database);
        var local = ExplicitMemory.CreateFact("north", "alice", "chat", "message", "My favourite tea is jasmine.");
        Assert.True(store.Save(local));
        Assert.False(store.Save(local));
        database.EnsureReady();
        store = new PersonalMemoryStore(new KautukaDatabase(fixture.Configuration));
        var copy = Assert.Single(store.List("alice"));
        Assert.NotEqual(local.Id, copy.Id);
        Assert.Null(copy.SessionId);
        Assert.Equal("user", copy.TargetType);
        Assert.Empty(store.List("bob"));
        Assert.Empty(store.Search("bob", "tea", true, 5));
        Assert.Empty(store.Search("alice", "What is my favourite colour?", true, 5));
        Assert.Empty(store.Search("alice", "tea", true, 0));
        Assert.Equal(copy, Assert.Single(store.Search("alice", "What is my favourite tea?", true, 5)));
        Assert.False(store.Delete("bob", copy.Id));
        Assert.False(store.Update("bob", copy.Id, "Tea", "I prefer oolong.", "general", copy.UpdatedAt));
        Assert.False(store.Update("alice", copy.Id, "Tea", "I prefer oolong.", "general", "stale"));
        Assert.True(store.Update("alice", copy.Id, "Tea", "I prefer oolong.", "general", copy.UpdatedAt));
        Assert.False(store.Save(local));
        Assert.Empty(store.Search("alice", "jasmine", true, 5));
        Assert.Equal("I prefer oolong.", Assert.Single(store.Search("alice", "tea", true, 5)).Content);
        Assert.True(store.Delete("alice", copy.Id));
        Assert.Empty(store.Search("alice", "oolong", true, 5));
        Assert.True(store.Save(local));
        Assert.True(store.Save(local with { Id = "keys", Content = "The studio keeps spare keys in the amber safe." }));
        Assert.Empty(store.Search("alice", "The studio now keeps spare aprons in the violet locker.", false, 5));
        setup.CommandText = "DELETE FROM runtime_users WHERE user_id='alice'";
        setup.ExecuteNonQuery();
        Assert.Empty(store.List("alice"));
        setup.CommandText = "SELECT count(*) FROM personal_search WHERE personal_search MATCH 'jasmine'";
        Assert.Equal(0L, setup.ExecuteScalar());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UpgradePreviousGatewayAddsAnEmptyPersonalStore(bool marked)
    {
        using var db = new SqliteConnection("Data Source=:memory:");
        db.Open();
        using var cmd = db.CreateCommand();
#pragma warning disable CA2100 // Prior version of the bundled schema.
        cmd.CommandText = SqliteEmbeddedSql.GatewayBeforePersonal
            .Replace(SqliteGatewaySchemaBootstrapper.SchemaId, "gateway-2026-11-06.1", StringComparison.Ordinal);
#pragma warning restore CA2100
        cmd.ExecuteNonQuery();
        if (!marked)
        {
            cmd.CommandText = "DROP TABLE gateway_schema";
            cmd.ExecuteNonQuery();
        }
        SqliteGatewaySchemaBootstrapper.EnsureCurrent(db);
        SqliteGatewaySchemaBootstrapper.ValidateExisting(db);
        cmd.CommandText = "SELECT count(*) FROM personal_memory";
        Assert.Equal(0L, cmd.ExecuteScalar());
    }

    [Fact]
    public void DirectPreferenceSupportsSameAttributeCorrectionWithoutReclassifyingRelatives()
    {
        using var fixture = new ChatMemoryAssemblerTests.MemoryFixture();
        var repo = fixture.Repository;
        var original = ExplicitMemory.CreateFact("north", "alice", "chat", "a", "My favourite tea is jasmine.");
        var relative = ExplicitMemory.CreateFact("north", "alice", "chat", "b", "My sister likes tea.");
        repo.UpsertMemoryFacts("north", [original, relative], explicitCommand: true);
        Assert.Equal(original.Id, Assert.Single(repo.Search("north", "north", "alice", "tea", 0, 5, [],
            selfOnly: true, sharedOnly: true)).Id);
        const string change = "My favourite tea is now oolong.";
        Assert.Equal(original.Id, Assert.Single(repo.Search("north", "north", "alice", change, 0, 8, [], extractedOnly: true)).Id);
        Assert.False(ExplicitMemory.CanCorrect(original, "My favourite colour is purple."));
        Assert.False(ExplicitMemory.CanCorrect(original, "My sister's favourite tea is oolong."));
        var update = original with
        {
            Id = "second",
            Replaces = original,
            Content = change,
            Title = "Tea",
            SourceQuote = change,
            Source = "model-extraction",
            UpdatedAt = DateTimeOffset.UtcNow.AddMinutes(1).ToString("O")
        };
        Assert.Equal(original.Id, Assert.Single(repo.UpsertMemoryFacts("north", [update], extractionJobId: "second")).Id);
        Assert.Equal(change, Assert.Single(repo.Search("north", "north", "alice", "tea", 0, 5, [],
            selfOnly: true, sharedOnly: true)).Content);
        Assert.Equal(original.Content, Assert.Single(repo.PriorVersions("north", "north", "alice", [original.Id], 0, 5)).Content);
    }

    [Fact]
    public void StorageUpdateDoesNotRetrieveSiblingSuppliesForPromptOrExtraction()
    {
        using var fixture = new ChatMemoryAssemblerTests.MemoryFixture();
        var repo = fixture.Repository;
        static GatewayMemoryFact Make(string name, string text) => new(name, "agent", "north", "alice", name, text,
            "general", "model-extraction", 1, "2026-01-01", "2026-01-01")
        { SourceQuote = text };
        repo.UpsertMemoryFacts("north", [Make("keys", "The studio keeps spare keys in the amber safe."),
            Make("aprons", "The studio keeps spare aprons in the teal cupboard.")]);
        const string update = "The studio now keeps spare aprons in the violet locker by the loading dock.";
        repo.UpsertMemoryFacts("north", [Make("time", "I now walk to work.")]);
        Assert.Empty(repo.Search("north", "north", "alice", "My favourite colour is now turquoise.", 0, 8, [], extractedOnly: true));
        foreach (bool prior in new[] { false, true })
            Assert.Equal("aprons", Assert.Single(repo.Search("north", "north", "alice", update, 0, 8, [],
                extractedOnly: prior, includeSourceQuotes: !prior)).Id);
    }
}
