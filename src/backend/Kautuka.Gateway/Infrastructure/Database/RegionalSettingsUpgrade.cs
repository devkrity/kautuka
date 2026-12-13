using Microsoft.Data.Sqlite;

namespace Kautuka.Gateway.Infrastructure.Database;

internal static class RegionalSettingsUpgrade
{
    // The setting keys and schema stay the same. Unknown values remain visible for repair.
    internal static void Apply(SqliteConnection connection)
    {
        using SqliteTransaction transaction = connection.BeginTransaction();
        Normalize("system.locale", value => RegionalSettings.Culture(value)?.Name);
        Normalize("system.time_zone", value => RegionalSettings.Zone(value)?.Id);
        transaction.Commit();

        void Normalize(string key, Func<string, string?> canonicalize)
        {
            using var read = connection.CreateCommand();
            read.Transaction = transaction;
            read.CommandText = "SELECT value_json FROM system_settings WHERE key = $key";
            read.Parameters.AddWithValue("$key", key);
            if (read.ExecuteScalar() is not string original || canonicalize(original) is not string canonical || original == canonical) return;
            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = "UPDATE system_settings SET value_json = $value WHERE key = $key";
            update.Parameters.AddWithValue("$key", key);
            update.Parameters.AddWithValue("$value", canonical);
            update.ExecuteNonQuery();
        }
    }
}
