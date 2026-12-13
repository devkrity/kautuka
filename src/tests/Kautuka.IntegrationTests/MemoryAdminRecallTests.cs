using Kautuka.Gateway.Domain.Memory;
using Kautuka.NetworkAccessController;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Kautuka.IntegrationTests;

[Collection(ProcessEnvironmentTestGroup.Name)]
public sealed class MemoryAdminRecallTests
{
    [Fact(Explicit = true)]
    public async Task RegisteredLocalOllamaModelsRespectAdminSelectionAndNetworkBrake()
    {
        await using var fixture = await PersonaSettingsEndpointsTests.PersonaApiFixture.CreateAsync();
        var token = await fixture.LoginAsBootstrapAdminAsync();
        var ct = TestContext.Current.CancellationToken;
        async Task Save(HttpMethod method, string path, object payload)
        {
            using var result = await fixture.SendJsonAsync(method, path, payload, token);
        }
        await Save(HttpMethod.Post, "/api/settings/providers/save", new
        {
            id = "local-memory",
            type = "ollama",
            settings = new { base_url = "http://localhost:11434" }
        });
        foreach (var (id, name) in new[] { ("small", "embeddinggemma:300m"), ("large", "embeddinggemma-2:740m") })
            await Save(HttpMethod.Post, "/api/settings/models/save", new { id, providerId = "local-memory", modelName = name, settings = new { } });
        await Save(HttpMethod.Put, "/api/settings/agents/helper", new { name = "Helper", modelId = "small" });
        var state = fixture.Services.GetRequiredService<GatewayState>();
        var owner = state.Users["admin"].Id;
        var assembler = fixture.Services.GetRequiredService<IChatMemoryAssembler>();
        var worker = fixture.Services.GetServices<IHostedService>().OfType<AgentMemoryEmbeddingReconciliationService>().Single();
        var config = fixture.Services.GetRequiredService<IPlatformConfigurationProvider>();
        const string lunch = "I usually have soup or salad for lunch.";
        Assert.NotEmpty(state.UpsertAgentMemoryFacts("agent", "helper", [ExplicitMemory.CreateFact("helper", owner, "fixture", "turn", lunch)]));
        async Task<bool> Recall(string query) => (await assembler.AssembleAsync("agent", "helper", query, owner, cancellationToken: ct)).Any(f => f.Content == lunch);
        const string question = "What should I eat this afternoon?";
        Assert.False(await Recall(question));
        async Task Select(string id, bool enabled) => await Save(HttpMethod.Put, "/api/settings/advanced",
            new { memory = new { embeddingsEnabled = enabled, embeddingModelId = id } });
        foreach (string id in new[] { "small", "large" })
        {
            await Select(id, true);
            Assert.True(await Recall("Which soup?"));
            await worker.ReconcileAsync(ct);
            var settings = config.GetCurrent().Memory;
            TestContext.Current.TestOutputHelper?.WriteLine($"{id}: {settings.EmbeddingStatus}, cutoff {settings.EmbeddingCutoff:R}, key {settings.EmbeddingIndexKey}");
            Assert.Equal("ready", settings.EmbeddingStatus);
            Assert.Contains(id, settings.EmbeddingIndexKey, StringComparison.Ordinal);
            Assert.True(await Recall(question));
            Assert.Empty(await assembler.AssembleAsync("agent", "helper", "Explain lunar eclipses.", owner, cancellationToken: ct));
        }
        var policy = fixture.Services.GetRequiredService<NetworkAccessPolicyStore>();
        policy.SetBrake(new NetworkAccessActor("admin", true), "system", null, true);
        Assert.True(await Recall("Which soup?"));
        Assert.False(await Recall(question));
        Assert.Equal("unavailable", config.GetCurrent().Memory.EmbeddingStatus);
        await Select("large", false);
        Assert.True(await Recall("Which soup?"));
        Assert.False(await Recall(question));
    }
}
