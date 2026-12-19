using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kautuka.IntegrationTests;

public sealed partial class WorkflowEndpointTests
{
    private const string ScheduleRoute = "/api/autopilot/schedules";

    private static JsonObject MobileSchedule(string id) => new()
    {
        ["targetType"] = "workflow",
        ["targetId"] = id,
        ["expectedRevision"] = 1,
        ["cronExpression"] = "5 8 * * 1-5",
        ["mode"] = "needs_approval",
        ["schedulePromptContext"] = """{"title":"Private briefing"}""",
        ["workspaceFilePaths"] = new JsonArray(),
        ["notifyUiInbox"] = true,
        ["notifyChannels"] = false,
        ["preRunApprovalExpiryPolicy"] = "next_occurrence",
        ["overlapPolicy"] = "skip_and_notify",
    };

    [Fact]
    public async Task MobileWorkflowCreatesReviewedTaskAndReturnsOnlyRunSummary()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var fixture = await WorkflowApiFixture.CreateAsync(new WorkflowTestChatGateway());
        string token = await fixture.LoginAsBootstrapAdminAsync();
        using var mobile = fixture.MobileClient();
        var working = new { type = "object", properties = new { result = new { type = "string" } } };
        var task = new
        {
            name = "Daily briefing",
            governed = true,
            inputSchema = new { type = "object", properties = new { } },
            workingSchema = working,
            outputSchema = working,
            nodes = new[]
            {
                new
                {
                    nodeId = "prepare", agentId = "agent-a", promptTemplate = "Prepare a daily briefing",
                    outputKind = "schema", outputSchema = new { type = "object", working.properties, required = new[] { "result" } },
                    maps = new[] { new { from = "/result", to = "/result" } },
                    sideEffects = "none", memoryWrites = false, requiresReview = true, maxRetries = 0,
                },
            },
        };
        using var created = await mobile.PostAsJsonAsync("/api/workflows", task, ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var definition = JsonDocument.Parse(await created.Content.ReadAsStringAsync(ct));
        string id = definition.RootElement.GetProperty("id").GetString()!;
        string path = $"/api/workflows/{id}/instances";
        using var stale = await mobile.PostAsJsonAsync(path, new { input = new { }, expectedRevision = 2 }, ct);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var attached = await mobile.PostAsJsonAsync(path, new { input = new { }, expectedRevision = 1, files = new[] { "private.txt" } }, ct);
        Assert.Equal(HttpStatusCode.Forbidden, attached.StatusCode);
        using var stranger = fixture.MobileClient(otherOwner: true);
        using var denied = await stranger.PostAsJsonAsync(path, new { input = new { }, expectedRevision = 1 }, ct);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var accepted = await mobile.PostAsJsonAsync(path, new { input = new { }, expectedRevision = 1, files = Array.Empty<string>() }, ct);
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        using var runs = JsonDocument.Parse(await mobile.GetStringAsync(new Uri("/api/workflows/instances?limit=50", UriKind.Relative), ct));
        var run = Assert.Single(runs.RootElement.EnumerateArray());
        Assert.Equal(id, run.GetProperty("workflowId").GetString());
        Assert.True(run.TryGetProperty("status", out _));
        Assert.False(run.TryGetProperty("envelope", out _));
        Assert.False(run.TryGetProperty("snapshot", out _));
        using var browser = await fixture.SendJsonAsync(HttpMethod.Get, "/api/workflows/instances", null, token);
        Assert.True(browser.RootElement[0].TryGetProperty("envelope", out _));
        Assert.True(browser.RootElement[0].TryGetProperty("snapshot", out _));
    }

