using System.Text.Json;

using Kautuka.Gateway.Domain.Memory;

using Microsoft.Data.Sqlite;

namespace Kautuka.Gateway.Infrastructure.Configuration;

internal sealed partial class SqliteAgentMemoryFactRepository(SqliteAgentStoreDatabase database) : IAgentMemoryFactRepository
{
    public bool WasExtractionApplied(string storageLocatorKey, string jobId)
    {
        if (!database.Exists(storageLocatorKey)) return false;
        using var connection = database.OpenCurrentConnection(storageLocatorKey);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM memory_applied_extraction_jobs WHERE job_id=$job";
        command.Parameters.AddWithValue("$job", jobId);
        return command.ExecuteScalar() is not null;
    }

    public IReadOnlyList<GatewayMemoryFact> ListMemoryFacts(string storageLocatorKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageLocatorKey);
        if (!database.Exists(storageLocatorKey))
        {
            return [];
        }

        using var connection = database.OpenCurrentConnection(storageLocatorKey);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, target_type, target_id, owner_user_id, title, content, category, source, confidence, created_at, updated_at, session_id,
                   (SELECT subject_key FROM memory_fact_quotes WHERE fact_id=runtime_memory_facts.id), NULL
            FROM runtime_memory_facts
            ORDER BY updated_at DESC;
            """;
        return ReadFacts(command);
    }

    public IReadOnlyList<GatewayMemoryFact> Search(string locator, string targetId, string owner, string query,
        double confidence, int limit, IReadOnlyList<string> hitIds, bool extractedOnly = false, bool selfOnly = false, bool includeSourceQuotes = false,
        bool sharedOnly = false)
    {
        if (limit <= 0 || string.IsNullOrWhiteSpace(owner) || !database.Exists(locator)) return [];
        if (sharedOnly && hitIds.Count > 0) return [];
        using var connection = database.OpenCurrentConnection(locator);
        return Search(connection, targetId, owner, query, confidence, limit, hitIds, extractedOnly, selfOnly, includeSourceQuotes, sharedOnly);
    }

    private static List<GatewayMemoryFact> Search(SqliteConnection connection, string targetId, string owner,
        string query, double confidence, int limit, IReadOnlyList<string> hitIds, bool extractedOnly, bool selfOnly,
        bool includeSourceQuotes, bool sharedOnly)
    {
        string bounded = query[..Math.Min(1024, query.Length)];
        var location = sharedOnly || includeSourceQuotes ? LocationQueryTerms(bounded) : null;
        if (location is null && (extractedOnly || includeSourceQuotes || sharedOnly))
            location = StoredObjectTerms(bounded);
        if (location is { Length: 0 or > 16 }) return [];
        using var command = connection.CreateCommand();
        const string factColumns = "f.id, f.target_type, f.target_id, f.owner_user_id, f.title, f.content, f.category, f.source, f.confidence, f.created_at, f.updated_at";
        string columns = sharedOnly ? factColumns + ", NULL, NULL, NULL"
            : factColumns + ", f.session_id, (SELECT subject_key FROM memory_fact_quotes WHERE fact_id=f.id), CASE WHEN $includeQuotes THEN (SELECT source_quote FROM memory_fact_quotes WHERE fact_id=f.id) END";
        string eligible = "f.target_type='agent' AND f.target_id=$target AND f.owner_user_id=$owner AND f.confidence >= $confidence";
        if (extractedOnly) eligible += """
             AND (f.source='model-extraction' OR (f.source='owner' AND f.id LIKE 'explicit-%'
                  AND EXISTS (SELECT 1 FROM memory_fact_quotes q WHERE q.fact_id=f.id AND q.subject_key='self')))
            """;
        if (selfOnly && sharedOnly)
        {
            // Direct saves and owner edits can lack extraction metadata. A possessive
            // like "my sister" alone cannot establish that this is an owner fact.
            eligible += """
                 AND (EXISTS (SELECT 1 FROM memory_fact_quotes q WHERE q.fact_id=f.id AND q.subject_key='self')
                      OR (f.source IN ('owner','model-extraction')
                          AND NOT EXISTS (SELECT 1 FROM memory_fact_quotes q WHERE q.fact_id=f.id)
                          AND (lower(trim(f.content)) LIKE 'i %'
                               OR lower(trim(f.content)) LIKE 'my favourite %'
                               OR lower(trim(f.content)) LIKE 'my favorite %'
                               OR lower(trim(f.content)) LIKE 'my preferred %'
                               OR lower(trim(f.content)) LIKE 'my usual %'
                               OR lower(trim(f.content)) LIKE 'my regular %')))
                """;
        }
        else if (selfOnly) eligible += " AND EXISTS (SELECT 1 FROM memory_fact_quotes q WHERE q.fact_id=f.id AND q.subject_key='self')";
        if (!sharedOnly) command.Parameters.AddWithValue("$includeQuotes", includeSourceQuotes);
        if (hitIds.Count > 0)
        {
#pragma warning disable CA2100 // Only fixed column and predicate fragments are interpolated. IDs and filters use parameters.
            command.CommandText = $"SELECT {columns} FROM json_each($ids) h JOIN runtime_memory_facts f ON f.id=h.value WHERE {eligible} ORDER BY h.key LIMIT $limit";
#pragma warning restore CA2100
            command.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(hitIds.ToArray(), KautukaJsonContext.Default.StringArray));
        }
        else
        {
            string match = location is null ? BuildMatch(query, sharedOnly || includeSourceQuotes || extractedOnly, sharedOnly)
                : string.Join(" AND ", location.Select(forms => "(" + string.Join(" OR ", forms.Select(term => $"\"{term}\"")) + ")"));
            if (match.Length == 0) return [];
            if (sharedOnly) match = "{title content}:(" + match + ")";
#pragma warning disable CA2100 // Projection and predicates are fixed application SQL. All user and MATCH values are bound parameters.
            command.CommandText = !sharedOnly && (extractedOnly || includeSourceQuotes) ? $"""
                WITH normalized AS MATERIALIZED (
                    SELECT f.rowid AS fact, rank AS relevance FROM memory_search
                    JOIN runtime_memory_facts f ON f.rowid=memory_search.rowid
                    WHERE memory_search MATCH $match AND {eligible}
                    ORDER BY rank, f.updated_at DESC, f.id LIMIT $limit
                ), quotations AS MATERIALIZED (
                    SELECT f.rowid AS fact, rank AS relevance FROM memory_quote_search
                    JOIN memory_fact_quotes q ON q.rowid=memory_quote_search.rowid
                    JOIN runtime_memory_facts f ON f.id=q.fact_id
                    WHERE memory_quote_search MATCH $match AND {eligible}
                    ORDER BY rank, f.updated_at DESC, f.id LIMIT $limit
                ), ranks AS (
                    SELECT fact, row_number() OVER (ORDER BY relevance,fact) AS position FROM normalized
                    UNION ALL
                    SELECT fact, row_number() OVER (ORDER BY relevance,fact) AS position FROM quotations
                ), scores AS (
                    SELECT fact, sum(1.0/position) AS relevance FROM ranks GROUP BY fact
                )
                SELECT {columns} FROM scores JOIN runtime_memory_facts f ON f.rowid=scores.fact
                ORDER BY scores.relevance DESC, f.updated_at DESC, f.id LIMIT $limit
                """ : $"SELECT {columns} FROM memory_search JOIN runtime_memory_facts f ON f.rowid=memory_search.rowid WHERE memory_search MATCH $match AND {eligible} ORDER BY rank, f.updated_at DESC, f.id LIMIT $limit";
#pragma warning restore CA2100
            command.Parameters.AddWithValue("$match", match);
        }
        command.Parameters.AddWithValue("$target", targetId);
        command.Parameters.AddWithValue("$owner", owner);
        command.Parameters.AddWithValue("$confidence", confidence);
        command.Parameters.AddWithValue("$limit", limit);
        var found = ReadFacts(command);
        if (extractedOnly) found.RemoveAll(f => f.Source == "owner" && !ExplicitMemory.CanCorrect(f, query));
        if (location is null || extractedOnly) return found;
        var grounded = new List<GatewayMemoryFact>();
        foreach (var fact in found)
        {
            string? quote = fact.SourceQuote is null ? null : FindLocationEvidence(fact.SourceQuote, location);
            string? normalized = FindLocationEvidence(fact.Content, location);
            if (quote is not null || normalized is not null)
                grounded.Add(fact with { Content = normalized ?? fact.Content, SourceQuote = quote });
        }
        return grounded;
    }

    private static readonly HashSet<string> stopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "the", "is", "it", "i", "we", "me", "my", "our", "what", "which", "when", "where",
        "who", "how", "do", "does", "did", "for", "at", "in", "of", "on", "to", "and", "or", "can",
        "should", "would", "could", "are", "be", "please", "this", "that", "you", "with", "have"
    };

    private static readonly HashSet<string> temporalQueryWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "before", "previous", "previously", "originally", "formerly", "earlier", "now", "currently", "these", "days", "then",
        "was", "were", "used", "use", "prior", "past", "changed", "get", "usually", "typically", "about"
    };

    internal static string PersonalMatch(string question)
    {
        string query = question[..Math.Min(question.Length, 1024)];
        var location = LocationQueryTerms(query) ?? StoredObjectTerms(query);
        var terms = location ?? OriginalQuestionTerms(query)
            .Where(forms => !preferenceWords.Contains(forms[0])).ToArray();
        if (terms.Length is 0 or > 16) return string.Empty;
        return string.Join(location is null ? " OR " : " AND ", terms.Select(forms =>
            "(" + string.Join(" OR ", forms.Select(term => $"\"{term}\"")) + ")"));
    }

    private static readonly HashSet<string> preferenceWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "favourite", "favorite", "prefer", "preferred", "preference", "preferences", "like"
    };

    private static string BuildMatch(string query, bool temporalRecall = false, bool sharedOnly = false)
    {
        var terms = System.Text.RegularExpressions.Regex.Matches(query, @"[\p{L}\p{N}]+")
            .Select(match => match.Value)
            .Where(term => term.Length <= 128 && !stopWords.Contains(term) && (!temporalRecall || !temporalQueryWords.Contains(term)))
            .Where(term => !sharedOnly || (!searchQuestionScaffolding.Contains(term) && !ordinaryQuestionWords.Contains(term) && !preferenceWords.Contains(term)))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(32);
        return string.Join(" OR ", terms.Select(term => $"\"{term}\""));
    }

    private static List<GatewayMemoryFact> ReadFacts(SqliteCommand command)
    {
        var facts = new List<GatewayMemoryFact>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            facts.Add(new GatewayMemoryFact(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetString(6),
                reader.GetString(7),
                reader.GetDouble(8),
                reader.GetString(9),
                reader.GetString(10),
                reader.IsDBNull(11) ? null : reader.GetString(11))
            { SubjectKey = reader.IsDBNull(12) ? null : reader.GetString(12), SourceQuote = reader.IsDBNull(13) ? null : reader.GetString(13) });
        }

        return facts;
    }

    public IReadOnlyList<GatewayMemoryFact> UpsertMemoryFacts(string storageLocatorKey, IReadOnlyList<GatewayMemoryFact> facts, string? queuedAt = null, bool explicitCommand = false, string? extractionJobId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageLocatorKey);
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.Count == 0 && extractionJobId is null)
        {
            return [];
        }

        using var connection = database.OpenCurrentConnection(storageLocatorKey);
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
        var saved = new List<GatewayMemoryFact>(facts.Count);
        if (extractionJobId is not null)
        {
            using var receipt = connection.CreateCommand();
            receipt.Transaction = transaction;
            receipt.CommandText = "INSERT INTO memory_applied_extraction_jobs(job_id) VALUES ($job) ON CONFLICT DO NOTHING";
            receipt.Parameters.AddWithValue("$job", extractionJobId);
            if (receipt.ExecuteNonQuery() == 0) return [];
        }
        foreach (GatewayMemoryFact candidate in facts)
        {
            GatewayMemoryFact fact = candidate;
            if (explicitCommand)
            {
                using var replay = connection.CreateCommand();
                replay.Transaction = transaction;
                replay.CommandText = "SELECT 1 FROM memory_deleted_claims WHERE owner_user_id=$owner AND fingerprint=$id";
                replay.Parameters.AddWithValue("$owner", fact.OwnerUserId);
                replay.Parameters.AddWithValue("$id", "id:" + MemoryClaimEvidence.Hash(fact.Id));
                if (replay.ExecuteScalar() is not null) continue;
            }
            if (queuedAt is not null && WasDeleted(connection, transaction, fact, queuedAt))
            {
                using var notice = connection.CreateCommand();
                notice.Transaction = transaction;
                notice.CommandText = "INSERT INTO memory_skipped_extractions(owner_user_id,candidate_id,session_id) VALUES ($owner,$candidate,$session) ON CONFLICT DO NOTHING";
                notice.Parameters.AddWithValue("$owner", fact.OwnerUserId);
                notice.Parameters.AddWithValue("$candidate", fact.Id);
                notice.Parameters.AddWithValue("$session", (object?)fact.SessionId ?? DBNull.Value);
                notice.ExecuteNonQuery();
                continue;
            }
            // A job from an older installation may have written its facts before receipts existed.
            if (extractionJobId is not null)
            {
                using var existing = connection.CreateCommand();
                existing.Transaction = transaction;
                existing.CommandText = "SELECT 1 FROM runtime_memory_facts WHERE id=$id";
                existing.Parameters.AddWithValue("$id", candidate.Id);
                if (existing.ExecuteScalar() is not null) continue;
            }
            if (fact.Replaces is { } previous)
            {
                if (extractionJobId is null || !ArchivePreviousVersion(connection, transaction, previous, fact)) continue;
                fact = fact with { Id = previous.Id, CreatedAt = previous.CreatedAt, Replaces = null };
            }
            saved.Add(fact);
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO runtime_memory_facts (id, target_type, target_id, owner_user_id, title, content, category, source, confidence, created_at, updated_at, session_id)
                VALUES ($id, $targetType, $targetId, $ownerUserId, $title, $content, $category, $source, $confidence, $createdAt, $updatedAt, $sessionId)
                ON CONFLICT(id) DO UPDATE SET
                    title = excluded.title,
                    content = excluded.content,
                    category = excluded.category,
                    source = excluded.source,
                    confidence = excluded.confidence,
                    updated_at = excluded.updated_at,
                    session_id = excluded.session_id;
                """;
            AddMemoryFactParameters(command, fact);
            command.ExecuteNonQuery();
            if (fact.SourceQuote is { } quote)
            {
                command.CommandText = "INSERT INTO memory_fact_quotes(fact_id,source_quote,subject_key) VALUES ($id,$quote,$subject) ON CONFLICT(fact_id) DO UPDATE SET source_quote=excluded.source_quote,subject_key=excluded.subject_key";
                command.Parameters.AddWithValue("$quote", quote);
                command.Parameters.AddWithValue("$subject", (object?)fact.SubjectKey ?? DBNull.Value);
                command.ExecuteNonQuery();
            }
            if (fact.EvidenceFingerprint is not null)
            {
                command.CommandText = "INSERT INTO memory_fact_evidence(fact_id, fingerprint) VALUES ($id,$evidence) ON CONFLICT(fact_id) DO UPDATE SET fingerprint=excluded.fingerprint";
                command.Parameters.AddWithValue("$evidence", fact.EvidenceFingerprint);
                command.ExecuteNonQuery();
            }
        }

        transaction.Commit();
        return saved;
    }

    public SkippedMemoryExtraction[] ListSkippedExtractions(string locator, string owner)
    {
        if (!database.Exists(locator)) return [];
        using var connection = database.OpenCurrentConnection(locator);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT session_id, count(*) FROM memory_skipped_extractions
            WHERE owner_user_id=$owner GROUP BY session_id ORDER BY session_id;
            """;
        command.Parameters.AddWithValue("$owner", owner);
        using var reader = command.ExecuteReader();
        var notices = new List<SkippedMemoryExtraction>();
        while (reader.Read())
            notices.Add(new(reader.IsDBNull(0) ? null : reader.GetString(0), reader.GetInt32(1)));
        return notices.ToArray();
    }

    public bool DeleteMemoryFact(string storageLocatorKey, string factId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageLocatorKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(factId);
        using var connection = database.OpenCurrentConnection(storageLocatorKey);
        using SqliteCommand command = connection.CreateCommand();
        using var transaction = connection.BeginTransaction(deferred: false);
        command.Transaction = transaction;
        command.CommandText = """
            SELECT owner_user_id,f.id,content,e.fingerprint FROM runtime_memory_facts f
            LEFT JOIN memory_fact_evidence e ON e.fact_id=f.id WHERE f.id=$id
            UNION ALL
            SELECT f.owner_user_id,r.replacement_id,r.content,r.evidence_fingerprint FROM memory_fact_revisions r
            JOIN runtime_memory_facts f ON f.id=r.fact_id WHERE r.fact_id=$id
            """;
        command.Parameters.AddWithValue("$id", factId);
        string? owner = null;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                owner = reader.GetString(0);
                keys.UnionWith(ClaimKeys(reader.GetString(1), string.Empty, reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3)));
            }
        }
        if (owner is null) return false;
        foreach (string key in keys)
        {
            using var tombstone = connection.CreateCommand();
            tombstone.Transaction = transaction;
            tombstone.CommandText = "INSERT INTO memory_deleted_claims VALUES($owner,$key,$now) ON CONFLICT(owner_user_id,fingerprint) DO UPDATE SET deleted_at=MAX(deleted_at,excluded.deleted_at)";
            tombstone.Parameters.AddWithValue("$owner", owner);
            tombstone.Parameters.AddWithValue("$key", key);
            tombstone.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            tombstone.ExecuteNonQuery();
        }
        command.CommandText = "DELETE FROM runtime_memory_facts WHERE id = $id;";
        bool deleted = command.ExecuteNonQuery() == 1;
        transaction.Commit();
        return deleted;
    }

    private static string[] ClaimKeys(string id, string title, string content, string? evidence)
    {
        var keys = new List<string> { "id:" + MemoryClaimEvidence.Hash(id),
            "claim:" + MemoryClaimEvidence.Hash(MemoryClaimEvidence.Normalize(content)) };
        // Legacy notes often used the entire original statement as their title.
        if (BuildMatch(title).Split(" OR ", StringSplitOptions.RemoveEmptyEntries).Length >= 3)
            keys.Add("claim:" + MemoryClaimEvidence.Hash(MemoryClaimEvidence.Normalize(title)));
        if (evidence is not null) keys.Add("source:" + evidence);
        return keys.ToArray();
    }

    private static bool ArchivePreviousVersion(SqliteConnection connection, SqliteTransaction transaction,
        GatewayMemoryFact previous, GatewayMemoryFact replacement)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO memory_fact_revisions(fact_id,replacement_id,title,content,category,confidence,session_id,evidence_fingerprint,source_quote,subject_key,updated_at,replaced_at)
            SELECT id,$replacement,title,content,category,confidence,session_id,
                   (SELECT fingerprint FROM memory_fact_evidence WHERE fact_id=$previous),
                   (SELECT source_quote FROM memory_fact_quotes WHERE fact_id=$previous),$subject,updated_at,$now
            FROM runtime_memory_facts WHERE id=$previous AND target_type=$type AND target_id=$target AND owner_user_id=$owner
              AND (source='model-extraction' OR (source='owner' AND $explicit=1))
              AND updated_at=$expected AND content=$content
              AND julianday(updated_at)<=julianday($now)
              AND EXISTS (SELECT 1 FROM memory_fact_quotes WHERE fact_id=$previous AND subject_key=$subject)
            """;
        command.Parameters.AddWithValue("$previous", previous.Id);
        command.Parameters.AddWithValue("$explicit", ExplicitMemory.CanCorrect(previous, replacement.SourceQuote ?? ""));
        command.Parameters.AddWithValue("$replacement", replacement.Id);
        command.Parameters.AddWithValue("$subject", (object?)replacement.SubjectKey ?? DBNull.Value);
        command.Parameters.AddWithValue("$type", replacement.TargetType);
        command.Parameters.AddWithValue("$target", replacement.TargetId);
        command.Parameters.AddWithValue("$owner", replacement.OwnerUserId);
        command.Parameters.AddWithValue("$expected", previous.UpdatedAt);
        command.Parameters.AddWithValue("$content", previous.Content);
        command.Parameters.AddWithValue("$now", replacement.UpdatedAt);
        return command.ExecuteNonQuery() == 1;
    }

    private static bool WasDeleted(SqliteConnection connection, SqliteTransaction transaction, GatewayMemoryFact fact, string queuedAt)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // Previously deleted facts only have an owner cutoff on upgraded databases.
        command.CommandText = """
            SELECT 1 FROM memory_deleted_claims WHERE owner_user_id=$owner AND deleted_at >= $queued
              AND fingerprint IN (SELECT value FROM json_each($keys))
            UNION ALL SELECT 1 FROM memory_extraction_cutoff WHERE owner_user_id=$owner AND deleted_at >= $queued LIMIT 1
            """;
        command.Parameters.AddWithValue("$owner", fact.OwnerUserId);
        command.Parameters.AddWithValue("$queued", queuedAt);
        command.Parameters.AddWithValue("$keys", JsonSerializer.Serialize(ClaimKeys(fact.Id, fact.Title, fact.Content, fact.EvidenceFingerprint), KautukaJsonContext.Default.StringArray));
        return command.ExecuteScalar() is not null;
    }

    private static void AddMemoryFactParameters(SqliteCommand command, GatewayMemoryFact fact)
    {
        command.Parameters.AddWithValue("$id", fact.Id);
        command.Parameters.AddWithValue("$targetType", fact.TargetType);
        command.Parameters.AddWithValue("$targetId", fact.TargetId);
        command.Parameters.AddWithValue("$ownerUserId", fact.OwnerUserId);
        command.Parameters.AddWithValue("$title", fact.Title);
        command.Parameters.AddWithValue("$content", fact.Content);
        command.Parameters.AddWithValue("$category", fact.Category);
        command.Parameters.AddWithValue("$source", fact.Source);
        command.Parameters.AddWithValue("$confidence", fact.Confidence);
        command.Parameters.AddWithValue("$createdAt", fact.CreatedAt);
        command.Parameters.AddWithValue("$updatedAt", fact.UpdatedAt);
        command.Parameters.AddWithValue("$sessionId", (object?)fact.SessionId ?? DBNull.Value);
    }
}
