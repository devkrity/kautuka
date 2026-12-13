using System.Text.Json;

using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Hitl;
using Kautuka.Gateway.Domain.Sandbox;
using Kautuka.Gateway.Domain.Stores;

using Mediator;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Kautuka.IntegrationTests;

public sealed partial class NativeToolApprovalTests
{
    private sealed class StopWhenPaused(IRunStopCommandService stops) : INotificationHandler<HitlApprovalRequested>
    {
        public async ValueTask Handle(HitlApprovalRequested notification, CancellationToken cancellationToken)
        {
            await stops.RequestStopAsync(new RunStopCommand(notification.TargetId, notification.SessionId,
                notification.RunId!, notification.UserId!, "browser", "chat"), cancellationToken).ConfigureAwait(false);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopDuringApprovalNotificationPublishesOneTerminalOnResume(bool restart)
    {
        using var workspace = new ObservationDirectory();
        int invocations = 0;
        var tool = new ApprovalRequiredAIFunction(AIFunctionFactory.Create(() => ++invocations, "count"));
        await using var fixture = await PersonaSettingsEndpointsTests.PersonaApiFixture.CreateAsync(services =>
        {
            services.AddSingleton<IPlatformConfigurationProvider>(new FixedConfiguration());
            services.AddSingleton(new KautukaAiClientFactory([new FakeProvider(new ChatEntryClient(true, "unused"))], null!));
            services.AddSingleton<IAgentToolCatalog>(new Catalogue(tool));
            services.AddSingleton<IWorkspaceRuntimeTool>(new Workspace(workspace.Root));
            services.AddSingleton<IModelCapabilityService>(new Capabilities());
            services.AddSingleton<IAgentExecutionReadinessService>(new Ready());
            services.AddSingleton<INotificationHandler<HitlApprovalRequested>, StopWhenPaused>();
        });
        string token = await fixture.LoginAsBootstrapAdminAsync();
        using JsonDocument helper = await fixture.SendJsonAsync(HttpMethod.Put, "/api/settings/agents/helper", new { name = "Helper", modelId = "model" }, token);
        string owner = fixture.Services.GetRequiredService<GatewayState>().Users["admin"].Id;
        GatewaySession session = fixture.Services.GetRequiredService<IGatewaySessionStore>().CreateSession("agent", "helper", owner);
        var chat = fixture.Services.GetRequiredService<IChatGatewayService>();
        using JsonDocument request = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            target_id = "helper",
            session_id = session.Id,
            user_id = owner,
            message = "Please count",
            source = "chat",
        }));
        var events = new List<NaradPersistedEvent>();
        await foreach (var item in chat.StreamChatAsync(request.RootElement, cancellationToken: TestContext.Current.CancellationToken))
        {
            events.Add(item);
        }
        var pending = Assert.Single(fixture.Services.GetRequiredService<IGatewayApprovalStore>().ListPending(owner, false));
        IReadOnlyList<NaradPersistedEvent> History() =>
            fixture.Services.GetRequiredService<IRuntimeEventHistoryReader>().ReadRootHistory(pending.RunId!);
        Assert.Single(History(), item => item.EventType == NaradEventTypes.RunStopRequested);
        Assert.DoesNotContain(events, item => NaradEventTypes.IsRootRunTerminalEventType(item.EventType));
        if (restart)
        {
            await fixture.RestartAsync();
        }

        Assert.True(fixture.Services.GetRequiredService<IGatewayApprovalStore>().Resolve(pending.Id, false, "stopped", owner, "browser"));
        var response = new ToolApprovalResponseInfo(pending.Id, pending.ToolCallId, pending.ToolName, pending.ArgumentsJson,
            false, "stopped", RunId: pending.RunId, StopRun: true);
        chat = fixture.Services.GetRequiredService<IChatGatewayService>();
        await foreach (var item in chat.StreamChatWithApprovalAsync("agent", "helper", session.Id, response, owner, cancellationToken: TestContext.Current.CancellationToken))
        {
            events.Add(item);
        }
        Assert.Equal(0, invocations);
        Assert.Equal(NaradEventTypes.RunCancelled, Assert.Single(events, item => NaradEventTypes.IsRootRunTerminalEventType(item.EventType)).EventType);
        Assert.Equal(NaradEventTypes.RunCancelled, Assert.Single(History(), item => NaradEventTypes.IsRootRunTerminalEventType(item.EventType)).EventType);
        Assert.DoesNotContain(History(), item => item.EventType == NaradEventTypes.ViewOpened);
    }
}
