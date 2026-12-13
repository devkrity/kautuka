using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Assets;
using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Sandbox;
using Kautuka.Gateway.Domain.Stores;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Kautuka.IntegrationTests;

public sealed partial class NativeToolApprovalTests
{
    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public async Task ToolErrorAfterAFileReportsTheMixedOutcomeOnlyForConfirmedDelivery(bool deliverFile, bool resume, bool providerFails)
    {
        using var workspace = new ObservationDirectory();
        IReadOnlyList<ChatResponseUpdate> Call(string id, string name) =>
            [new ChatResponseUpdate { Contents = [new FunctionCallContent(id, name, new Dictionary<string, object?>())] }];
        var client = providerFails ? new ScriptedOllamaChatClient(Call("first", "create_file"))
            : new ScriptedOllamaChatClient(Call("first", "create_file"), Call("later", "extra_action"),
            [new ChatResponseUpdate { Contents = [new TextContent("Everything succeeded.")] }]);
        // A tool can claim delivery in its response without actually supplying an asset.
        var create = AIFunctionFactory.Create(() => new JsonObject
        {
            ["fileDelivered"] = true,
            ["artifacts"] = deliverFile ? new JsonArray(new JsonObject { ["fileName"] = "report.txt", ["text"] = "Saved content" }) : null,
        }, "create_file");
        var extra = AIFunctionFactory.Create(() => new JsonObject { ["isError"] = true }, "extra_action");
        await using var fixture = await PersonaSettingsEndpointsTests.PersonaApiFixture.CreateAsync(services =>
        {
            services.AddSingleton<IPlatformConfigurationProvider>(new FixedConfiguration());
            services.AddSingleton(new KautukaAiClientFactory([new FakeProvider(client)], null!));
            services.AddSingleton<IAgentToolCatalog>(new Catalogue(create, resume ? new ApprovalRequiredAIFunction(extra) : extra));
            services.AddSingleton<IWorkspaceRuntimeTool>(new Workspace(workspace.Root));
            services.AddSingleton<IModelCapabilityService>(new Capabilities());
            services.AddSingleton<IAgentExecutionReadinessService>(new Ready());
        });
        string token = await fixture.LoginAsBootstrapAdminAsync();
        using JsonDocument helper = await fixture.SendJsonAsync(HttpMethod.Put, "/api/settings/agents/helper",
            new { name = "Helper", modelId = "model" }, token);
        string owner = fixture.Services.GetRequiredService<GatewayState>().Users["admin"].Id;
        GatewaySession session = fixture.Services.GetRequiredService<IGatewaySessionStore>().CreateSession("agent", "helper", owner);
        using JsonDocument request = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            target_id = "helper",
            session_id = session.Id,
            user_id = owner,
            message = "Create the report",
            source = "chat",
        }));
        var events = new List<NaradPersistedEvent>();
        var chat = fixture.Services.GetRequiredService<IChatGatewayService>();
        await foreach (var item in chat.StreamChatAsync(request.RootElement, cancellationToken: TestContext.Current.CancellationToken))
            events.Add(item);

        if (resume)
        {
            await fixture.RestartAsync();
            var approvals = fixture.Services.GetRequiredService<IGatewayApprovalStore>();
            GatewayToolApprovalRequest pending = Assert.Single(approvals.ListPending(owner, false));
            Assert.True(approvals.Resolve(pending.Id, true, null, owner, "browser"));
            var approval = new ToolApprovalResponseInfo(pending.Id, pending.ToolCallId, pending.ToolName,
                pending.ArgumentsJson, true, null, RunId: pending.RunId);
            chat = fixture.Services.GetRequiredService<IChatGatewayService>();
            await foreach (var item in chat.StreamChatWithApprovalAsync("agent", "helper", session.Id, approval,
                owner, cancellationToken: TestContext.Current.CancellationToken))
                events.Add(item);
        }

        if (!providerFails)
        {
            Assert.Contains(events, item => item.EventType == NaradEventTypes.ToolCallFinished
                && NaradPersistedEventReader.String(item, "outcome") == "error");
        }
        NaradPersistedEvent terminal = Assert.Single(events, item => NaradEventTypes.IsRootRunTerminalEventType(item.EventType));
        Assert.Equal(deliverFile && !providerFails ? NaradEventTypes.RunFinished : NaradEventTypes.RunError, terminal.EventType);
        Assert.DoesNotContain(events, item => item.EventJson.Contains("Everything succeeded.", StringComparison.Ordinal));
        var assets = fixture.Services.GetRequiredService<IConversationAssetStore>().ListSessionAssets(session.Id, owner);
        if (deliverFile)
        {
            Assert.Equal("report.txt", Assert.Single(assets).FileName);
            if (providerFails)
                Assert.Contains("A file was delivered before this error", NaradPersistedEventReader.String(terminal, "message"), StringComparison.Ordinal);
            else
                Assert.Contains("tool action failed", NaradPersistedEventReader.String(terminal, "response"), StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(assets);
        }
    }
}
