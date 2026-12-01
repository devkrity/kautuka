using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Sandbox;
using Kautuka.Gateway.Domain.Sessions;
using Kautuka.Gateway.Domain.Stores;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Kautuka.IntegrationTests;

public sealed partial class NativeToolApprovalTests
{
    private sealed class CompactionConfiguration : IPlatformConfigurationProvider
    {
        public int Window { get; set; } = 100_000;
        public PlatformConfiguration GetCurrent() => new()
        {
            Agents = [new AgentDefinition { Id = "helper", Name = "Helper", ModelId = "model" }],
            Models = [new ModelDefinition { Id = "model", ProviderId = "provider", ModelName = "test",
                Settings = new() { ["contextWindowTokens"] = Window, ["autoCompactThresholdPercent"] = 100 } }],
            Providers = [new ProviderDefinition { Id = "provider", Type = "ollama", Settings = new() { ["base_url"] = "http://localhost:11434/" } }],
            Memory = new MemorySettings { CompactionRecentExchanges = 2, CompactionSummaryTokens = 73, InjectionTokenBudget = 0 },
        };
    }

    private sealed class CompactionModel : IChatClient
    {
        public int Summaries { get; private set; }
        public List<string> SummaryInputs { get; } = [];
        public bool FailSummary { get; set; }
        public List<ChatMessage> LastRequest { get; private set; } = [];
        public const string CallId = "retained-tool-call";
        public string ExactValue { get; } = new string('z', 360) + Guid.NewGuid().ToString("N");

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var request = messages.ToList();
            if (options?.MaxOutputTokens == 73)
            {
                if (FailSummary) throw new HttpRequestException("Summary unavailable");
                SummaryInputs.Add(string.Join("\n", request.Select(message => message.Text)));
                Summaries++;
                return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, $"Earlier decisions {Summaries}")));
            }
            LastRequest = request;
            ChatMessage reply = request.Last().Role == ChatRole.User && request.Last().Text.Contains("lookup value", StringComparison.Ordinal)
                ? new(ChatRole.Assistant, [new FunctionCallContent(CallId, "lookup", new Dictionary<string, object?> { ["key"] = "release" })])
                : new(ChatRole.Assistant, "Done.");
            return Task.FromResult(new ChatResponse(reply));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var update in (await GetResponseAsync(messages, options, cancellationToken)).ToChatResponseUpdates()) yield return update;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private static async Task<(PersonaSettingsEndpointsTests.PersonaApiFixture Fixture, GatewaySession Session, string Token)> StartChatAsync(
        CompactionConfiguration config, CompactionModel model, AIFunction tool)
    {
        var fixture = await PersonaSettingsEndpointsTests.PersonaApiFixture.CreateAsync(services =>
        {
            services.AddSingleton<IPlatformConfigurationProvider>(config);
            services.AddSingleton(new KautukaAiClientFactory([new FakeProvider(model)], null!));
            services.AddSingleton<IAgentToolCatalog>(new Catalogue(tool));
            services.AddSingleton<IWorkspaceRuntimeTool>(new Workspace());
            services.AddSingleton<IModelCapabilityService>(new Capabilities());
            services.AddSingleton<IAgentExecutionReadinessService>(new Ready());
        });
        string token = await fixture.LoginAsBootstrapAdminAsync();
        using var helper = await fixture.SendJsonAsync(HttpMethod.Put, "/api/settings/agents/helper", new { name = "Helper", modelId = "model" }, token);
        string owner = fixture.Services.GetRequiredService<GatewayState>().Users["admin"].Id;
        return (fixture, fixture.Services.GetRequiredService<IGatewaySessionStore>().CreateSession("agent", "helper", owner), token);
    }

    private static async Task SendTurnAsync(IServiceProvider services, GatewaySession session, string message)
    {
        var request = new JsonObject { ["target_id"] = session.TargetId, ["session_id"] = session.Id, ["user_id"] = session.OwnerUserId, ["message"] = message, ["source"] = "chat" };
        var events = new List<Narad.Contracts.NaradPersistedEvent>();
        await foreach (var item in services.GetRequiredService<IChatGatewayService>().StreamChatAsync(
            JsonSerializer.SerializeToElement(request, KautukaJsonContext.Default.JsonObject), cancellationToken: TestContext.Current.CancellationToken)) events.Add(item);
        Assert.DoesNotContain(events, item => item.EventType == Narad.Contracts.NaradEventTypes.RunError);
    }

    [Fact]
    public async Task CompactionSurvivesMetadataWriteFailureAndNextModelRequestGetsExactRecentToolHistory()
    {
        var config = new CompactionConfiguration();
        var model = new CompactionModel();
        var (host, session, token) = await StartChatAsync(config, model, AIFunctionFactory.Create((string key) => model.ExactValue, "lookup"));
        await using var fixture = host;
        var ct = TestContext.Current.CancellationToken;
        var maf = fixture.Services.GetRequiredService<MafSessionStore>();
        var compactor = fixture.Services.GetRequiredService<ISessionCompactionService>();
        await SendTurnAsync(fixture.Services, session, "first exchange " + new string('x', 1600));
        await SendTurnAsync(fixture.Services, session, "lookup value");
        await SendTurnAsync(fixture.Services, session, "keep this exchange too");
        string originalResult = Assert.Single(model.LastRequest.SelectMany(m => m.Contents).OfType<FunctionResultContent>()).Result!.ToString()!;
        string usagePath = $"/api/sessions/{session.Id}/context-usage";
        using var beforeUsage = await fixture.SendJsonAsync(HttpMethod.Get, usagePath, null, token);
        Assert.Equal(config.Window, beforeUsage.RootElement.GetProperty("windowTokens").GetInt32());
        Assert.Equal(100, beforeUsage.RootElement.GetProperty("thresholdPercent").GetInt32());
        int beforeTokens = beforeUsage.RootElement.GetProperty("estimatedTokens").GetInt32();
        JsonElement before = (await maf.LoadAsync(session.Id, ct))!.Value;
        var store = fixture.Services.GetRequiredService<IGatewaySessionStore>();
        Assert.True(store.TryGetSession(session.Id, out GatewaySession? original));
        model.FailSummary = true;
        Assert.Equal(CompactionStatus.Failed, (await compactor.CompactManualAsync(session.Id, ct)).Status);
        Assert.Equal(before.GetRawText(), (await maf.LoadAsync(session.Id, ct))!.Value.GetRawText());
        model.FailSummary = false;
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(fixture.Services.GetRequiredService<KautukaDatabase>().ConnectionString))
        {
            await connection.OpenAsync(ct);
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "CREATE TRIGGER interrupt_history BEFORE UPDATE OF stateJson ON maf_sessions BEGIN SELECT RAISE(ABORT, 'stop before save'); END";
            await cmd.ExecuteNonQueryAsync(ct);
            Assert.Equal(CompactionStatus.Failed, (await compactor.CompactManualAsync(session.Id, ct)).Status);
            Assert.Equal(before.GetRawText(), (await maf.LoadAsync(session.Id, ct))!.Value.GetRawText());
            cmd.CommandText = "DROP TRIGGER interrupt_history";
            await cmd.ExecuteNonQueryAsync(ct);
        }
        using (var connection = new SqliteAgentStoreDatabase(fixture.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()).OpenCurrentConnection("helper"))
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "CREATE TRIGGER stop_at_metadata BEFORE UPDATE OF compacted ON runtime_sessions BEGIN SELECT RAISE(ABORT, 'stop at metadata'); END";
            await cmd.ExecuteNonQueryAsync(ct);
            Assert.Equal(CompactionStatus.Applied, (await compactor.CompactManualAsync(session.Id, ct)).Status);
            cmd.CommandText = "DROP TRIGGER stop_at_metadata";
            await cmd.ExecuteNonQueryAsync(ct);
        }
        using var afterUsage = await fixture.SendJsonAsync(HttpMethod.Get, usagePath, null, token);
        Assert.True(afterUsage.RootElement.GetProperty("estimatedTokens").GetInt32() < beforeTokens);
        JsonElement after = (await maf.LoadAsync(session.Id, ct))!.Value;
        Assert.Equal(before.GetProperty("stateBag").GetProperty("workspace.id").GetRawText(), after.GetProperty("stateBag").GetProperty("workspace.id").GetRawText());
        Assert.True(store.TryGetSession(session.Id, out GatewaySession? untouched));
        Assert.Equal(original!.Messages.Select(m => m.Id), untouched!.Messages.Select(m => m.Id));
        await fixture.RestartAsync();
        await SendTurnAsync(fixture.Services, session, "What did lookup return?");
        Assert.Single(model.LastRequest, IsMarkedSummary);
        var call = Assert.Single(model.LastRequest.SelectMany(m => m.Contents).OfType<FunctionCallContent>());
        Assert.Equal(CompactionModel.CallId, call.CallId);
        Assert.Equal("release", call.Arguments!["key"]?.ToString());
        var result = Assert.Single(model.LastRequest.SelectMany(m => m.Contents).OfType<FunctionResultContent>());
        Assert.Equal(call.CallId, result.CallId);
        Assert.Equal(originalResult, result.Result?.ToString());
        Assert.Contains(model.ExactValue, originalResult, StringComparison.Ordinal);
        Assert.Contains(model.LastRequest, m => m.Role == ChatRole.User && m.Text.Contains("lookup value", StringComparison.Ordinal));
    }

    private static bool IsMarkedSummary(ChatMessage message) => message.AdditionalProperties?.ContainsKey(HelperSessionHistory.SummaryKey) == true;

    [Fact]
    public async Task LongChatCrossesItsThresholdRepeatedlyAfterLoadingLegacySummary()
    {
        var config = new CompactionConfiguration { Window = 4200 };
        var model = new CompactionModel();
        var (host, session, _) = await StartChatAsync(config, model, AIFunctionFactory.Create(() => "done", "example"));
        await using var fixture = host;
        var sessions = fixture.Services.GetRequiredService<IGatewaySessionStore>();
        sessions.CompactSession(session.Id, "manual", "legacy decision: green");
        await fixture.RestartAsync();
        await SendTurnAsync(fixture.Services, session, "continue");
        Assert.Contains("legacy decision: green", Assert.Single(model.LastRequest, IsMarkedSummary).Text, StringComparison.Ordinal);
        var maf = fixture.Services.GetRequiredService<MafSessionStore>();
        int crossings = 0;
        for (int turn = 0; turn < 32 && crossings < 2; turn++)
        {
            string message = $"turn {turn} " + new string('x', 1600);
            int estimate = maf.EstimateContextTokens(session, 0) + SessionContextEstimator.EstimateUserMessageTokens(message);
            int before = model.Summaries;
            await SendTurnAsync(fixture.Services, session, message);
            if (model.Summaries == before) continue;
            Assert.True(estimate >= config.Window);
            Assert.Single(model.LastRequest, IsMarkedSummary);
            crossings++;
        }
        Assert.Equal(2, crossings);
        Assert.Contains("legacy decision: green", model.SummaryInputs[0], StringComparison.Ordinal);
        Assert.Contains("Earlier decisions 1", model.SummaryInputs[1], StringComparison.Ordinal);
        Assert.True(fixture.Services.GetRequiredService<IGatewaySessionStore>().TryGetSession(session.Id, out var compacted));
        Assert.Equal("auto-threshold", compacted!.LastCompactionReason);
        Assert.True(compacted.RawTranscriptEstimatedTokens > compacted.EstimatedContextTokens);
    }

    [Fact]
    public async Task PendingApprovalProtectsOverThresholdHistoryAndApprovedToolStillExecutes()
    {
        var config = new CompactionConfiguration();
        var model = new CompactionModel();
        int invocations = 0;
        var tool = new ApprovalRequiredAIFunction(AIFunctionFactory.Create((string key) => { invocations++; return model.ExactValue; }, "lookup"));
        var (host, session, token) = await StartChatAsync(config, model, tool);
        await using var fixture = host;
        var ct = TestContext.Current.CancellationToken;
        var compactor = fixture.Services.GetRequiredService<ISessionCompactionService>();
        using (await SessionExecutionGate.EnterAsync($"helper:{session.Id}", ct))
        {
            using var response = await fixture.SendAsync(HttpMethod.Post,
                $"/api/narad/v1/agents/helper/sessions/{session.Id}/messages", new { message = "/compact" }, token).WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.Equal(System.Net.HttpStatusCode.Conflict, response.StatusCode);
            Assert.Contains("Wait for the current reply", await response.Content.ReadAsStringAsync(ct), StringComparison.Ordinal);
            Assert.Empty(fixture.Services.GetRequiredService<IRuntimeEventHistoryReader>().ReadSessionHistory("helper", session.Id));
        }
        for (int i = 0; i < 3; i++) await SendTurnAsync(fixture.Services, session, $"old exchange {i}");
        await SendTurnAsync(fixture.Services, session, "lookup value");
        // The previous version saved the same approval record and MAF history, without the prompt-size entry.
        var maf = fixture.Services.GetRequiredService<MafSessionStore>();
        JsonNode legacy = JsonNode.Parse((await maf.LoadAsync(session.Id, ct))!.Value.GetRawText())!;
        Assert.True(legacy["stateBag"]!.AsObject().Remove(MafSessionStore.PromptTokensKey));
        await maf.SaveAsync(session.Id, session.TargetId, "agent", JsonSerializer.SerializeToElement(legacy, KautukaJsonContext.Default.JsonNode), ct);
        await fixture.RestartAsync();
        compactor = fixture.Services.GetRequiredService<ISessionCompactionService>();
        var approvals = fixture.Services.GetRequiredService<IGatewayApprovalStore>();
        var pending = Assert.Single(approvals.ListBySession(session.Id));
        Assert.Contains("approval", (await compactor.CompactManualAsync(session.Id, ct)).Message, StringComparison.Ordinal);
        config.Window = 1;
        await SendTurnAsync(fixture.Services, session, "another message while waiting");
        Assert.Equal(0, model.Summaries);
        Assert.Equal(0, invocations);
        Assert.True(approvals.Resolve(pending.Id, true, null, session.OwnerUserId, "browser"));
        var chat = fixture.Services.GetRequiredService<IChatGatewayService>();
        var decision = new ToolApprovalResponseInfo(pending.Id, pending.ToolCallId, pending.ToolName, pending.ArgumentsJson, true, null, RunId: pending.RunId);
        await foreach (var item in chat.StreamChatWithApprovalAsync("agent", "helper", session.Id, decision, session.OwnerUserId, cancellationToken: ct))
            Assert.NotEqual(Narad.Contracts.NaradEventTypes.RunError, item.EventType);
        Assert.Equal(1, invocations);
        Assert.Equal(CompactionStatus.Applied, (await compactor.CompactManualAsync(session.Id, ct)).Status);
    }
}
