using System.Text.RegularExpressions;

using Microsoft.Data.Sqlite;

namespace Kautuka.Gateway.Infrastructure.Configuration;

internal sealed partial class OrganizationKnowledgeStore
{
    // A ranking from either search path can land on one half of a rule. Keep
    // ranked results first and use one free slot for a connected section.
    internal static List<InjectedMemoryFact> ExpandDocumentEvidence(SqliteConnection connection,
        IReadOnlyList<InjectedMemoryFact> hits, int limit)
    {
        var result = hits.Take(Math.Min(100, limit)).ToList();
        if (result.Count != 1 || limit <= 1) return result;
        var first = result[0];
        string heading = first.Title[(first.Title.LastIndexOf(" / ", StringComparison.Ordinal) + 3)..];
        var phrases = HeadingPhrase().Matches(heading).Concat(PassagePhrase().Matches(first.Content))
            .Select(m => $"\"{m.Groups[1].Value}\"")
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(32);
        // A common template is not evidence that two subjects share a rule.
        // Probe only the FTS postings and stop once the frequency cap is crossed.
        using var probe = connection.CreateCommand();
        probe.CommandText = "SELECT 1 FROM organization_passages WHERE organization_passages MATCH $phrase LIMIT 1 OFFSET $max";
        probe.Parameters.AddWithValue("$max", MaxPartialFrequency(connection));
        var parameter = probe.Parameters.Add("$phrase", SqliteType.Text);
        var distinctive = new List<string>();
        foreach (string phrase in phrases)
        {
            parameter.Value = phrase;
            if (probe.ExecuteScalar() is null) distinctive.Add(phrase);
        }

        // Repeated wording can connect rules under different headings. Without
        // that evidence, only consider a rule followed by a qualification.
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT d.id,d.file_name,d.revision,d.updated_at,s.heading,s.passage,
                   s.row_id IN (SELECT rowid FROM organization_passages WHERE organization_passages MATCH $phrases) AS related,
                   s.row_id>anchor.row_id
            FROM organization_documents d JOIN organization_sections anchor ON anchor.document_id=d.id
            JOIN organization_sections s ON s.document_id=d.id
            WHERE d.id=$id AND d.updated_at=$updated AND anchor.passage=$passage
              AND d.file_name || ' (v' || d.revision || ') / ' || anchor.heading=$title
              AND s.row_id<>anchor.row_id AND (abs(s.row_id-anchor.row_id)=1 OR related)
            ORDER BY related DESC,abs(s.row_id-anchor.row_id),s.row_id LIMIT 3
            """;
        command.Parameters.AddWithValue("$id", first.SourceId);
        command.Parameters.AddWithValue("$updated", first.UpdatedAt);
        command.Parameters.AddWithValue("$passage", first.Content);
        command.Parameters.AddWithValue("$title", first.Title);
        command.Parameters.AddWithValue("$phrases", distinctive.Count == 0 ? "\"\"" : $"passage : ({string.Join(" OR ", distinctive)})");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            bool follows = reader.GetBoolean(7);
            if (!reader.GetBoolean(6) && !Qualification().IsMatch(follows ? reader.GetString(4) : heading)
                && !Qualification().IsMatch(follows ? reader.GetString(5) : first.Content)) continue;
            result.Add(DocumentHit(reader));
            break;
        }
        return result;
    }

    [GeneratedRegex(@"\b(?=(\p{L}{4,64}\s+\p{L}{4,64})\b)", RegexOptions.CultureInvariant, 100)]
    private static partial Regex HeadingPhrase();

    [GeneratedRegex(@"\b(?=(\p{L}{4,64}\s+\p{L}{4,64}\s+\p{L}{3,64})\b)", RegexOptions.CultureInvariant, 100)]
    private static partial Regex PassagePhrase();

    [GeneratedRegex(@"(?:^| / )(?:exceptions?|exemptions?|exclusions?|restrictions?|unless|except|however)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex Qualification();
}
