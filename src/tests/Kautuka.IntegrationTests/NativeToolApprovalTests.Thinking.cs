using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Usage;
using Kautuka.Gateway.Infrastructure.AI.ProviderPathPolicy;
using Kautuka.Gateway.Infrastructure.ProviderPathPolicy;
using Kautuka.NetworkAccess.Client;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kautuka.IntegrationTests;

public sealed partial class NativeToolApprovalTests
{
    [Theory]
    [InlineData("ollama", "true", true)]
    [InlineData("ollama", "false", false)]
    [InlineData("ollama", null, false)]
    [InlineData("ollama", "\"true\"", false)]
    [InlineData("openai", "true", false)]
    public async Task DisableThinkingIsOptInPerNativeOllamaModelAndPinnedOnResume(
        string providerType, string? setting, bool disabled)
    {
        var config = new ThinkingConfiguration(providerType);
        if (setting is not null)
            config.Model.Settings["disableThinking"] = JsonSerializer.Deserialize(setting, KautukaJsonContext.Default.JsonElement);

        // Use the same local serializer for the control provider to catch any leaked reasoning option.
        var address = new Uri("http://model.example.test/");
        using var handler = new OllamaAiClientProviderTests.CapturingHandler(
            """{"model":"test","created_at":"2026-01-01T00:00:00Z","message":{"role":"assistant","content":"ok"},"done":true}""");
        var provider = new OllamaAiClientProvider(defaultBaseUrl: address.AbsoluteUri,
            transportFactory: _ => new NetworkAccessCheckHandler(new OllamaAiClientProviderTests.FixtureChecker(address), handler));
        using IChatClient client = provider.TryCreate(new JsonObject(), "test", null)!;
        using var workspace = new ObservationDirectory();
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kautuka:ContainerStateRoot"] = workspace.Root,
        }).Build();
        var database = new KautukaDatabase(settings);
        database.EnsureReady();
        var store = new SqliteProviderPathObservationStore(database);
        var stored = new SqlitePlatformConfigurationProvider(database, new SqliteAgentDefinitionStore(settings, database));
        var telemetry = new ProviderPathTelemetryChatClientDecorator(store, new ProviderPathPolicyResolver(store, stored),
            new GatewayUsageCaptureAccessor(), NullLogger<ProviderPathTelemetryChatClient>.Instance);
        using var services = new ServiceCollection().BuildServiceProvider();
        var factory = new AgentRuntimeFactory(config,
            new KautukaAiClientFactory([new FakeProvider(client, providerType)], null!), new Workspace(workspace.Root),
            new Catalogue(), new FixedNotes(), new Skills(), telemetry, new Persona(), new SamplingPolicyResolver(),
            new MafSessionStore(database), new Capabilities(), new InvocationSettings(), services, NullLogger<AgentRuntimeFactory>.Instance);

        AgentRuntime first = await RunAsync(null, disabled);
        JsonObject saved = JsonSerializer.SerializeToNode(first.EffectiveBehavior, KautukaJsonContext.Default.EffectiveRunBehavior)!.AsObject();
        Assert.Equal(disabled, saved["samplingPolicy"]!.AsObject().ContainsKey("disableThinking"));
        config.Model.Settings["disableThinking"] = !disabled;
        await RunAsync(saved.ToJsonString(), disabled);
        await RunAsync(null, providerType == "ollama" && !disabled);

        async Task<AgentRuntime> RunAsync(string? snapshot, bool expectDisabled)
        {
            AgentRuntimeResult result = await factory.BuildAsync("helper", "", "member", null, [], snapshot is not null,
                false, null, snapshot, TestContext.Current.CancellationToken);
            Assert.True(result.IsSuccess, result.ErrorMessage);
            Assert.Equal(expectDisabled, result.Runtime.EffectiveBehavior.SamplingPolicy.DisableThinking);
            var reply = await InvokeAsync(result.Runtime, streaming: true);
            Assert.Contains(reply.OfType<TextContent>(), static text => text.Text == "ok");
            Assert.NotNull(handler.LastRequestBody);
            using var sent = JsonDocument.Parse(handler.LastRequestBody);
            Assert.Equal(expectDisabled, sent.RootElement.TryGetProperty("think", out JsonElement think));
            if (expectDisabled) Assert.Equal(JsonValueKind.False, think.ValueKind);
            return result.Runtime;
        }
    }

    private sealed class ThinkingConfiguration(string providerType) : IPlatformConfigurationProvider
    {
        public ModelDefinition Model { get; } = new() { Id = "model", ProviderId = "provider", ModelName = "test" };

        public PlatformConfiguration GetCurrent() => new()
        {
            Agents = [new AgentDefinition { Id = "helper", Name = "Helper", ModelId = Model.Id }],
            Models = [Model],
            Providers = [new ProviderDefinition
            {
                Id = Model.ProviderId,
                Type = providerType,
                Settings = new() { ["base_url"] = "http://model.example.test/", ["api_key"] = "fixture" },
            }],
        };
    }
}
