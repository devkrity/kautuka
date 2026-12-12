using Microsoft.Data.Sqlite;

namespace Kautuka.Gateway.Infrastructure.Configuration;

internal sealed record OrganizationDocument(string Id, string FileName, int SectionCount, string UpdatedAt, int Revision);

internal sealed partial class OrganizationKnowledgeStore
{
    internal OrganizationDocument[] Documents()
    {
        using var connection = new SqliteConnection(database.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id,file_name,section_count,updated_at,revision FROM organization_documents ORDER BY updated_at DESC,id
            """;
        using var reader = command.ExecuteReader();
        var items = new List<OrganizationDocument>();
        while (reader.Read())
            items.Add(new(reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetString(3), reader.GetInt32(4)));
        return [.. items];
    }

    // Parse before acquiring the write lock. A reader sees one complete edition or the other.
    internal OrganizationDocument? PublishDocument(string actor, string? id, int revision, string fileName,
        IReadOnlyList<OrganizationSection> sections, CancellationToken cancellationToken)
    {
        if (sections.Count == 0) throw new ArgumentException("The document has no readable text.", nameof(sections));
        var document = new OrganizationDocument(id ?? Guid.NewGuid().ToString("N"), fileName, sections.Count,
            DateTimeOffset.UtcNow.ToString("O"), id is null ? 1 : checked(revision + 1));
        using var connection = new SqliteConnection(database.ConnectionString);
        connection.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        if (id is null)
        {
            command.CommandText = """
                INSERT INTO organization_documents(id,file_name,section_count,updated_at,updated_by,revision)
                VALUES($id,$name,$count,$now,$actor,1)
                """;
        }
        else
        {
            command.CommandText = """
                UPDATE organization_documents SET file_name=$name,section_count=$count,updated_at=$now,
                    updated_by=$actor,revision=revision+1 WHERE id=$id AND revision=$revision
                """;
            command.Parameters.AddWithValue("$revision", revision);
        }
        command.Parameters.AddWithValue("$id", document.Id);
        command.Parameters.AddWithValue("$name", fileName);
        command.Parameters.AddWithValue("$count", sections.Count);
        command.Parameters.AddWithValue("$now", document.UpdatedAt);
        command.Parameters.AddWithValue("$actor", actor);
        if (command.ExecuteNonQuery() != 1) return null;
        command.Parameters.Clear();
        command.Parameters.AddWithValue("$id", document.Id);
        if (id is not null)
        {
            command.CommandText = "DELETE FROM organization_sections WHERE document_id=$id";
            command.ExecuteNonQuery();
        }
        command.CommandText = "INSERT INTO organization_sections(document_id,heading,passage) VALUES($id,$heading,$passage)";
        var heading = command.Parameters.Add("$heading", SqliteType.Text);
        var passage = command.Parameters.Add("$passage", SqliteType.Text);
        foreach (var section in sections)
        {
            cancellationToken.ThrowIfCancellationRequested();
            heading.Value = section.Heading;
            passage.Value = section.Passage;
            command.ExecuteNonQuery();
        }
        cancellationToken.ThrowIfCancellationRequested();
        transaction.Commit();
        return document;
    }

    internal bool WithdrawDocument(string id, int revision)
    {
        using var connection = new SqliteConnection(database.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys=ON";
        command.ExecuteNonQuery();
        command.CommandText = "DELETE FROM organization_documents WHERE id=$id AND revision=$revision";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$revision", revision);
        return command.ExecuteNonQuery() == 1;
    }

    private static List<InjectedMemoryFact> SearchDocuments(SqliteConnection connection, string match, int limit)
    {
        var hits = MatchDocuments(connection, match, limit);
        if (hits.Count == 0)
        {
            // OrganizationMatch emits up to 16 quoted, distinct words. Preserve that
            // filtering and the strict note query. Only documents get a second pass.
            var words = match.Split(" AND ", StringSplitOptions.None);
            if (words.Length > 2)
                hits = MatchDocuments(connection, string.Join(" OR ", words), limit, $"[{string.Join(',', words)}]");
        }
        return ExpandDocumentEvidence(connection, hits, limit);
    }

    private static List<InjectedMemoryFact> MatchDocuments(SqliteConnection connection, string match, int limit,
        string? alternatives = null)
    {
        using var command = connection.CreateCommand();
        // Each bit represents one filtered word. Separate complementary clauses
        // from templates repeating the same partial match. Repeated matches must
        // cover as many query words as the best result and be uncommon overall.
        command.CommandText = """
            SELECT d.id,d.file_name,d.revision,d.updated_at,s.heading,s.passage
            FROM organization_passages JOIN organization_sections s ON s.row_id=organization_passages.rowid
            JOIN organization_documents d ON d.id=s.document_id
            WHERE organization_passages MATCH $match
              AND ($terms IS NULL OR s.row_id IN (
                SELECT section FROM (
                  SELECT p.rowid AS section, count(*) AS coverage, max(count(*)) OVER () AS best,
                         count(*) OVER (PARTITION BY sum(1 << t.key)) AS frequency
                  FROM json_each($terms) t CROSS JOIN organization_passages p
                  WHERE p.organization_passages MATCH ('"' || t.value || '"')
                  GROUP BY p.rowid HAVING count(*) >= 2
                ) WHERE frequency=1 OR (coverage=best AND frequency <= $maxFrequency)
              ))
            ORDER BY bm25(organization_passages,2.0,1.0),d.updated_at DESC,s.row_id LIMIT $limit
            """;
        command.Parameters.AddWithValue("$match", match);
        command.Parameters.AddWithValue("$terms", (object?)alternatives ?? DBNull.Value);
        command.Parameters.AddWithValue("$maxFrequency", alternatives is null ? 0 : MaxPartialFrequency(connection));
        command.Parameters.AddWithValue("$limit", Math.Min(limit, 100));
        using var reader = command.ExecuteReader();
        var hits = new List<InjectedMemoryFact>();
        while (reader.Read()) hits.Add(DocumentHit(reader));
        return hits;
    }

    // Treat an incomplete match found in more than 5% of the library as
    // boilerplate. Allow a small group of overlapping rules even in tiny libraries.
    private static long MaxPartialFrequency(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT max(10,coalesce(sum(section_count),0)/20) FROM organization_documents";
        return (long)command.ExecuteScalar()!;
    }

    private static InjectedMemoryFact DocumentHit(SqliteDataReader reader)
    {
        string title = $"{reader.GetString(1)} (v{reader.GetInt32(2)}) / {reader.GetString(4)}";
        return new("organization", reader.GetString(0), title, reader.GetString(5), "organization document", reader.GetString(3));
    }
}
