using System.Globalization;

using Kautuka.Gateway.Domain.Observability;

using Microsoft.Data.Sqlite;

namespace Kautuka.Gateway.Hosting;

internal sealed class GatewayStartupMaintenance(
    KautukaDatabase database,
    IAgentDefinitionStore agents,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<GatewayStartupMaintenance> logger) : BackgroundService
{
    internal const string ContextMarker = "maintenance.session_context_v1";
    internal const string ProjectionMarker = "maintenance.parent_projections_v1";
    private readonly TimeSpan startupWait = TimeSpan.FromMilliseconds(ReadSetting(configuration, "StartupWaitMilliseconds", 1000, 0, int.MaxValue));
    private readonly TimeSpan retryDelay = TimeSpan.FromSeconds(ReadSetting(configuration, "RetryDelaySeconds", 30, 1, int.MaxValue / 1000));

    private static int ReadSetting(IConfiguration configuration, string key, int fallback, int min, int max)
        => int.TryParse(configuration[$"Kautuka:StartupMaintenance:{key}"], NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            && value >= min && value <= max ? value : fallback;

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await base.StartAsync(cancellationToken).ConfigureAwait(false);
        if (ExecuteTask is not { } completion) return;
        try
        {
            await completion.WaitAsync(startupWait, clock, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // The same hosted worker continues once the rest of Gateway starts.
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        bool contextComplete = false;
        bool projectionComplete = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            contextComplete = contextComplete || Run(ContextMarker,
                connection => MafSessionStore.TryBackfillContext(connection, logger, stoppingToken), stoppingToken);
            projectionComplete = projectionComplete || Run(ProjectionMarker,
                _ => agents.RepairNaradParentSessionProjections(logger, stoppingToken), stoppingToken);
            if (contextComplete && projectionComplete) return;

            await Task.Delay(retryDelay, clock, stoppingToken).ConfigureAwait(false);
        }
    }

    private bool Run(string key, Func<SqliteConnection, bool> repair, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return false;
        try
        {
            using var connection = new SqliteConnection(database.ConnectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandTimeout = 1;
            command.Parameters.AddWithValue("$key", key);
            command.CommandText = "SELECT 1 FROM system_settings WHERE key = $key";
            if (command.ExecuteScalar() is not null) return true;
            if (!repair(connection) || cancellationToken.IsCancellationRequested) return false;

            command.CommandText = """
                INSERT OR IGNORE INTO system_settings (key, value_json, updated_at)
                VALUES ($key, 'true', $updatedAt)
                """;
            command.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
            command.ExecuteNonQuery();
            return true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            GatewayFailureDiagnostics.Record(logger, "startup.maintenance", error, target: key);
            return false;
        }
    }
}
