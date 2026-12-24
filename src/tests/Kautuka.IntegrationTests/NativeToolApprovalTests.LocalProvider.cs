using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Sandbox;
using Kautuka.Gateway.Domain.Stores;
using Kautuka.Gateway.Infrastructure.Agents.AgentTools;
using Kautuka.NetworkAccess.Client;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kautuka.IntegrationTests;

public sealed partial class NativeToolApprovalTests
{
    private sealed class LocalOllamaOnly : INetworkAccessChecker
    {
        public Task<NetworkAccessCheckResult> CheckAsync(OutboundTarget target, CancellationToken cancellationToken = default)
            => Task.FromResult(target is { Host: "localhost", Port: 11434, Scheme: "http" }
                ? NetworkAccessCheckResult.CreateAllowed("loopback integration test")
                : NetworkAccessCheckResult.CreateDenied("unexpected destination"));
    }

    private sealed class DelegationConfiguration : IPlatformConfigurationProvider
    {
        public string? Owner { get; set; }

        public PlatformConfiguration GetCurrent()
        {
            var config = new FixedConfiguration("gemma4:12b").GetCurrent();
            config.Agents.Clear();
            config.Agents.Add(new AgentDefinition
            {
                Id = "helper",
                Name = "Helper",
                ModelId = "model",
                OwnerUserId = Owner,
                ApprovalPolicy = new ApprovalPolicy { AgentToolIds = ["roller"] },
            });
            config.Agents.Add(new AgentDefinition
            {
                Id = "roller",
                Name = "Roller",
                ModelId = "model",
                OwnerUserId = Owner,
                SystemPrompt = "Your synthetic test marker is INDIGO-528. When asked, reply with only the marker.",
                ToolExposure = new AgentToolExposureDefinition { ExposedAsTool = true, InvocationTimeoutSeconds = 120 },
            });
            return config;
        }
    }

    [Fact(Explicit = true)]
    public async Task LocalProviderDelegatesToExposedAgent()
    {
        var configuration = new DelegationConfiguration();
        await using var fixture = await PersonaSettingsEndpointsTests.PersonaApiFixture.CreateAsync(services =>
        {
            services.AddSingleton<IPlatformConfigurationProvider>(configuration);
            services.AddSingleton(new KautukaAiClientFactory([new OllamaAiClientProvider(checker: new LocalOllamaOnly())], null!));
            services.RemoveAll<IAgentToolProvider>();
            services.AddSingleton<IAgentToolProvider, AgentAsToolProvider>();
            services.AddSingleton<IWorkspaceRuntimeTool>(new Workspace());
            services.AddSingleton<IModelCapabilityService>(new Capabilities());
            services.AddSingleton<IAgentExecutionReadinessService>(new Ready());
        });
        string token = await fixture.LoginAsBootstrapAdminAsync();
        string owner = configuration.Owner = fixture.Services.GetRequiredService<GatewayState>().Users["admin"].Id;
        foreach (string id in new[] { "roller", "helper" })
        {
            using var agent = await fixture.SendJsonAsync(HttpMethod.Put, "/api/settings/agents/" + id,
                new { name = id, modelId = "model" }, token);
        }
        var sessions = fixture.Services.GetRequiredService<IGatewaySessionStore>();
        GatewaySession session = sessions.CreateSession("agent", "helper", owner);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        var timer = Stopwatch.StartNew();
        using var request = JsonDocument.Parse(new JsonObject
        {
            ["target_id"] = "helper",
            ["session_id"] = session.Id,
            ["user_id"] = owner,
            ["message"] = "Call invoke_agent_roller once to ask for its test marker. Reply with just the marker it returns.",
            ["source"] = "chat",
        }.ToJsonString());
        var chat = fixture.Services.GetRequiredService<IChatGatewayService>();
        var events = new List<NaradPersistedEvent>();
        await foreach (var item in chat.StreamChatAsync(request.RootElement, cancellationToken: timeout.Token))
            events.Add(item);
        var history = fixture.Services.GetRequiredService<IRuntimeEventHistoryReader>();
        var store = fixture.Services.GetRequiredService<IAgentDefinitionStore>();
        string authority = store.GetStorageLocatorKey("helper");
        var parent = store.ListNaradSessionHistory(authority, session.Id);
        var children = sessions.ListSessions("agent", "roller", owner, includeArchived: true);
        TestContext.Current.TestOutputHelper!.WriteLine(
            $"elapsedMs={timer.ElapsedMilliseconds} streamed={events.Count} parent={parent.Count} children={children.Count}");
        Assert.DoesNotContain(events, item => item.EventType == NaradEventTypes.RunError);
        // The root agent owns both journals so projections commit atomically.
        var childId = Assert.Single(children).Id;
        var child = store.ListNaradSessionHistory(authority, childId);
        var authoritative = history.ReadSessionHistory("helper", session.Id);
        TestContext.Current.TestOutputHelper!.WriteLine(
            $"child={child.Count} root={authoritative.Count} sourceChild={authoritative.Count(item => item.SessionId == childId)}");
        var childEnd = Assert.Single(child, item => item.EventType == NaradEventTypes.RunFinished);
        var rootEnd = Assert.Single(parent, item => item.EventType == NaradEventTypes.RunFinished && item.RunId is not null && item.RunId == item.RootRunId);
        Assert.NotNull(rootEnd.RunId);
        Assert.NotNull(childEnd.RunId);
        Assert.NotEqual(rootEnd.RunId, childEnd.RunId);
        Assert.Equal(rootEnd.RunId, childEnd.RootRunId);
        var projected = Assert.Single(parent, item => item.EventType == NaradEventTypes.RunFinished && item.RunId is null);
        Assert.Null(projected.RootRunId);
        Assert.Equal("aaatproj:" + childEnd.EventId, projected.EventId);
        Assert.Equal(childEnd.RunId, NaradPersistedEventReader.String(projected, "runId"));
        Assert.Equal(rootEnd.RunId, NaradPersistedEventReader.String(projected, "rootRunId"));
        Assert.Equal(child.Select(item => item.EventId), authoritative.Where(item => item.SessionId == childId).Select(item => item.EventId));
        Assert.True(projected.SessionSequence < rootEnd.SessionSequence);
        foreach (var (journal, terminal) in new[] { (parent, rootEnd), (child, childEnd) })
        {
            Assert.DoesNotContain(journal, item => item.EventType is NaradEventTypes.RunError or NaradEventTypes.RunCancelled);
            var deltas = journal.Where(item => item.EventType == NaradEventTypes.MessageTextDelta && item.RunId == terminal.RunId);
            Assert.Contains("INDIGO-528", string.Concat(deltas.Select(item =>
                NaradPersistedEventReader.String(item, "delta"))), StringComparison.Ordinal);
        }
    }

