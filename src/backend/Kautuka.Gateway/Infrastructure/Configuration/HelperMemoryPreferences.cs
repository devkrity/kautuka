using System.Text.Json.Serialization;

using Microsoft.Data.Sqlite;

namespace Kautuka.Gateway.Infrastructure.Configuration;

internal sealed record HelperMemoryPreferences(
    [property: JsonRequired] bool UsePersonal,
    [property: JsonRequired] bool Share,
    [property: JsonRequired] bool Consume)
{
    internal static readonly HelperMemoryPreferences Default = new(true, false, false);

    internal string ETag => $"\"{(UsePersonal ? 1 : 0)}{(Share ? 1 : 0)}{(Consume ? 1 : 0)}\"";
}

// These are choices made by one user, even when the helper itself is shared by many users.
internal sealed class HelperMemoryPreferenceStore(KautukaDatabase database)
{
    internal HelperMemoryPreferences Get(string owner, string agent)
    {
        using var connection = new SqliteConnection(database.ConnectionString);
        connection.Open();
        return Read(connection, null, owner, agent);
    }

    private static HelperMemoryPreferences Read(SqliteConnection connection, SqliteTransaction? transaction,
        string owner, string agent)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            SELECT use_personal,share,consume FROM helper_memory_preferences
            WHERE owner_user_id=$owner AND agent_id=$agent
            """;
        cmd.Parameters.AddWithValue("$owner", owner);
        cmd.Parameters.AddWithValue("$agent", agent);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? new(reader.GetBoolean(0), reader.GetBoolean(1), reader.GetBoolean(2))
            : HelperMemoryPreferences.Default;
    }

    internal bool Save(string owner, string agent, HelperMemoryPreferences value, string? expected = null)
    {
        using var connection = new SqliteConnection(database.ConnectionString);
        connection.Open();
        using var tx = connection.BeginTransaction(deferred: false);
        if (expected is not null && Read(connection, tx, owner, agent).ETag != expected) return false;
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO helper_memory_preferences(owner_user_id,agent_id,use_personal,share,consume)
            SELECT u.user_id,a.id,$personal,$share,$consume FROM agents a JOIN runtime_users u ON u.user_id=$owner
            WHERE a.id=$agent AND (a.scope='system' OR a.owner_user_id=$owner)
            ON CONFLICT(owner_user_id,agent_id) DO UPDATE SET
                use_personal=excluded.use_personal,share=excluded.share,consume=excluded.consume
            """;
        cmd.Parameters.AddWithValue("$owner", owner);
        cmd.Parameters.AddWithValue("$agent", agent);
        cmd.Parameters.AddWithValue("$personal", value.UsePersonal);
        cmd.Parameters.AddWithValue("$share", value.Share);
        cmd.Parameters.AddWithValue("$consume", value.Consume);
        if (cmd.ExecuteNonQuery() != 1) return false;
        tx.Commit();
        return true;
    }

    // One policy snapshot per lookup. Revoking permission takes effect on the next
    // lookup even when the model is using a search tool created earlier.
    internal (bool UsePersonal, bool Consume, HashSet<string> Sources) ForRecall(string owner, string destination)
    {
        using var connection = new SqliteConnection(database.ConnectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT agent_id,use_personal,consume FROM helper_memory_preferences
            WHERE owner_user_id=$owner AND (agent_id=$target OR share=1)
            """;
        cmd.Parameters.AddWithValue("$owner", owner);
        cmd.Parameters.AddWithValue("$target", destination);
        var sources = new HashSet<string>(StringComparer.Ordinal);
        bool personal = HelperMemoryPreferences.Default.UsePersonal;
        bool consume = HelperMemoryPreferences.Default.Consume;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            string id = reader.GetString(0);
            if (id == destination)
            {
                personal = reader.GetBoolean(1);
                consume = reader.GetBoolean(2);
            }
            else sources.Add(id);
        }
        return (personal, consume, sources);
    }
}
