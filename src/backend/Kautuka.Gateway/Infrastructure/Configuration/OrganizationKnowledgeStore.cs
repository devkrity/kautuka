using Microsoft.Data.Sqlite;

namespace Kautuka.Gateway.Infrastructure.Configuration;

internal sealed record OrganizationNote(string Id, string Title, string Content, string UpdatedAt, int Revision);
internal sealed record OrganizationNoteDraft(string? Title, string? Content, int? Revision = null);

// A publication is installation-wide. No chat turn, extraction job or helper owns it.
internal sealed partial class OrganizationKnowledgeStore(KautukaDatabase database)
{
    internal OrganizationNote[] List()
    {
        using var connection = new SqliteConnection(database.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id,title,content,updated_at,revision FROM organization_knowledge ORDER BY updated_at DESC,id
            """;
        return Read(command);
    }

    internal InjectedMemoryFact[] Search(string query, int limit)
    {
        if (limit <= 0) return [];
        var match = SqliteAgentMemoryFactRepository.OrganizationMatch(query);
        if (match.Length == 0) return [];
        using var connection = new SqliteConnection(database.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT n.id,n.title,snippet(organization_search,1,'','',' … ',32),n.updated_at,n.revision
            FROM organization_search JOIN organization_knowledge n ON n.row_id=organization_search.rowid
            WHERE organization_search MATCH $match
            ORDER BY bm25(organization_search,3.0,1.0),n.updated_at DESC,n.id LIMIT $limit
            """;
        command.Parameters.AddWithValue("$match", match);
        command.Parameters.AddWithValue("$limit", Math.Min(100, limit));
        var notes = Read(command).Select(n => new InjectedMemoryFact("organization", n.Id, n.Title,
            n.Content, "organization knowledge", n.UpdatedAt));
        return [.. SearchDocuments(connection, match, limit).Concat(notes).Take(Math.Min(limit, 100))];
    }

    internal OrganizationNote? Publish(string actor, string? id, string title, string content, int? revision)
    {
        using var connection = new SqliteConnection(database.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        if (id is null)
        {
            command.CommandText = """
                INSERT INTO organization_knowledge(id,title,content,updated_at,updated_by,revision)
                VALUES($id,$title,$content,$now,$actor,1)
                RETURNING id,title,content,updated_at,revision
                """;
        }
        else
        {
            command.CommandText = """
                UPDATE organization_knowledge SET title=$title,content=$content,updated_at=$now,
                    updated_by=$actor,revision=revision+1 WHERE id=$id AND revision=$revision
                RETURNING id,title,content,updated_at,revision
                """;
            command.Parameters.AddWithValue("$revision", revision ?? 0);
        }
        command.Parameters.AddWithValue("$id", id ?? Guid.NewGuid().ToString("N"));
        command.Parameters.AddWithValue("$title", title);
        command.Parameters.AddWithValue("$content", content);
        command.Parameters.AddWithValue("$actor", actor);
        command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        return Read(command).SingleOrDefault();
    }

    internal bool Delete(string id, int revision)
    {
        using var connection = new SqliteConnection(database.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM organization_knowledge WHERE id=$id AND revision=$revision";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$revision", revision);
        return command.ExecuteNonQuery() == 1;
    }

    private static OrganizationNote[] Read(SqliteCommand command)
    {
        using var reader = command.ExecuteReader();
        var notes = new List<OrganizationNote>();
        while (reader.Read())
            notes.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetInt32(4)));
        return [.. notes];
    }
}
