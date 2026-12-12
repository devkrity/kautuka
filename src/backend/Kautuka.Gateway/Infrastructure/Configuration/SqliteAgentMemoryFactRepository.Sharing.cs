namespace Kautuka.Gateway.Infrastructure.Configuration;

internal sealed partial class SqliteAgentMemoryFactRepository
{
    public bool SetFactSharing(string locator, string agent, string owner, string factId, bool shared)
    {
        if (string.IsNullOrWhiteSpace(owner) || !database.Exists(locator)) return false;
        using var connection = database.OpenCurrentConnection(locator);
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1 FROM runtime_memory_facts
            WHERE id=$id AND target_type='agent' AND target_id=$agent AND owner_user_id=$owner
            """;
        command.Parameters.AddWithValue("$agent", agent);
        command.Parameters.AddWithValue("$owner", owner);
        command.Parameters.AddWithValue("$id", factId);
        if (command.ExecuteScalar() is null) return false;
        if (shared)
            command.CommandText = "INSERT INTO memory_shared_facts(fact_id) VALUES ($id) ON CONFLICT DO NOTHING";
        else
            command.CommandText = "DELETE FROM memory_shared_facts WHERE fact_id=$id";
        command.ExecuteNonQuery();
        transaction.Commit();
        return true;
    }

    public string[] ListSharedFacts(string locator, string agent, string owner)
    {
        if (string.IsNullOrWhiteSpace(owner) || !database.Exists(locator)) return [];
        using var connection = database.OpenCurrentConnection(locator);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT f.id FROM memory_shared_facts g JOIN runtime_memory_facts f ON f.id=g.fact_id
            WHERE f.target_type='agent' AND f.target_id=$agent AND f.owner_user_id=$owner
            ORDER BY f.id
            """;
        command.Parameters.AddWithValue("$agent", agent);
        command.Parameters.AddWithValue("$owner", owner);
        using var reader = command.ExecuteReader();
        var ids = new List<string>();
        while (reader.Read()) ids.Add(reader.GetString(0));
        return [.. ids];
    }
}
