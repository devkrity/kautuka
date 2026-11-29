using Kautuka.Gateway.Domain.Autopilot;
using Kautuka.Gateway.Domain.Stores;

using Microsoft.Extensions.Configuration;

namespace Kautuka.IntegrationTests;

public sealed class GatewayAutopilotStoreTests
{
    [Fact]
    public void LatestNonTerminalRunIsNotHiddenByNewerSkippedOccurrence()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        var store = new GatewayAutopilotStore(CreateDatabase(temp.SqlitePath));
        DateTimeOffset now = DateTimeOffset.UtcNow;

        store.InsertRun(CreateRun("pending-run", AutopilotRunStatuses.AwaitingPreRunApproval, now));
        store.InsertRun(CreateRun("skipped-run", AutopilotRunStatuses.Skipped, now.AddSeconds(1)));

        GatewayScheduledRun? blocker = store.GetLatestNonTerminalRunBySchedule("schedule-1");
        Assert.Equal("pending-run", blocker?.Id);

        bool inserted = store.TryInsertRunUnlessNonTerminal(
            CreateRun("next-run", AutopilotRunStatuses.Scheduled, now.AddSeconds(2)),
            out GatewayScheduledRun? concurrentBlocker);

        Assert.False(inserted);
        Assert.Equal("pending-run", concurrentBlocker?.Id);
    }

    [Fact]
    public void SetRunSkipReasonPersistsOnTheSqliteRun()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        var store = new GatewayAutopilotStore(CreateDatabase(temp.SqlitePath));
        GatewayScheduledRun run = CreateRun("scheduled-run", AutopilotRunStatuses.Scheduled, DateTimeOffset.UtcNow);
        store.InsertRun(run);

        Assert.True(store.SetRunSkipReason(run.Id, "overlap_skipped", DateTimeOffset.UtcNow));

        Assert.Equal("overlap_skipped", store.GetRunById(run.Id)?.SkipReason);
    }

    [Fact]
    public void InvalidZoneWarningSurvivesRestartAndIsOncePerUnresolvedEpisode()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        KautukaDatabase database = CreateDatabase(temp.SqlitePath);
        var store = new GatewayAutopilotStore(database);
        var schedule = new GatewayAutopilotSchedule("schedule-zone", "owner", "agent", "a", "0 9 * * *", "bad-zone", "on", false,
            "", [], false, false, "never", null, "skip_silently", false, "", "", null, null, null, null);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        store.CreateSchedule(schedule);
        store.SetScheduleZoneWarning(schedule, true, now);
        store = new GatewayAutopilotStore(CreateDatabase(temp.SqlitePath));
        store.SetScheduleZoneWarning(schedule, true, now.AddMinutes(1));
        GatewayAutopilotNotification warning = Assert.Single(store.ListNotifications("owner", 100, 0, false));
        Assert.Equal("", warning.ScheduledRunId);
        Assert.Contains("time zone is unrecognised", warning.PayloadJson!, StringComparison.Ordinal);
        Assert.Empty(store.ListNotifications("another-owner", 100, 0, false));
        Assert.True(store.MarkNotificationRead("owner", warning.Id, now));
        store.SetScheduleZoneWarning(schedule, true, now.AddMinutes(2));
        Assert.Single(store.ListNotifications("owner", 100, 0, false));
        store.SetScheduleZoneWarning(schedule with { TimeZoneId = "UTC" }, false, now.AddMinutes(3));
        Assert.Empty(store.ListNotifications("owner", 100, 0, true));
        store.SetScheduleZoneWarning(schedule, true, now.AddMinutes(4));
        Assert.Single(store.ListNotifications("owner", 100, 0, false));
        Assert.Empty(store.ListRuns("owner", null, 100, 0));
    }

    [Fact]
    public async Task InvalidZoneTerminalizesAnAlreadyCreatedRun()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        var store = new GatewayAutopilotStore(CreateDatabase(temp.SqlitePath));
        var schedule = new GatewayAutopilotSchedule("schedule-zone", "owner", "agent", "a", "0 9 * * *", "bad-zone", "on", false,
            "", [], false, false, "never", null, "skip_silently", false, "", "", null, null, null, null);
        GatewayScheduledRun run = CreateRun("blocked", AutopilotRunStatuses.Scheduled, DateTimeOffset.UtcNow) with { ScheduleId = schedule.Id, OwnerUserId = "owner" };
        store.CreateSchedule(schedule);
        store.InsertRun(run);
        var launcher = new AutopilotRunLaunchService(store, null!, null!, null!, Microsoft.Extensions.Logging.Abstractions.NullLogger<AutopilotRunLaunchService>.Instance, null!);
        await launcher.LaunchAsync(schedule, run, TestContext.Current.CancellationToken);
        GatewayScheduledRun failed = store.GetRunById(run.Id)!;
        Assert.Equal(AutopilotRunStatuses.Failed, failed.Status);
        Assert.NotNull(failed.EndedAt);
        Assert.Contains("time zone", failed.Error!, StringComparison.Ordinal);
        GatewayAutopilotNotification warning = Assert.Single(store.ListNotifications("owner", 100, 0, false));
        Assert.Equal("invalid_time_zone", warning.Status);
        Assert.Contains("schedule_problem", warning.PayloadJson!, StringComparison.Ordinal);
        Assert.Contains("schedule-zone", warning.PayloadJson!, StringComparison.Ordinal);
        store.SetScheduleZoneWarning(schedule with { TimeZoneId = "UTC" }, false, DateTimeOffset.UtcNow);
        Assert.Empty(store.ListNotifications("owner", 100, 0, false));
    }

    [Fact]
    public void DeletingScheduleClearsItsWarningAndOrphansNeverReachInbox()
    {
        using var temp = new TemporaryGatewayStateDirectory();
        KautukaDatabase database = CreateDatabase(temp.SqlitePath);
        var store = new GatewayAutopilotStore(database);
        var schedule = new GatewayAutopilotSchedule("schedule-internal-15", "owner", "agent", "helper-internal-27", "0 9 * * *", "bad-zone", "on", false,
            "", [], false, false, "never", null, "skip_silently", false, "", "", null, null, null, null);
        store.CreateSchedule(schedule);
        store.SetScheduleZoneWarning(schedule, true, DateTimeOffset.UtcNow);
        GatewayAutopilotNotification warning = Assert.Single(store.ListNotifications("owner", 100, 0, false));
        string message = System.Text.Json.Nodes.JsonNode.Parse(warning.PayloadJson!)!["message"]!.GetValue<string>();
        Assert.DoesNotContain(schedule.Id, message, StringComparison.Ordinal);
        Assert.DoesNotContain(schedule.TargetId, message, StringComparison.Ordinal);
        Assert.DoesNotContain(schedule.CronExpression, message, StringComparison.Ordinal);
        Assert.False(store.DeleteSchedule(schedule.Id, "someone-else"));
        Assert.Single(store.ListNotifications("owner", 100, 0, false));
        Assert.True(store.DeleteSchedule(schedule.Id, "owner"));
        Assert.Empty(store.ListNotifications("owner", 100, 0, false));
        // Also exclude orphan warnings left by an older version or a concurrent stale response.
        store.CreateSchedule(schedule);
        store.SetScheduleZoneWarning(schedule, true, DateTimeOffset.UtcNow);
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection(database.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM autopilot_schedules";
        command.ExecuteNonQuery();
        Assert.Empty(store.ListNotifications("owner", 100, 0, false));
    }

    private static GatewayScheduledRun CreateRun(string id, string status, DateTimeOffset createdAt) =>
        new(
            Id: id,
            ScheduleId: "schedule-1",
            OwnerUserId: "user-1",
            TargetType: "agent",
            TargetId: "agent-1",
            Status: status,
            TriggerType: "cron",
            ScheduledFor: createdAt.ToString("O"),
            SessionId: null,
            RuntimeRunId: null,
            PreRunApprovalRequestId: status == AutopilotRunStatuses.AwaitingPreRunApproval ? "approval-1" : null,
            InputJson: "{}",
            OutputJson: null,
            Error: null,
            StateCategory: AutopilotRunStatuses.GetStateCategory(status),
            SkipReason: status == AutopilotRunStatuses.Skipped ? "blocked_by_non_terminal_run" : null,
            BlockingRunId: status == AutopilotRunStatuses.Skipped ? "pending-run" : null,
            BlockingRunStatusSnapshot: status == AutopilotRunStatuses.Skipped ? AutopilotRunStatuses.AwaitingPreRunApproval : null,
            BlockingRunStateCategory: status == AutopilotRunStatuses.Skipped ? AutopilotRunStateCategories.PendingApproval : null,
            BlockedAt: status == AutopilotRunStatuses.Skipped ? createdAt.ToString("O") : null,
            CreatedAt: createdAt.ToString("O"),
            UpdatedAt: createdAt.ToString("O"),
            StartedAt: null,
            EndedAt: AutopilotRunStatuses.IsTerminal(status) ? createdAt.ToString("O") : null);

    private static KautukaDatabase CreateDatabase(string sqlitePath)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Kautuka:ContainerStateRoot"] = Path.GetDirectoryName(sqlitePath)
                    ?? throw new InvalidOperationException("Expected sqlite path to include a parent directory."),
            })
            .Build();

        var database = new KautukaDatabase(configuration);
        database.EnsureReady();
        return database;
    }

    private sealed class TemporaryGatewayStateDirectory : IDisposable
    {
        public TemporaryGatewayStateDirectory()
        {
            RootPath = Path.Combine(Path.GetTempPath(), $"kautuka-autopilot-store-{Guid.NewGuid():N}");
            Directory.CreateDirectory(RootPath);
        }

        public string RootPath { get; }

        public string SqlitePath => Path.Combine(RootPath, "kautuka.db");

        public void Dispose()
        {
            SqliteTestPoolCleanup.ClearPoolsUnderDirectory(RootPath);
            if (Directory.Exists(RootPath))
            {
                Directory.Delete(RootPath, recursive: true);
            }
        }
    }
}
