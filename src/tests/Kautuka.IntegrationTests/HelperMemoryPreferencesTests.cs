using System.Net;
using System.Net.Http.Headers;

using Microsoft.Data.Sqlite;

namespace Kautuka.IntegrationTests;

[Collection(ProcessEnvironmentTestGroup.Name)]
public sealed class HelperMemoryPreferencesTests
{
    [Fact]
    public async Task OnlyOwnerCanChangePreferencesAndAnOldTabCannotRestoreSharing()
    {
        await using var fixture = await PersonaSettingsEndpointsTests.PersonaApiFixture.CreateAsync();
        var token = await fixture.LoginAsBootstrapAdminAsync();
        using var provider = await fixture.SendJsonAsync(HttpMethod.Post, "/api/settings/providers/save",
            new { id = "memory-test", type = "ollama", settings = new { base_url = "http://localhost:11434" } }, token);
        using var model = await fixture.SendJsonAsync(HttpMethod.Post, "/api/settings/models/save",
            new { id = "local", providerId = "memory-test", modelName = "gemma4:12b", settings = new { } }, token);
        using var created = await fixture.SendJsonAsync(HttpMethod.Put, "/api/settings/agents/diary",
            new { name = "Diary", modelId = "local" }, token);
        const string route = "/api/memories/agents/diary/preferences";
        using var anonymous = await fixture.SendAsync(HttpMethod.Get, route, null, authenticated: false);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using var missing = await fixture.SendAsync(HttpMethod.Get, "/api/memories/agents/other/preferences", null, token);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        using var read = await fixture.SendAsync(HttpMethod.Get, route, null, token);
        Assert.Equal("\"100\"", read.Headers.ETag?.Tag);
        using var partial = await fixture.SendAsync(HttpMethod.Put, route, new { share = true }, token);
        Assert.Equal(HttpStatusCode.BadRequest, partial.StatusCode);
        async Task<HttpStatusCode> Change(bool share, EntityTagHeaderValue tag)
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, route);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.IfMatch.Add(tag);
            request.Content = System.Net.Http.Json.JsonContent.Create(new { usePersonal = true, consume = false, share });
            using var result = await fixture.Client.SendAsync(request, TestContext.Current.CancellationToken);
            return result.StatusCode;
        }
        Assert.Equal(HttpStatusCode.NoContent, await Change(true, read.Headers.ETag!));
        using var enabled = await fixture.SendAsync(HttpMethod.Get, route, null, token);
        Assert.Equal("\"110\"", enabled.Headers.ETag?.Tag);
        Assert.Equal(HttpStatusCode.NoContent, await Change(false, enabled.Headers.ETag!));
        Assert.Equal(HttpStatusCode.PreconditionFailed, await Change(true, enabled.Headers.ETag!));
        using var result = await fixture.SendJsonAsync(HttpMethod.Get, route, null, token);
        Assert.False(result.RootElement.GetProperty("share").GetBoolean());
        Assert.False(result.RootElement.GetProperty("consume").GetBoolean());
        Assert.True(result.RootElement.GetProperty("usePersonal").GetBoolean());
    }

    [Fact]
    public void SharingIsPerAccountAndCannotSurviveRecreationOfTheHelperOrOwner()
    {
        using var fixture = new ChatMemoryAssemblerTests.MemoryFixture();
        var db = new KautukaDatabase(fixture.Configuration);
        db.EnsureReady();
        using var conn = new SqliteConnection(db.ConnectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA foreign_keys=ON;
            INSERT INTO agents(id,scope,owner_user_id,created_at,updated_at)
            VALUES ('shared','system','','now','now'), ('mine','user','alice','now','now');
            INSERT INTO runtime_users(username,user_id,created_at,updated_at)
            VALUES ('alice','alice','now','now'), ('bob','bob','now','now');
            """;
        cmd.ExecuteNonQuery();
        var store = new HelperMemoryPreferenceStore(db);
        Assert.False(store.Save("bob", "mine", new(true, true, true)));
        Assert.True(store.Save("alice", "shared", new(false, true, true)));
        Assert.True(store.Save("bob", "shared", new(true, false, true)));
        Assert.True(store.Save("alice", "mine", new(true, true, false)));
        var reopened = new HelperMemoryPreferenceStore(new KautukaDatabase(fixture.Configuration));
        Assert.False(reopened.Get("alice", "shared").UsePersonal);
        Assert.Contains("mine", reopened.ForRecall("alice", "shared").Sources);
        Assert.Empty(reopened.ForRecall("bob", "shared").Sources);
        cmd.CommandText = """
            DELETE FROM agents WHERE id='shared';
            INSERT INTO agents(id,scope,created_at,updated_at) VALUES ('shared','system','now','now');
            DELETE FROM runtime_users WHERE user_id='alice';
            """;
        cmd.ExecuteNonQuery();
        Assert.Equal(HelperMemoryPreferences.Default, store.Get("bob", "shared"));
        Assert.Equal(HelperMemoryPreferences.Default, store.Get("alice", "mine"));
    }

    [Fact]
    public void IndividualGrantIsRetiredWithoutLosingTheFactOrAllowingBroaderAccess()
    {
        using var fixture = new ChatMemoryAssemblerTests.MemoryFixture();
        var db = new KautukaDatabase(fixture.Configuration);
        using var registry = new SqliteConnection(db.ConnectionString);
        registry.Open();
        using var cmd = registry.CreateCommand();
#pragma warning disable CA2100 // Embedded schema from the preceding build.
        cmd.CommandText = SqliteEmbeddedSql.GatewayBeforePreferences
            .Replace(SqliteGatewaySchemaBootstrapper.SchemaId, "gateway-2026-12-12.1", StringComparison.Ordinal);
#pragma warning restore CA2100
        cmd.ExecuteNonQuery();
        var expected = new GatewayMemoryFact("place", "agent", "diary", "alice", "Studio", "Aprons in the locker",
            "general", "owner", 1, "today", "today");
        fixture.Repository.UpsertMemoryFacts("diary", [expected]);
        using (var agent = fixture.Database.OpenCurrentConnection("diary"))
        {
            using var grants = agent.CreateCommand();
            grants.CommandText = """
                UPDATE agent_store_schema SET schema_id='agent-store-2026-12-12.3';
                CREATE TABLE memory_shared_facts(fact_id TEXT NOT NULL PRIMARY KEY REFERENCES runtime_memory_facts(id) ON DELETE CASCADE);
                INSERT INTO memory_shared_facts VALUES('place');
                """;
            grants.ExecuteNonQuery();
            SqliteAgentStoreSchema.Forget(agent.DataSource);
        }
        SqliteGatewaySchemaBootstrapper.EnsureCurrent(registry);
        Assert.Equal(expected, Assert.Single(fixture.Repository.ListMemoryFacts("diary")));
        var store = new HelperMemoryPreferenceStore(db);
        Assert.Equal(HelperMemoryPreferences.Default, store.Get("alice", "diary"));
        Assert.Empty(store.ForRecall("alice", "target").Sources);
    }
}