    // Explicit only. A disposable Gateway with no channel registrations, real loopback Ollama,
    // and a deterministic read-only tool. No user vault or production workspace is opened.
    [Theory(Explicit = true)]
    [InlineData("gemma4:12b", true)]
    [InlineData("medgemma2:latest", false)]
    public async Task LocalProviderPersistsStreamAndTerminal(string model, bool useTool)
    {
        int calls = 0;
        string ReadMarker()
        {
            Interlocked.Increment(ref calls);
            return "VIOLET-417";
        }
        AIFunction tool = AIFunctionFactory.Create(ReadMarker, "read_marker", "Read the synthetic marker.");
        await using var fixture = await PersonaSettingsEndpointsTests.PersonaApiFixture.CreateAsync(services =>
        {
            services.AddSingleton<IPlatformConfigurationProvider>(new FixedConfiguration(model));
            services.AddSingleton(new KautukaAiClientFactory([new OllamaAiClientProvider(checker: new LocalOllamaOnly())], null!));
            services.AddSingleton<IAgentToolCatalog>(useTool ? new Catalogue(tool) : new Catalogue());
            services.AddSingleton<IWorkspaceRuntimeTool>(new Workspace());
            services.AddSingleton<IModelCapabilityService>(new Capabilities());
            services.AddSingleton<IAgentExecutionReadinessService>(new Ready());
        });

        string token = await fixture.LoginAsBootstrapAdminAsync();
        using JsonDocument helper = await fixture.SendJsonAsync(HttpMethod.Put, "/api/settings/agents/helper",
            new { name = "Helper", modelId = "model" }, token);
        string owner = fixture.Services.GetRequiredService<GatewayState>().Users["admin"].Id;
        GatewaySession session = fixture.Services.GetRequiredService<IGatewaySessionStore>().CreateSession("agent", "helper", owner);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        var timer = Stopwatch.StartNew();
        long? first = null;
        var chat = fixture.Services.GetRequiredService<IChatGatewayService>();
        using var request = JsonDocument.Parse(new JsonObject
        {
            ["target_id"] = "helper",
            ["session_id"] = session.Id,
            ["user_id"] = owner,
            ["message"] = useTool ? "Call read_marker once. Reply with just the marker it returned."
                : "What is 37 plus 16? Answer with just the number.",
            ["source"] = "chat",
        }.ToJsonString());
        var events = new List<NaradPersistedEvent>();
        await foreach (var item in chat.StreamChatAsync(request.RootElement, cancellationToken: timeout.Token))
        {
            events.Add(item);
            if (item.EventType is NaradEventTypes.MessageTextDelta or NaradEventTypes.ReasoningDelta)
                first ??= timer.ElapsedMilliseconds;
        }
        var saved = fixture.Services.GetRequiredService<IRuntimeEventHistoryReader>().ReadSessionHistory("helper", session.Id);
        TestContext.Current.TestOutputHelper!.WriteLine(
            $"model={model} firstMs={first} totalMs={timer.ElapsedMilliseconds} events={events.Count} saved={saved.Count} calls={calls}");
        Assert.Single(saved, item => item.EventType == NaradEventTypes.RunFinished);
        Assert.DoesNotContain(events, item => item.EventType == NaradEventTypes.RunError);
        Assert.Equal(useTool ? 1 : 0, calls);
        var deltas = saved.Where(item => item.EventType == NaradEventTypes.MessageTextDelta);
        string output = string.Concat(deltas.Select(item => NaradPersistedEventReader.String(item, "delta")));
        Assert.Contains(useTool ? "VIOLET-417" : "53", output, StringComparison.Ordinal);
        Assert.NotNull(first);
    }
}
