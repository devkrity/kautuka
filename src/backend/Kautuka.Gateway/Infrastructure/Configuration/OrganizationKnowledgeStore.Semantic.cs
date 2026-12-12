using Microsoft.Data.Sqlite;

namespace Kautuka.Gateway.Infrastructure.Configuration;

internal sealed record DocumentSectionKey(long Row, string Document, int Revision);

internal sealed partial class OrganizationKnowledgeStore
{
    internal bool IsCurrentEdition(OrganizationDocument document)
    {
        using var connection = new SqliteConnection(database.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM organization_documents WHERE id=$id AND revision=$revision";
        command.Parameters.AddWithValue("$id", document.Id);
        command.Parameters.AddWithValue("$revision", document.Revision);
        return command.ExecuteScalar() is not null;
    }

    // No SQLite reader or transaction survives a provider call. Read text only for
    // the requested edition. SQLite can reuse a section row ID on replacement.
    internal IReadOnlyList<(DocumentSectionKey Key, string Heading, string Passage)> SectionsForIndex(OrganizationDocument document)
    {
        using var connection = new SqliteConnection(database.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.row_id,s.heading,s.passage
            FROM organization_sections s JOIN organization_documents d ON d.id=s.document_id
            WHERE d.id=$id AND d.revision=$revision ORDER BY s.row_id
            """;
        command.Parameters.AddWithValue("$id", document.Id);
        command.Parameters.AddWithValue("$revision", document.Revision);
        using var reader = command.ExecuteReader();
        var sections = new List<(DocumentSectionKey, string, string)>();
        while (reader.Read())
            sections.Add((new(reader.GetInt64(0), document.Id, document.Revision), reader.GetString(1), reader.GetString(2)));
        return sections;
    }

    internal List<InjectedMemoryFact> SemanticEvidence(IEnumerable<DocumentSectionKey> keys, int limit)
    {
        using var connection = new SqliteConnection(database.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT d.id,d.file_name,d.revision,d.updated_at,s.heading,s.passage
            FROM organization_sections s JOIN organization_documents d ON d.id=s.document_id
            WHERE s.row_id=$row AND d.id=$id AND d.revision=$revision
            """;
        var hits = new List<InjectedMemoryFact>();
        foreach (var key in keys)
        {
            command.Parameters.Clear();
            command.Parameters.AddWithValue("$row", key.Row);
            command.Parameters.AddWithValue("$id", key.Document);
            command.Parameters.AddWithValue("$revision", key.Revision);
            using var reader = command.ExecuteReader();
            if (!reader.Read()) return [];
            hits.Add(DocumentHit(reader));
        }
        return hits.Count == 0 ? [] : ExpandDocumentEvidence(connection, hits, limit);
    }
}
