using Kautuka.Gateway.Domain.Autopilot;
using Kautuka.Gateway.Domain.Stores;

using Microsoft.Extensions.DependencyInjection;

namespace Kautuka.IntegrationTests;

[Collection(ProcessEnvironmentTestGroup.Name)]
public sealed class ScheduleZoneRecoveryTests
{
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task RestoredZoneSupportResumesNormalTimetableWithoutEditing(bool oldDueTimeWasCleared, bool recoverAtStartup)
    {
        var launch = new RecordingLaunch();
        await using var fixture = await PersonaSettingsEndpointsTests.PersonaApiFixture.CreateAsync(services => services.AddSingleton<IAutopilotRunLaunchService>(launch));
        await fixture.LoginAsBootstrapAdminAsync();
        string owner = fixture.Services.GetRequiredService<GatewayState>().Users["admin"].Id;
        var store = fixture.Services.GetRequiredService<IGatewayAutopilotStore>();
        var clock = new FixedClock();
        var schedule = new GatewayAutopilotSchedule("restore-zone", owner, "agent", "helper", "0 9 * * *", "UTC", "on", false,
            "", [], false, false, "never", null, "skip_silently", false, clock.Now.ToString("O"), clock.Now.ToString("O"),
            oldDueTimeWasCleared ? null : (recoverAtStartup ? clock.Now.AddHours(-1) : clock.Now.AddMinutes(45)).ToString("O"), null, null, null);
        store.CreateSchedule(schedule);
        // This existing warning represents unavailable zone support that has since
        // returned. The stored schedule itself is never edited during recovery.
        store.SetScheduleZoneWarning(schedule, true, clock.Now);
        var scheduler = ActivatorUtilities.CreateInstance<AutopilotSchedulerService>(fixture.Services, clock);
        if (recoverAtStartup) scheduler.CheckScheduleTimeZones();
        DateTimeOffset next = DateTimeOffset.Parse(store.GetSchedule(schedule.Id)!.NextDueAt!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero), next);
        if (recoverAtStartup) Assert.Empty(store.ListNotifications(owner, 100, 0, false));
        await scheduler.RunCycleOnceAsync(TestContext.Current.CancellationToken);
        Assert.Empty(launch.Runs);
        clock.Now = next;
        await scheduler.RunCycleOnceAsync(TestContext.Current.CancellationToken);
        GatewayScheduledRun run = Assert.Single(launch.Runs);
        Assert.Empty(store.ListNotifications(owner, 100, 0, false));
        Assert.Equal(schedule.Id, run.ScheduleId);
        Assert.Equal(next.ToString("O"), run.ScheduledFor);
    }

    private sealed class FixedClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 30, 8, 15, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class RecordingLaunch : IAutopilotRunLaunchService
    {
        public List<GatewayScheduledRun> Runs { get; } = [];
        public Task LaunchAsync(GatewayAutopilotSchedule schedule, GatewayScheduledRun run, CancellationToken cancellationToken) { Runs.Add(run); return Task.CompletedTask; }
        public Task<bool> RemindPendingAsync(GatewayAutopilotSchedule schedule, GatewayScheduledRun run, CancellationToken cancellationToken) => Task.FromResult(false);
        public IReadOnlyList<GatewayToolApprovalRequest> ListPendingForRun(GatewayScheduledRun run) => [];
    }
}
