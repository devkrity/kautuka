using System.Text.Json;

namespace Kautuka.Gateway.Infrastructure.Configuration;

internal sealed partial class SqliteAgentMemoryFactRepository
{
    public IReadOnlyList<InjectedMemoryFact> SearchSavedFacts(string locator, string agent, string owner, string session,
        string query, string originalQuestion, double confidence, int limit, bool selfOnly)
    {
        if (limit <= 0 || string.IsNullOrWhiteSpace(query) || string.IsNullOrWhiteSpace(originalQuestion)
            || !IsPrivateChat(locator, agent, owner, session)) return [];
        string question = originalQuestion[..Math.Min(1024, originalQuestion.Length)];
        var location = LocationQueryTerms(question);
        // Preserve concrete terms from the owner's question when the model proposes broader alternatives.
        var anchors = OriginalQuestionTerms(question);
        if (location is { Length: 0 or > 16 }) return [];
        // A comma-separated list expresses alternative concepts; a multiword alternative remains a phrase.
        string[] concepts = query[..Math.Min(1024, query.Length)].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Take(8).Select(s => string.Join(' ', HistoryWords(s).Where(w => Meaningful(w) && !temporalQueryWords.Contains(w)
                && !ordinaryQuestionWords.Contains(w) && !stopWords.Contains(w)).Take(8)))
            .Where(s => s.Length != 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (concepts.Length == 0) return [];
        string match = "title:(" + string.Join(" OR ", concepts.Select(s => $"\"{s}\"")) + ")";
        using var connection = database.OpenCurrentConnection(locator);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT f.id,f.title,f.content,f.updated_at FROM memory_search
            JOIN runtime_memory_facts f ON f.rowid=memory_search.rowid
            LEFT JOIN memory_fact_quotes q ON q.fact_id=f.id
            WHERE memory_search MATCH $match AND f.target_type='agent' AND f.target_id=$agent AND f.owner_user_id=$owner
              AND f.source='model-extraction' AND f.confidence >= $confidence AND ($self=0 OR q.subject_key='self')
              AND EXISTS (SELECT 1 FROM runtime_sessions dest WHERE dest.id=$current AND dest.owner_user_id=$owner
                  AND dest.target_id=$agent AND dest.target_type='agent' AND dest.originator='chat' AND dest.archived_at IS NULL)
            ORDER BY rank,f.updated_at DESC,f.id LIMIT $limit
            """;
        command.Parameters.AddWithValue("$match", match);
        command.Parameters.AddWithValue("$agent", agent);
        command.Parameters.AddWithValue("$owner", owner);
        command.Parameters.AddWithValue("$current", session);
        command.Parameters.AddWithValue("$confidence", confidence);
        command.Parameters.AddWithValue("$self", selfOnly);
        command.Parameters.AddWithValue("$limit", Math.Min(limit, 100));
        using var reader = command.ExecuteReader();
        var results = new List<InjectedMemoryFact>();
        while (reader.Read())
        {
            string? content = reader.GetString(2);
            if (location is not null) content = FindLocationEvidence(content, location);
            if (content is null) continue;
            if (location is null && anchors.Length > 0)
            {
                var terms = HistoryWords(reader.GetString(1)).Concat(HistoryWords(content)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (!anchors.All(forms => forms.Any(terms.Contains))) continue;
            }
            results.Add(new InjectedMemoryFact("agent", reader.GetString(0), reader.GetString(1),
                content, "saved memory", reader.GetString(3)));
        }
        return results;
    }

    private static readonly HashSet<string> searchQuestionScaffolding = new(StringComparer.OrdinalIgnoreCase)
    {
        "around", "about", "normally", "generally", "usual", "typical", "personally", "tend"
    };

    public IReadOnlyList<InjectedMemoryFact> PriorVersions(string locator, string agent, string owner,
        IReadOnlyList<string> activeIds, double confidence, int limit)
    {
        if (activeIds.Count == 0 || limit <= 0 || string.IsNullOrWhiteSpace(owner) || !database.Exists(locator)) return [];
        using var connection = database.OpenCurrentConnection(locator);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT r.title,r.source_quote,r.category,r.updated_at,r.session_id,r.replaced_at
            FROM json_each($ids) hits JOIN runtime_memory_facts f ON f.id=hits.value
            JOIN memory_fact_revisions r ON r.fact_id=f.id
            WHERE f.target_type='agent' AND f.target_id=$agent AND f.owner_user_id=$owner AND f.source='model-extraction'
              AND f.confidence >= $confidence AND r.confidence >= $confidence AND length(trim(r.source_quote))>0
              AND EXISTS (SELECT 1 FROM memory_fact_quotes q WHERE q.fact_id=f.id AND q.subject_key=r.subject_key)
            ORDER BY hits.key,r.replaced_at DESC,r.replacement_id LIMIT $limit
            """;
        command.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(activeIds.Take(100).ToArray(), KautukaJsonContext.Default.StringArray));
        command.Parameters.AddWithValue("$agent", agent);
        command.Parameters.AddWithValue("$owner", owner);
        command.Parameters.AddWithValue("$confidence", confidence);
        command.Parameters.AddWithValue("$limit", Math.Min(limit, 100));
        using var reader = command.ExecuteReader();
        var results = new List<InjectedMemoryFact>();
        while (reader.Read())
        {
            results.Add(new InjectedMemoryFact("agent", agent, reader.GetString(0), reader.GetString(1), reader.GetString(2),
                reader.GetString(3), EvidenceSession: reader.IsDBNull(4) ? null : reader.GetString(4), ReplacedAt: reader.GetString(5)));
        }
        return results;
    }
}
