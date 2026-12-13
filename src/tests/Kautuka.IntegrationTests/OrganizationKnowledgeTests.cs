using System.Net;

using Microsoft.Data.Sqlite;

namespace Kautuka.IntegrationTests;

[Collection(ProcessEnvironmentTestGroup.Name)]
public sealed class OrganizationKnowledgeTests
{
    [Fact]
    public void UpgradeAddsAnEmptyIndexAndOnlyTheCurrentPublicationIsSearchable()
    {
        using var fixture = new ChatMemoryAssemblerTests.MemoryFixture();
        var db = new KautukaDatabase(fixture.Configuration);
        using var registry = new SqliteConnection(db.ConnectionString);
        registry.Open();
        using var cmd = registry.CreateCommand();
#pragma warning disable CA2100 // Embedded schema from the preceding build.
        cmd.CommandText = SqliteEmbeddedSql.GatewayBeforeKnowledge
            .Replace(SqliteGatewaySchemaBootstrapper.SchemaId, "gateway-2026-12-12.2", StringComparison.Ordinal);
#pragma warning restore CA2100
        cmd.ExecuteNonQuery();
        SqliteGatewaySchemaBootstrapper.EnsureCurrent(registry);
        var notes = new OrganizationKnowledgeStore(db);
        Assert.Empty(notes.List());
        var note = notes.Publish("admin", null, "Annual leave", "Send the form to payroll.", null)!;
        notes.Publish("admin", null, "Annual report", "Available in July.", null);
        Assert.Equal(note.Id, Assert.Single(notes.Search("Annual leave", 5)).SourceId);
        Assert.Empty(notes.Search("Where is the visitor form?", 5));
        SqliteGatewaySchemaBootstrapper.EnsureCurrent(registry);
        var other = new OrganizationKnowledgeStore(db);
        var updated = other.Publish("admin", note.Id, note.Title, "Send the form to reception.", note.Revision)!;
        Assert.Empty(notes.Search("payroll", 5));
        Assert.Equal(note.Id, Assert.Single(notes.Search("reception", 5)).SourceId);
        Assert.True(other.Delete(note.Id, updated.Revision));
        Assert.Empty(notes.Search("reception", 5));
        Assert.Single(notes.List());
    }

    [Fact]
    public async Task OnlyAdministratorsCanManagePublicationsAndStaleChangesAreRejected()
    {
        await using var fixture = await PersonaSettingsEndpointsTests.PersonaApiFixture.CreateAsync();
        string admin = await fixture.LoginAsBootstrapAdminAsync();
        using var invitation = await fixture.SendAsync(HttpMethod.Post, "/api/settings/users/invite",
            new { username = "employee", password = "Testing1", role = "user" }, admin);
        invitation.EnsureSuccessStatusCode();
        using var login = await fixture.SendJsonAsync(HttpMethod.Post, "/api/auth/login",
            new { username = "employee", password = "Testing1" }, accessToken: null, authenticated: false);
        string user = login.RootElement.GetProperty("accessToken").GetString()!;
        const string path = "/api/settings/organization/knowledge";
        using var anonymous = await fixture.SendAsync(HttpMethod.Get, path, null, authenticated: false);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        async Task<HttpStatusCode> Send(string caller, HttpMethod method, string route, object? payload = null)
        {
            using var response = await fixture.SendAsync(method, route, payload, caller);
            return response.StatusCode;
        }
        var draft = new { title = "Badges", content = " Return badges to the front desk. " };
        Assert.Equal(HttpStatusCode.BadRequest, await Send(admin, HttpMethod.Post, path, new { draft.title, content = " " }));
        Assert.Equal(HttpStatusCode.BadRequest, await Send(admin, HttpMethod.Post, path, new { draft.title, content = new string('a', 2001) }));
        using var created = await fixture.SendJsonAsync(HttpMethod.Post, path, draft, admin);
        var item = created.RootElement;
        Assert.Equal(draft.content.Trim(), item.GetProperty("content").GetString());
        var route = path + "/" + item.GetProperty("id").GetString();
        var change = new { draft.title, content = "Return badges to security.", revision = 1 };
        Assert.Equal(HttpStatusCode.Forbidden, await Send(user, HttpMethod.Get, path));
        Assert.Equal(HttpStatusCode.Forbidden, await Send(user, HttpMethod.Post, path, draft));
        Assert.Equal(HttpStatusCode.Forbidden, await Send(user, HttpMethod.Put, route, change));
        Assert.Equal(HttpStatusCode.Forbidden, await Send(user, HttpMethod.Delete, route + "?revision=1"));
        Assert.Equal(HttpStatusCode.BadRequest, await Send(admin, HttpMethod.Put, route, draft));
        Assert.Equal(HttpStatusCode.OK, await Send(admin, HttpMethod.Put, route, change));
        Assert.Equal(HttpStatusCode.Conflict, await Send(admin, HttpMethod.Put, route, change));
        Assert.Equal(HttpStatusCode.Conflict, await Send(admin, HttpMethod.Delete, route + "?revision=1"));
        using var listed = await fixture.SendJsonAsync(HttpMethod.Get, path, null, admin);
        Assert.Equal(change.content, Assert.Single(listed.RootElement.EnumerateArray()).GetProperty("content").GetString());
        Assert.Equal(HttpStatusCode.NoContent, await Send(admin, HttpMethod.Delete, route + "?revision=2"));
    }
}
