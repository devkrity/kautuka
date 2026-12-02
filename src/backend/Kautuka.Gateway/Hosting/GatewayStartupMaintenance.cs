using Kautuka.Gateway.Domain.Observability;

using Microsoft.Data.Sqlite;

namespace Kautuka.Gateway.Hosting;

internal sealed class GatewayStartupMaintenance(
    KautukaDatabase database,
    IAgentDefinitionStore agents,
    ILogger<GatewayStartupMaintenance> logger) : BackgroundService
{
    internal const string ContextMarker = "maintenance.session_context_v1";
    internal const string ProjectionMarker = "maintenance.parent_projections_v1";
    internal static readonly TimeSpan StartupWait = TimeSpan.FromSeconds(1);

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await base.StartAsync(cancellationToken).ConfigureAwait(false);
        if (ExecuteTask is not { } completion) return;
        try
        {
            await completion.WaitAsync(StartupWait, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // The same hosted worker continues once the rest of Gateway starts.
        }
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Run(ContextMarker, connection => MafSessionStore.TryBackfillContext(connection, logger, stoppingToken), stoppingToken);
        Run(ProjectionMarker, _ => agents.RepairNaradParentSessionProjections(logger, stoppingToken), stoppingToken);
        return Task.CompletedTask;
    }

    private void Run(string key, Func<SqliteConnection, bool> repair, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return;
        try
        {
            using var connection = new SqliteConnection(database.ConnectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandTimeout = 1;
            command.Parameters.AddWithValue("$key", key);
            command.CommandText = "SELECT 1 FROM system_settings WHERE key = $key";
            if (command.ExecuteScalar() is not null || !repair(connection) || cancellationToken.IsCancellationRequested) return;

            command.CommandText = """
                INSERT OR IGNORE INTO system_settings (key, value_json, updated_at)
                VALUES ($key, 'true', $updatedAt)
                """;
            command.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
            command.ExecuteNonQuery();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            GatewayFailureDiagnostics.Record(logger, "startup.maintenance", error, target: key);
        }
    }
}
