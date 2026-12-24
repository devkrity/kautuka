using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Sandbox;
using Kautuka.Gateway.Domain.Stores;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Kautuka.IntegrationTests;

public sealed partial class NativeToolApprovalTests
{
    [Fact]
    public async Task MultipleRepliesKeepTheirJournalTurnIdsAndOrderAcrossGatewayRestart()
    {
        AIFunction tool = AIFunctionFactory.Create((string value) => value, "echo_marker");
        await using var fixture = await PersonaSettingsEndpointsTests.PersonaApiFixture.CreateAsync(services =>
        {
            services.AddSingleton<IPlatformConfigurationProvider>(new FixedConfiguration());
            services.AddSingleton(new KautukaAiClientFactory([new FakeProvider(new TelemetryReplyClient())], null!));
            services.AddSingleton<IAgentToolCatalog>(new Catalogue(tool));
            services.AddSingleton<IWorkspaceRuntimeTool>(new Workspace());
            services.AddSingleton<IModelCapabilityService>(new Capabilities());
            services.AddSingleton<IAgentExecutionReadinessService>(new Ready());
        });

        string token = await fixture.LoginAsBootstrapAdminAsync();
        using JsonDocument helper = await fixture.SendJsonAsync(HttpMethod.Put, "/api/settings/agents/helper",
            new { name = "Helper", modelId = "model" }, token);
        string owner = fixture.Services.GetRequiredService<GatewayState>().Users["admin"].Id;
        GatewaySession session = fixture.Services.GetRequiredService<IGatewaySessionStore>().CreateSession("agent", "helper", owner);

        string firstRun = await ReplyAsync("first");
        string secondRun = await ReplyAsync("second");
        NaradPersistedEvent[] before = SavedTurns();
        Assert.Equal([$"agent-turn:{firstRun}:1", $"agent-turn:{firstRun}:2",
                      $"agent-turn:{secondRun}:1", $"agent-turn:{secondRun}:2"], before.Select(ProgressId));

        await AssertSavedCallsAsync("call-first", "call-second");
        await fixture.RestartAsync();
        Assert.Equal(before, SavedTurns());
        string thirdRun = await ReplyAsync("third");
        NaradPersistedEvent[] after = SavedTurns();
        Assert.Equal(before, after[..before.Length]);
        Assert.Equal([$"agent-turn:{thirdRun}:1", $"agent-turn:{thirdRun}:2"], after[before.Length..].Select(ProgressId));

        await AssertSavedCallsAsync("call-first", "call-second", "call-third");

        async Task AssertSavedCallsAsync(params string[] expected)
        {
            var saved = await fixture.Services.GetRequiredService<MafSessionStore>()
                .LoadAsync(session.Id, TestContext.Current.CancellationToken);
            Assert.NotNull(saved);
            Assert.True(MafSessionStore.TryGetHistory(saved.Value, out var messages));
            var contents = messages.EnumerateArray().SelectMany(message => message.GetProperty("contents").EnumerateArray())
                .Where(content => content.TryGetProperty("callId", out _)).ToArray();
            Assert.Equal(expected, contents.Where(content => content.TryGetProperty("name", out _))
                .Select(content => content.GetProperty("callId").GetString()));
            Assert.Equal(expected, contents.Where(content => content.TryGetProperty("result", out _))
                .Select(content => content.GetProperty("callId").GetString()));
        }

        async Task<string> ReplyAsync(string marker)
        {
            var chat = fixture.Services.GetRequiredService<IChatGatewayService>();
            using JsonDocument request = JsonDocument.Parse(new JsonObject
            {
                ["target_id"] = "helper",
                ["session_id"] = session.Id,
                ["user_id"] = owner,
                ["message"] = "prompt-" + marker,
                ["source"] = "chat",
            }.ToJsonString());
            var events = new List<NaradPersistedEvent>();
            await foreach (NaradPersistedEvent item in chat.StreamChatAsync(request.RootElement, cancellationToken: TestContext.Current.CancellationToken))
            {
                events.Add(item);
            }

            Assert.DoesNotContain(events, item => item.EventType == NaradEventTypes.RunError);
            Assert.Contains(events, item => item.EventType == NaradEventTypes.MessageTextDelta
                && item.EventJson.Contains("reply-" + marker, StringComparison.Ordinal));
            return Assert.Single(events, item => item.EventType == NaradEventTypes.RunStarted).RunId!;
        }

        NaradPersistedEvent[] SavedTurns() => [.. fixture.Services.GetRequiredService<IRuntimeEventHistoryReader>()
            .ReadSessionHistory("helper", session.Id)
            .Where(item => item.EventType == NaradEventTypes.ProgressRecorded
                && NaradPersistedEventReader.ParseBody(item).GetProperty("status").GetString() == "active")];

        static string? ProgressId(NaradPersistedEvent item)
            => NaradPersistedEventReader.ParseBody(item).GetProperty("progressId").GetString();
    }
}
