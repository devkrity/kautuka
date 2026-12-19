using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Stores;
using Kautuka.NetworkAccess.Client;

using Microsoft.Extensions.AI;

namespace Kautuka.IntegrationTests;

[Collection(ProcessEnvironmentTestGroup.Name)]
public sealed class ReasoningControlsTests
{
    [Fact]
    public async Task SavedModelDiscoveryAndAgentOverridesRoundTripThroughGateway()
    {
        await using var fixture = await ProviderModelFixture.CreateAsync(useControlledValidation: true);
        string token = await fixture.LoginAsBootstrapAdminAsync();
        using var provider = await fixture.SendJsonAsync(HttpMethod.Post, "/api/settings/providers/save",
            new { id = "reason-provider", type = "openai", settings = new { api_key = "fixture-key" } }, token);
        using var model = await fixture.SendJsonAsync(HttpMethod.Post, "/api/settings/models/save",
            new { id = "reason-model", providerId = "reason-provider", modelName = "o3", settings = new { reasoning = "low" } }, token);
        using var levels = await fixture.SendJsonAsync(HttpMethod.Post, "/api/settings/models/reasoning",
            new { modelId = "reason-model" }, token);
        Assert.Equal("medium", levels.RootElement.GetProperty("default").GetString());
        Assert.Equal(3, levels.RootElement.GetProperty("levels").GetArrayLength());
        using var invalid = await fixture.SendAsync(HttpMethod.Post, "/api/settings/models/save",
            new { id = "reason-model", providerId = "reason-provider", modelName = "o3", settings = new { reasoning = "on" } }, token);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, invalid.StatusCode);
        using var saved = await fixture.SendJsonAsync(HttpMethod.Put, "/api/settings/agents/thinker",
            new { name = "Thinker", modelId = "reason-model", runtime = new { reasoning = "high" } }, token);
        using var agents = await fixture.SendJsonAsync(HttpMethod.Get, "/api/settings/agents", null, token);
        var agent = agents.RootElement.GetProperty("agents").EnumerateArray().Single(a => a.GetProperty("id").GetString() == "thinker");
        Assert.Equal("high", agent.GetProperty("runtime").GetProperty("reasoning").GetString());
    }

    [Fact]
    public void MetadataSeparatesBooleanAndNamedControls()
    {
        using var binary = JsonDocument.Parse("""{"thinking":{"values":[false,true],"default":true}}""");
        using var named = JsonDocument.Parse("""{"thinking":{"values":["low","medium","high"],"default":"medium"}}""");
        using var missing = JsonDocument.Parse("{}");
        var first = ReasoningControls.FromOllama(binary.RootElement);
        Assert.Equal(["off", "on"], first.Levels);
        Assert.Equal("on", first.Default);
        Assert.Equal(["low", "medium", "high"], ReasoningControls.FromOllama(named.RootElement).Levels);
        Assert.Empty(ReasoningControls.FromOllama(missing.RootElement).Levels);
        Assert.Empty(ReasoningControls.Known("gemini", "unknown").Levels);
    }

    [Fact]
    public void AgentOverridesModelAndSurvivesSettingsRoundTrip()
    {
        var model = new ModelDefinition { ModelName = "models/gemini-3.5-flash-lite", Settings = new() { ["reasoning"] = "low" } };
        var runtime = GatewayAgentSettingsMapper.NormalizeRuntime(new GatewayAgentRuntimePayload { Reasoning = "high" });
        var saved = GatewayAgentSettingsMapper.NormalizeStoredRuntime(GatewayAgentSettingsMapper.ToJsonObject(runtime));
        Assert.Equal("high", saved.Reasoning);
        var serialized = AgentDefinitionSerializer.Serialize(new AgentDefinition
        {
            Id = "reasoning",
            Runtime = GatewayAgentSettingsMapper.ToDefinition(saved),
        });
        Assert.Equal("high", AgentDefinitionSerializer.Deserialize(serialized).Runtime.Reasoning);
        var policy = new EffectiveSamplingPolicy(0.5f, 1f);
        Assert.Equal("high", ReasoningControls.Resolve(policy, "gemini", model, saved.Reasoning).Reasoning);
        Assert.Equal("low", ReasoningControls.Resolve(policy, "gemini", model, null).Reasoning);
        Assert.Null(ReasoningControls.Resolve(policy, "gemini", model, "off").Reasoning);
        Assert.Null(ReasoningControls.Resolve(policy, "unknown", model, null).Reasoning);
    }

    [Theory]
    [InlineData("on", "true")]
    [InlineData("off", "false")]
    [InlineData("medium", "\"medium\"")]
    public async Task NativeOllamaWireType(string level, string expected)
    {
        using var handler = new OllamaAiClientProviderTests.CapturingHandler(
            """{"model":"test","created_at":"2026-01-01T00:00:00Z","message":{"role":"assistant","content":"ok"},"done":true}""");
        var uri = new Uri("http://model.example.test/");
        var provider = new OllamaAiClientProvider(defaultBaseUrl: uri.AbsoluteUri,
            transportFactory: _ => new NetworkAccessCheckHandler(new OllamaAiClientProviderTests.FixtureChecker(uri), handler));
        using IChatClient client = provider.TryCreate(new JsonObject(), "test", null)!;
        var options = new ChatOptions();
        var policy = ReasoningControls.Resolve(new(0.5f, 1f), "ollama", new ModelDefinition(), level);
        ReasoningControls.Apply(options, "ollama", policy);
        await foreach (var _ in client.GetStreamingResponseAsync("test", options, TestContext.Current.CancellationToken)) { }
        using var sent = JsonDocument.Parse(handler.LastRequestBody!);
        Assert.Equal(expected, sent.RootElement.GetProperty("think").GetRawText());
    }

    [Theory]
    [InlineData("low")]
    [InlineData("high")]
    public async Task OpenAiChatEffort(string level)
    {
        using var handler = new OllamaAiClientProviderTests.CapturingHandler(
            """{"id":"id","object":"chat.completion","created":0,"model":"o3","choices":[{"index":0,"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}]}""");
        var provider = new OpenAiCompatibleProvider("openai", "https://model.example.test/v1", transportFactory: _ => handler);
        using IChatClient client = provider.TryCreate(new JsonObject(), "o3", "test-key")!;
        var options = new ChatOptions();
        ReasoningControls.Apply(options, "openai", new(0.5f, 1f, Reasoning: level));
        await client.GetResponseAsync("test", options, TestContext.Current.CancellationToken);
        using var sent = JsonDocument.Parse(handler.LastRequestBody!);
        Assert.Equal(level, sent.RootElement.GetProperty("reasoning_effort").GetString());
    }

    [Theory]
    [InlineData("minimal", "MINIMAL")]
    [InlineData("high", "HIGH")]
    public async Task NativeGeminiUsesThinkingLevel(string level, string expected)
    {
        using var handler = new OllamaAiClientProviderTests.CapturingHandler(
            """{"candidates":[{"content":{"role":"model","parts":[{"text":"ok"}]},"finishReason":"STOP"}]}""");
        var provider = new GoogleAiClientProvider(transportFactory: _ => handler);
        using IChatClient client = provider.TryCreate(new JsonObject(), "gemini-3.5-flash-lite", "test-key")!;
        var options = new ChatOptions();
        ReasoningControls.Apply(options, "gemini", new(0.5f, 1f, Reasoning: level));
        await client.GetResponseAsync("test", options, TestContext.Current.CancellationToken);
        using var sent = JsonDocument.Parse(handler.LastRequestBody!);
        Assert.Equal(expected, sent.RootElement.GetProperty("generationConfig").GetProperty("thinkingConfig").GetProperty("thinkingLevel").GetString());
    }
}
