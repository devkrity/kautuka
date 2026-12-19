using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Sandbox;
using Kautuka.Gateway.Domain.Stores;
using Kautuka.NetworkAccess.Client;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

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
