using System.Text.Json;

using Microsoft.Data.Sqlite;

namespace Kautuka.Gateway.Infrastructure.Configuration;

internal sealed class SqliteAgentMemoryFactRepository(SqliteAgentStoreDatabase database) : IAgentMemoryFactRepository
{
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
            SELECT id, target_type, target_id, owner_user_id, title, content, category, source, confidence, created_at, updated_at, session_id
            FROM runtime_memory_facts
            ORDER BY updated_at DESC;
            """;
        return ReadFacts(command);
    }

    public IReadOnlyList<GatewayMemoryFact> Search(string locator, string targetId, string owner, string query,
        double confidence, int limit, IReadOnlyList<string> hitIds)
    {
        if (limit <= 0 || string.IsNullOrWhiteSpace(owner) || !database.Exists(locator)) return [];
        using var connection = database.OpenCurrentConnection(locator);
        using var command = connection.CreateCommand();
        const string columns = "f.id, f.target_type, f.target_id, f.owner_user_id, f.title, f.content, f.category, f.source, f.confidence, f.created_at, f.updated_at, f.session_id";
        const string eligible = "f.target_type='agent' AND f.target_id=$target AND f.owner_user_id=$owner AND f.confidence >= $confidence";
        if (hitIds.Count > 0)
        {
            command.CommandText = $"SELECT {columns} FROM json_each($ids) h JOIN runtime_memory_facts f ON f.id=h.value WHERE {eligible} ORDER BY h.key LIMIT $limit";
            command.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(hitIds.ToArray(), KautukaJsonContext.Default.StringArray));
        }
        else
        {
            string match = BuildMatch(query);
            if (match.Length == 0) return [];
            command.CommandText = $"SELECT {columns} FROM memory_search JOIN runtime_memory_facts f ON f.rowid=memory_search.rowid WHERE memory_search MATCH $match AND {eligible} ORDER BY rank, f.updated_at DESC, f.id LIMIT $limit";
            command.Parameters.AddWithValue("$match", match);
        }
        command.Parameters.AddWithValue("$target", targetId);
        command.Parameters.AddWithValue("$owner", owner);
        command.Parameters.AddWithValue("$confidence", confidence);
        command.Parameters.AddWithValue("$limit", limit);
        return ReadFacts(command);
    }

    private static readonly HashSet<string> stopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "the", "is", "it", "i", "we", "me", "my", "our", "what", "which", "when", "where",
        "who", "how", "do", "does", "did", "for", "at", "in", "of", "on", "to", "and", "or", "can",
        "should", "would", "could", "are", "be", "please", "this", "that", "you", "with", "have"
    };

    private static string BuildMatch(string query)
    {
        var terms = System.Text.RegularExpressions.Regex.Matches(query, @"[\p{L}\p{N}]+")
            .Select(match => match.Value)
            .Where(term => term.Length <= 128 && !stopWords.Contains(term))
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
                reader.IsDBNull(11) ? null : reader.GetString(11)));
        }

        return facts;
    }

    public bool UpsertMemoryFacts(string storageLocatorKey, IReadOnlyList<GatewayMemoryFact> facts, string? queuedAt = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageLocatorKey);
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.Count == 0)
        {
            return false;
        }

        using var connection = database.OpenCurrentConnection(storageLocatorKey);
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
        // A pending extraction may paraphrase a deleted claim and allocate a different fact ID.
        // Invalidate older work for this owner in this helper store before writing any output.
        if (queuedAt is not null)
        {
            using var cutoff = connection.CreateCommand();
            cutoff.Transaction = transaction;
            cutoff.CommandText = "SELECT 1 FROM memory_extraction_cutoff WHERE owner_user_id=$owner AND deleted_at >= $queued";
            cutoff.Parameters.AddWithValue("$owner", facts[0].OwnerUserId);
            cutoff.Parameters.AddWithValue("$queued", queuedAt);
            if (cutoff.ExecuteScalar() is not null)
            {
                foreach (var fact in facts)
                {
                    using var notice = connection.CreateCommand();
                    notice.Transaction = transaction;
                    notice.CommandText = """
                        INSERT INTO memory_skipped_extractions(owner_user_id,candidate_id,session_id)
                        VALUES ($owner,$candidate,$session) ON CONFLICT DO NOTHING;
                        """;
                    notice.Parameters.AddWithValue("$owner", fact.OwnerUserId);
                    notice.Parameters.AddWithValue("$candidate", fact.Id);
                    notice.Parameters.AddWithValue("$session", (object?)fact.SessionId ?? DBNull.Value);
                    notice.ExecuteNonQuery();
                }
                transaction.Commit();
                return false;
            }
        }
        foreach (GatewayMemoryFact fact in facts)
        {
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
        }

        transaction.Commit();
        return true;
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
            INSERT INTO memory_extraction_cutoff(owner_user_id, deleted_at)
            SELECT owner_user_id, $now FROM runtime_memory_facts WHERE id=$id
            ON CONFLICT(owner_user_id) DO UPDATE SET deleted_at=MAX(deleted_at,excluded.deleted_at);
            """;
        command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        command.Parameters.AddWithValue("$id", factId);
        command.ExecuteNonQuery();
        command.CommandText = "DELETE FROM runtime_memory_facts WHERE id = $id;";
        bool deleted = command.ExecuteNonQuery() == 1;
        transaction.Commit();
        return deleted;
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
