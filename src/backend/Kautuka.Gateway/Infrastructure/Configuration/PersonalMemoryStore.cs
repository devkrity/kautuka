using Kautuka.Gateway.Domain.Memory;

using Microsoft.Data.Sqlite;

namespace Kautuka.Gateway.Infrastructure.Configuration;

// A deliberate owner save is an independent snapshot. No session, quotation,
// grant or foreign key to a disposable helper is part of the personal record.
internal sealed class PersonalMemoryStore(KautukaDatabase database)
{
    internal static string IdFor(GatewayMemoryFact source)
        => "personal-" + MemoryClaimEvidence.Hash(string.Join('\0', source.OwnerUserId, source.TargetId, source.Id));

    internal bool Save(GatewayMemoryFact source)
    {
        using var connection = new SqliteConnection(database.ConnectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO personal_memory(owner_user_id,id,title,content,category,subject_key,created_at,updated_at)
            VALUES($owner,$id,$title,$content,$category,$subject,$now,$now)
            ON CONFLICT(owner_user_id,id) DO NOTHING
            """;
        Bind(cmd, source.OwnerUserId, IdFor(source), source.Title, source.Content, source.Category,
            source.SubjectKey ?? ExplicitMemory.Subject(source.Content));
        return cmd.ExecuteNonQuery() == 1;
    }

    internal bool Update(string owner, string id, string title, string content, string category, string expected)
    {
        using var connection = new SqliteConnection(database.ConnectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE personal_memory SET title=$title, content=$content, category=$category,
                subject_key=CASE WHEN content=$content THEN subject_key ELSE $subject END, updated_at=$now
            WHERE owner_user_id=$owner AND id=$id AND updated_at=$expected
            """;
        Bind(cmd, owner, id, title, content, category, ExplicitMemory.Subject(content));
        cmd.Parameters.AddWithValue("$expected", expected);
        return cmd.ExecuteNonQuery() == 1;
    }

    private static void Bind(SqliteCommand cmd, string owner, string id, string title, string content, string category, string? subject)
    {
        cmd.Parameters.AddWithValue("$owner", owner);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$title", title);
        cmd.Parameters.AddWithValue("$content", content);
        cmd.Parameters.AddWithValue("$category", category);
        cmd.Parameters.AddWithValue("$subject", (object?)subject ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
    }

    internal bool Delete(string owner, string id)
    {
        using var connection = new SqliteConnection(database.ConnectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM personal_memory WHERE owner_user_id=$owner AND id=$id";
        cmd.Parameters.AddWithValue("$owner", owner);
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() == 1;
    }

    internal GatewayMemoryFact[] List(string owner) => Read(owner, null, false, 0);

    internal GatewayMemoryFact[] Search(string owner, string question, bool self, int limit)
    {
        if (limit <= 0 || string.IsNullOrWhiteSpace(owner)) return [];
        string match = SqliteAgentMemoryFactRepository.PersonalMatch(question);
        return match.Length == 0 ? [] : Read(owner, match, self, Math.Min(limit, 100));
    }

    private GatewayMemoryFact[] Read(string owner, string? match, bool self, int limit)
    {
        using var connection = new SqliteConnection(database.ConnectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        if (match is null)
            cmd.CommandText = """
            SELECT id,title,content,category,created_at,updated_at FROM personal_memory
            WHERE owner_user_id=$owner ORDER BY updated_at DESC,id
            """;
        else
            cmd.CommandText = """
            SELECT p.id,p.title,p.content,p.category,p.created_at,p.updated_at FROM personal_search
            JOIN personal_memory p ON p.row_id=personal_search.rowid
            WHERE personal_search MATCH $match AND p.owner_user_id=$owner
              AND ($self=0 OR p.subject_key='self')
            ORDER BY rank,p.updated_at DESC,p.id LIMIT $limit
            """;
        cmd.Parameters.AddWithValue("$owner", owner);
        if (match is not null)
        {
            cmd.Parameters.AddWithValue("$match", match);
            cmd.Parameters.AddWithValue("$self", self);
            cmd.Parameters.AddWithValue("$limit", limit);
        }
        using var reader = cmd.ExecuteReader();
        var facts = new List<GatewayMemoryFact>();
        while (reader.Read())
            facts.Add(new(reader.GetString(0), "user", owner, owner, reader.GetString(1), reader.GetString(2),
                reader.GetString(3), "owner", 1, reader.GetString(4), reader.GetString(5)));
        return [.. facts];
    }
}