    [Fact]
    public async Task BrowserCanSaveAndStartOrdinaryWorkflowWithoutEnablingItsExecutionOnPhone()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var fixture = await WorkflowApiFixture.CreateAsync(new WorkflowTestChatGateway());
        string token = await fixture.LoginAsBootstrapAdminAsync();
        using var mobile = fixture.MobileClient();
        object task = SampleDefinition("Browser task");
        using var blocked = await mobile.PostAsJsonAsync("/api/workflows", task, ct);
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        foreach (var change in new JsonObject[]
        {
            new() { ["requiresReview"] = false },
            new() { ["memoryWrites"] = true },
            new() { ["maxRetries"] = 1 },
        })
        {
            var candidate = JsonSerializer.SerializeToNode(SampleDefinition("Changed", governed: true, requiresReview: true))!;
            foreach (var field in change) candidate["nodes"]![0]![field.Key] = field.Value?.DeepClone();
            using var refused = await mobile.PostAsJsonAsync("/api/workflows", candidate, ct);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }
        using var saved = await fixture.SendJsonAsync(HttpMethod.Post, "/api/workflows", task, token);
        string id = saved.RootElement.GetProperty("id").GetString()!;
        string path = $"/api/workflows/{id}/instances";
        var input = new { title = "Browser test" };
        using var denied = await mobile.PostAsJsonAsync(path, new { input, expectedRevision = 1 }, ct);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var schedule = await mobile.PostAsJsonAsync(ScheduleRoute, MobileSchedule(id), ct);
        Assert.Equal(HttpStatusCode.Forbidden, schedule.StatusCode);
        using var browser = await fixture.SendJsonAsync(HttpMethod.Post, path, new { input, files = Array.Empty<string>() }, token);
        Assert.Equal(id, browser.RootElement.GetProperty("workflowId").GetString());
    }

    [Fact]
    public async Task MobileSchedulesRequireAnOwnedReviewedWorkflowAndPreRunApproval()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var fixture = await WorkflowApiFixture.CreateAsync(new WorkflowTestChatGateway());
        string token = await fixture.LoginAsBootstrapAdminAsync();
        using var mobile = fixture.MobileClient();
        using var definition = await fixture.SendJsonAsync(HttpMethod.Post, "/api/workflows",
            SampleDefinition("Reviewed", governed: true, requiresReview: true), token);
        string id = definition.RootElement.GetProperty("id").GetString()!;
        using var stranger = fixture.MobileClient(otherOwner: true);
        using var crossAccount = await stranger.PostAsJsonAsync(ScheduleRoute, MobileSchedule(id), ct);
        Assert.Equal(HttpStatusCode.Forbidden, crossAccount.StatusCode);
        foreach (var change in new JsonObject[]
        {
            new() { ["mode"] = "on" },
            new() { ["targetType"] = "agent", ["targetId"] = "agent-a" },
            new() { ["workspaceFilePaths"] = new JsonArray("private.txt") },
            new() { ["notifyChannels"] = true },
            new() { ["notifyUiInbox"] = false },
            new() { ["cronExpression"] = "* * * * *" },
            new() { ["preRunApprovalExpiryPolicy"] = "never" },
            new() { ["overlapPolicy"] = "skip_silently" },
        })
        {
            var payload = MobileSchedule(id);
            foreach (var pair in change) payload[pair.Key] = pair.Value?.DeepClone();
            using var result = await mobile.PostAsJsonAsync(ScheduleRoute, payload, ct);
            Assert.Equal(HttpStatusCode.Forbidden, result.StatusCode);
        }
        var missingRevision = MobileSchedule(id);
        missingRevision.Remove("expectedRevision");
        using var stale = await mobile.PostAsJsonAsync(ScheduleRoute, missingRevision, ct);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var accepted = await mobile.PostAsJsonAsync(ScheduleRoute, MobileSchedule(id), ct);
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        using var saved = JsonDocument.Parse(await accepted.Content.ReadAsStringAsync(ct));
        Assert.True(saved.RootElement.GetProperty("requiresPreRunApproval").GetBoolean());

        missingRevision["targetType"] = "agent";
        missingRevision["targetId"] = "agent-a";
        missingRevision["mode"] = "on";
        missingRevision["schedulePromptContext"] = "Browser instructions";
        using var browser = await fixture.SendJsonAsync(HttpMethod.Post, ScheduleRoute, missingRevision, token);
        Assert.False(browser.RootElement.GetProperty("requiresPreRunApproval").GetBoolean());
        using var plans = JsonDocument.Parse(await mobile.GetStringAsync(new Uri(ScheduleRoute, UriKind.Relative), ct));
        var plan = Assert.Single(plans.RootElement.EnumerateArray());
        Assert.Equal(id, plan.GetProperty("targetId").GetString());
        Assert.False(plan.TryGetProperty("schedulePromptContext", out _));
        Assert.False(plan.TryGetProperty("workspaceFilePaths", out _));
        using var all = await fixture.SendJsonAsync(HttpMethod.Get, ScheduleRoute, null, token);
        Assert.Equal(2, all.RootElement.GetArrayLength());
        Assert.True(all.RootElement[0].TryGetProperty("schedulePromptContext", out _));
    }
}
