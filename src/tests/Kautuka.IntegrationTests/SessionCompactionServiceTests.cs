using Kautuka.Gateway.Domain.Memory;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Assets;
using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Sandbox;
using Kautuka.Gateway.Domain.Sessions;
using Kautuka.Gateway.Domain.Stores;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;

namespace Kautuka.IntegrationTests;

public sealed partial class NativeToolApprovalTests
{
    [Fact]
    public void OversizedRecentExchangesKeepLastRequestAndProtectPendingTools()
    {
        var settings = new MemorySettings { CompactionRecentExchanges = 4 };
        ChatMessage[] history =
        [
            new(ChatRole.User, "First request"),
            new(ChatRole.Assistant, new string('a', 2000)),
            new(ChatRole.User, "Keep my last request"),
            new(ChatRole.Assistant, "Short reply"),
        ];
        Assert.Equal((2, (int?)null), SessionCompactionService.FindProtectedTail(history, settings, 120));
        history[3] = new(ChatRole.Assistant, new string('b', 2000));
        Assert.Equal((4, (int?)2), SessionCompactionService.FindProtectedTail(history, settings, 120));
        history[3] = new(ChatRole.Assistant, [new FunctionCallContent("pending", "calculator")]);
        Assert.Equal((0, (int?)null), SessionCompactionService.FindProtectedTail(history, settings, 120));
    }

    private sealed class CompactionConfiguration : IPlatformConfigurationProvider
    {
        public int Window { get; set; } = 100_000;
        public bool SeparateSummaryModel { get; init; }
        public bool UseDefaultWindow { get; init; }
        public string ProviderType { get; init; } = "ollama";
        public int TimeoutSeconds { get; init; } = 60;
        public int RequestLimit { get; init; } = 6;
        public const int SummaryFallbackWindow = 1800;
        public PlatformConfiguration GetCurrent() => new()
        {
            Agents = [new AgentDefinition { Id = "helper", Name = "Helper", ModelId = "model" }],
            Models = [
                new ModelDefinition { Id = "model", ProviderId = "provider", ModelName = "test",
                    Settings = UseDefaultWindow ? new() : new() { ["contextWindowTokens"] = Window, ["autoCompactThresholdPercent"] = 100 } },
                new ModelDefinition { Id = "summary", ProviderId = "provider", ModelName = "summary" },
            ],
            Providers = [new ProviderDefinition { Id = "provider", Type = ProviderType, Settings = new() { ["base_url"] = "http://localhost:11434/", ["api_key"] = "synthetic-in-process-test" } }],
            Memory = new MemorySettings
            {
                CompactionRecentExchanges = 2,
                CompactionSummaryTokens = 73,
                InjectionTokenBudget = 0,
                CompactionDefaultWindowTokens = SummaryFallbackWindow,
                CompactionAutoTimeoutSeconds = TimeoutSeconds,
                CompactionAutoRequestLimit = RequestLimit,
                SessionCompactionModelId = SeparateSummaryModel ? "summary" : null,
            },
        };
    }

    private sealed class CompactionModel : IChatClient
    {
        public string ToolAnswer { get; init; } = "Done.";
        public int Summaries { get; private set; }
        public List<string> SummaryInputs { get; } = [];
        public bool FailSummary { get; set; }
        public TaskCompletionSource<ChatResponse>? PendingSummary { get; set; }
        public int? FailAfterSummaries { get; set; }
        public int MaxSummaryBytes { get; init; } = int.MaxValue;
        public TimeSpan SummaryDelay { get; init; }
        public List<ChatMessage> LastRequest { get; private set; } = [];
        public const string CallId = "retained-tool-call";
        public string ExactValue { get; } = new string('z', 360) + Guid.NewGuid().ToString("N");

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var request = messages.ToList();
            if (options?.MaxOutputTokens == 73)
            {
                Assert.All(request.SelectMany(message => message.Contents), content => Assert.IsType<TextContent>(content));
                string input = string.Join("\n", request.Select(message => message.Text));
                Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(input) + 73, 1, MaxSummaryBytes);
                SummaryInputs.Add(input);
                if (PendingSummary is { } pending) return pending.Task;
                if (FailSummary || Summaries == FailAfterSummaries) throw new HttpRequestException("Summary unavailable");
                Summaries++;
                return CompleteSummaryAsync(cancellationToken);
            }
            LastRequest = request;
            ChatMessage reply = request.Last().Role == ChatRole.User && request.Last().Text.Contains("lookup value", StringComparison.Ordinal)
                ? new(ChatRole.Assistant, [new FunctionCallContent(CallId, "lookup", new Dictionary<string, object?> { ["key"] = "release" })])
                : new(ChatRole.Assistant, ToolAnswer);
            return Task.FromResult(new ChatResponse(reply));
        }

        private async Task<ChatResponse> CompleteSummaryAsync(CancellationToken ct)
        {
            if (SummaryDelay > TimeSpan.Zero) await Task.Delay(SummaryDelay, ct);
            return new(new ChatMessage(ChatRole.Assistant, $"Earlier decisions {Summaries}"));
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
        CompactionConfiguration config, IChatClient model, AIFunction tool, string workspacePath = "/workspace", ILoggerProvider? logs = null,
        Action<IServiceCollection>? configureServices = null)
    {
        var fixture = await PersonaSettingsEndpointsTests.PersonaApiFixture.CreateAsync(services =>
        {
            services.AddSingleton<IPlatformConfigurationProvider>(config);
            if (logs is not null) services.AddLogging(builder => builder.AddProvider(logs));
            services.AddSingleton(new KautukaAiClientFactory([new FakeProvider(model, config.ProviderType)], null!));
            services.AddSingleton<IAgentToolCatalog>(new Catalogue(tool));
            services.AddSingleton<IWorkspaceRuntimeTool>(new Workspace(workspacePath));
            services.AddSingleton<IModelCapabilityService>(new Capabilities());
            services.AddSingleton<IAgentExecutionReadinessService>(new Ready());
            configureServices?.Invoke(services);
        });
        string token = await fixture.LoginAsBootstrapAdminAsync();
        using var helper = await fixture.SendJsonAsync(HttpMethod.Put, "/api/settings/agents/helper", new { name = "Helper", modelId = "model" }, token);
        string owner = fixture.Services.GetRequiredService<GatewayState>().Users["admin"].Id;
        return (fixture, fixture.Services.GetRequiredService<IGatewaySessionStore>().CreateSession("agent", "helper", owner), token);
    }

    private static async Task<List<Narad.Contracts.NaradPersistedEvent>> SendTurnAsync(IServiceProvider services, GatewaySession session, string message, string? assetId = null, Func<Task>? onRunStarted = null, bool expectFailure = false, string? messageId = null)
    {
        var request = new JsonObject { ["target_id"] = session.TargetId, ["session_id"] = session.Id, ["user_id"] = session.OwnerUserId, ["message"] = message, ["source"] = "chat" };
        if (messageId is not null) request["user_message_id"] = messageId;
        if (assetId is not null) request["assetIds"] = new JsonArray(JsonValue.Create(assetId));
        var events = new List<Narad.Contracts.NaradPersistedEvent>();
        await foreach (var item in services.GetRequiredService<IChatGatewayService>().StreamChatAsync(
            JsonSerializer.SerializeToElement(request, KautukaJsonContext.Default.JsonObject), cancellationToken: TestContext.Current.CancellationToken))
        {
            events.Add(item);
            if (item.EventType == NaradEventTypes.RunStarted && onRunStarted is not null) await onRunStarted();
        }
        if (!expectFailure)
        {
            Assert.DoesNotContain(events, item => item.EventType == Narad.Contracts.NaradEventTypes.RunError);
        }
        return events;
    }

    [Fact]
    public async Task ExplicitMemoryCommandCommitsAnEditableOwnerNote()
    {
        var model = new CompactionModel();
        var (host, session, _) = await StartChatAsync(new CompactionConfiguration(), model,
            AIFunctionFactory.Create(() => "unused", "lookup"));
        await using var fixture = host;
        await SendTurnAsync(fixture.Services, session, "Remember that my usual lunch is soup or salad.");
        var state = fixture.Services.GetRequiredService<GatewayState>();
        var fact = Assert.Single(state.AgentMemoryFactRepository.ListMemoryFacts(state.AgentStorageLocators[session.TargetId]));
        Assert.Equal(session.OwnerUserId, fact.OwnerUserId);
        Assert.Equal("my usual lunch is soup or salad.", fact.Content);
        Assert.Equal("owner", fact.Source);
        Assert.NotEmpty(state.UpsertAgentMemoryFacts("agent", session.TargetId, [fact with { Content = "I prefer soup." }]));
        Assert.True(state.DeleteAgentMemoryFact(fact));
        Assert.Empty(state.AgentMemoryFactRepository.ListMemoryFacts(state.AgentStorageLocators[session.TargetId]));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Northwind")]
    [InlineData("2")]
    public async Task OwnerCanSaveAnObservedTermFromThePreviousLookup(string? selection)
    {
        const string acme = """{"supplier":"Acme","payment_terms":"30 days","document_title":"Acme agreement"}""";
        const string northwind = """{"supplier":"Northwind","payment_terms":"45 days","document_title":"Northwind agreement"}""";
        bool compare = selection is not null;
        string result = compare ? $"[{acme},{northwind}]" : acme;
        var model = new CompactionModel { ToolAnswer = compare ? "Acme pays in 30 days. Northwind pays in 45 days." : "Acme pays in 30 days." };
        var (host, session, _) = await StartChatAsync(new CompactionConfiguration(), model,
            AIFunctionFactory.Create((string key) => result, "lookup"));
        await using var fixture = host;
        var state = fixture.Services.GetRequiredService<GatewayState>();
        var store = fixture.Services.GetRequiredService<IGatewaySessionStore>();
        var facts = () => state.AgentMemoryFactRepository.ListMemoryFacts(state.AgentStorageLocators[session.TargetId]);
        await SendTurnAsync(fixture.Services, session, "lookup value for the supplier payment terms");
        Assert.True(store.TryGetSession(session.Id, out var lookupSession));
        var answer = lookupSession!.Messages[^1];
        Assert.NotNull(answer.EvidenceRunId);
        Assert.Equal(model.ToolAnswer, answer.Content);
        var separate = store.CreateSession("agent", session.TargetId, session.OwnerUserId);
        await SendTurnAsync(fixture.Services, separate, "Remember this.");
        Assert.Empty(facts());
        await SendTurnAsync(fixture.Services, session, "Remember that payment term.");
        Assert.True(store.TryGetSession(session.Id, out var current));
        if (compare)
        {
            Assert.Empty(facts());
            Assert.Contains("Which detail should I save?", current!.Messages[^1].Content, StringComparison.Ordinal);
            Assert.Contains("Acme", current.Messages[^1].Content, StringComparison.Ordinal);
            Assert.Contains("Northwind", current.Messages[^1].Content, StringComparison.Ordinal);
            await SendTurnAsync(fixture.Services, session, selection!, messageId: "owner-choice");
            await SendTurnAsync(fixture.Services, session, selection!, messageId: "owner-choice");
            Assert.True(store.TryGetSession(session.Id, out current));
            Assert.Single(current!.Messages, m => m.Id == "owner-choice");
        }
        var saved = Assert.Single(facts());
        Assert.Equal(session.Id, saved.SessionId);
        Assert.Equal(session.OwnerUserId, saved.OwnerUserId);
        Assert.Equal(compare ? "Northwind — payment terms: 45 days" : "Acme — payment terms: 30 days", saved.Content);
        Assert.Contains(compare ? "Northwind agreement" : "Acme agreement", saved.Title, StringComparison.Ordinal);
        Assert.Contains("lookup", saved.Source, StringComparison.Ordinal);
        Assert.Contains(CompactionModel.CallId, saved.Source, StringComparison.Ordinal);
        Assert.True(store.TryGetSession(session.Id, out current));
        Assert.Contains(saved.Content, current!.Messages[^1].Content, StringComparison.Ordinal);
        Assert.Contains(saved.Title, current.Messages[^1].Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RememberThisKeepsTheOriginalWordingAndDateFromAProseLookup()
    {
        const string sourceText = "The Acme payment term is 30 days.";
        var model = new CompactionModel { ToolAnswer = "Acme pays 30 days." };
        var (host, session, _) = await StartChatAsync(new CompactionConfiguration(), model, AIFunctionFactory.Create((string key) => sourceText, "lookup"));
        await using var fixture = host;
        await SendTurnAsync(fixture.Services, session, "lookup value for Acme");
        await SendTurnAsync(fixture.Services, session, "Remember this.");
        var state = fixture.Services.GetRequiredService<GatewayState>();
        var facts = () => state.AgentMemoryFactRepository.ListMemoryFacts(state.AgentStorageLocators[session.TargetId]);
        var fact = Assert.Single(facts());
        Assert.Equal(sourceText, fact.Content);
        var store = fixture.Services.GetRequiredService<IGatewaySessionStore>();
        Assert.True(store.UpdateMemoryFact(fact.Id, fact.Title, "Acme has extended the term to 45 days.", fact.Category));
        var edited = Assert.Single(facts());
        Assert.Equal(ReferencedMemory.EditedSourcePrefix + fact.Source, edited.Source);
        Assert.Equal(ReferencedMemory.ObservationDate(fact.Source), ReferencedMemory.ObservationDate(edited.Source));
    }

    [Theory]
    [InlineData("The supplier is offering 60 days.")]
    [InlineData("The supplier is not offering 30 days.")]
    public async Task UnsupportedAndCrossSessionReferencesAskWithoutWriting(string reply)
    {
        var model = new CompactionModel { ToolAnswer = reply };
        var (host, session, _) = await StartChatAsync(new CompactionConfiguration(), model,
            AIFunctionFactory.Create((string key) => "The supplier is offering 30 days.", "lookup"));
        await using var fixture = host;
        var store = fixture.Services.GetRequiredService<IGatewaySessionStore>();
        await SendTurnAsync(fixture.Services, session, "lookup value for payment terms");
        await SendTurnAsync(fixture.Services, session, "Remember that payment term.");
        Assert.True(store.TryGetSession(session.Id, out var current));
        Assert.StartsWith("Which detail should I remember?", current!.Messages[^1].Content, StringComparison.Ordinal);
        var other = store.CreateSession("agent", session.TargetId, session.OwnerUserId);
        await SendTurnAsync(fixture.Services, other, "Remember that payment term.");
        var state = fixture.Services.GetRequiredService<GatewayState>();
        Assert.Empty(state.AgentMemoryFactRepository.ListMemoryFacts(state.AgentStorageLocators[session.TargetId]));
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
        var seeded = JsonNode.Parse((await maf.LoadAsync(session.Id, ct))!.Value.GetRawText())!;
        seeded["stateBag"]![SkillToolDisclosure.StateKey] = new JsonArray("mcp:office:create-pptx");
        await maf.SaveAsync(session.Id, session.TargetId, "agent",
            JsonSerializer.SerializeToElement(seeded.AsObject(), KautukaJsonContext.Default.JsonObject), ct);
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
        var restored = await fixture.Services.GetRequiredService<MafSessionStore>().LoadAsync(session.Id, ct);
        Assert.Equal(["mcp:office:create-pptx"], SkillToolDisclosure.ReadActive(restored));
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
            int estimate = maf.EstimateContextTokens(session, config.GetCurrent().Memory).GetValueOrDefault() + SessionContextEstimator.EstimateMessageTokens(new ChatMessage(ChatRole.User, message), config.GetCurrent().Memory);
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
    public async Task AutomaticCompactionDeadlineLetsTheOriginalTurnProceed()
    {
        var config = new CompactionConfiguration { SeparateSummaryModel = true, TimeoutSeconds = 1 };
        var model = new CompactionModel();
        var (host, session, _) = await StartChatAsync(config, model, AIFunctionFactory.Create(() => "done", "example"));
        await using var fixture = host;
        for (int i = 0; i < 4; i++)
            await SendTurnAsync(fixture.Services, session, $"Older exchange {i}.");
        var pending = new TaskCompletionSource<ChatResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        model.PendingSummary = pending;
        config.Window = 100;
        var ct = TestContext.Current.CancellationToken;
        var database = fixture.Services.GetRequiredService<KautukaDatabase>();
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection(database.ConnectionString);
        await connection.OpenAsync(ct);
        using var command = connection.CreateCommand();
        const string refusePause = """
            CREATE TRIGGER refuse_pause BEFORE UPDATE OF auto_suspended ON maf_session_context
            WHEN NEW.auto_suspended = 1 BEGIN SELECT RAISE(ABORT, 'pause write unavailable'); END
            """;
        async Task DropRefusalAsync()
        {
            // The normal runtime validates the SQLite schema after RunStarted.
            command.CommandText = "DROP TRIGGER refuse_pause";
            await command.ExecuteNonQueryAsync(ct);
        }
        try
        {
            command.CommandText = refusePause;
            await command.ExecuteNonQueryAsync(ct);
            var events = await SendTurnAsync(fixture.Services, session, "Reply even when compaction is stuck.", onRunStarted: DropRefusalAsync)
                .WaitAsync(TimeSpan.FromSeconds(25), TestContext.Current.CancellationToken);
            Assert.Single(model.SummaryInputs);
            Assert.Contains(events, evt => evt.EventJson.Contains("ran out of time", StringComparison.Ordinal)
                && evt.EventJson.Contains("paused in this Gateway instance", StringComparison.Ordinal));
            Assert.DoesNotContain(events, evt => evt.EventJson.Contains("Try a different compaction model", StringComparison.Ordinal));
            Assert.Contains(events, evt => evt.EventType == NaradEventTypes.RunFinished);
            Assert.Contains(model.LastRequest, message => message.Text == "Older exchange 0.");

            command.CommandText = refusePause;
            await command.ExecuteNonQueryAsync(ct);
            var followUp = await SendTurnAsync(fixture.Services, session, "Continue while the pause write is unavailable.", onRunStarted: DropRefusalAsync);
            Assert.DoesNotContain(followUp, evt => evt.EventJson.Contains("Automatic compaction is paused", StringComparison.Ordinal));
            Assert.Single(model.SummaryInputs);
            await SendTurnAsync(fixture.Services, session, "Continue after the pause write recovers.");
            Assert.Single(model.SummaryInputs);
            Assert.True(fixture.Services.GetRequiredService<MafSessionStore>().ReadContext(session, config.GetCurrent().Memory).AutoSuspended);
        }
        finally
        {
            pending.TrySetResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "Too late.")));
        }
    }

    [Theory]
    [InlineData("ollama", 32_000, 13, 6)]
    [InlineData("ollama", 32_000, 0, 1)]
    [InlineData("openai", 256_000, 0, 6)]
    public async Task AutomaticCompactionSucceedsWithLocalAndLargeCloudWindows(string providerType, int window, int delaySeconds, int requestLimit)
    {
        var config = new CompactionConfiguration { Window = window, ProviderType = providerType, RequestLimit = requestLimit };
        var model = new CompactionModel { MaxSummaryBytes = 3 * window, SummaryDelay = TimeSpan.FromSeconds(delaySeconds) };
        var (host, session, token) = await StartChatAsync(config, model, AIFunctionFactory.Create(() => "done", "example"));
        await using var fixture = host;
        var ct = TestContext.Current.CancellationToken;
        var older = new string('x', window * 2 + 1000);
        ChatMessage[] messages = [
            new(ChatRole.User, older), new(ChatRole.Assistant, "Earlier reply."),
            new(ChatRole.User, older), new(ChatRole.Assistant, "Second earlier reply."),
            new(ChatRole.User, "Retained user exchange."), new(ChatRole.Assistant, "Retained reply."),
            new(ChatRole.User, "Newest user exchange."), new(ChatRole.Assistant, "Newest reply."),
        ];
        var snapshot = new JsonObject
        {
            ["stateBag"] = new JsonObject
            {
                ["InMemoryChatHistoryProvider"] = new JsonObject
                {
                    ["messages"] = JsonSerializer.SerializeToNode(messages, KautukaJsonContext.Default.ChatMessageArray),
                },
            }
        };
        var maf = fixture.Services.GetRequiredService<MafSessionStore>();
        await maf.SaveAsync(session.Id, session.TargetId, "agent", JsonSerializer.SerializeToElement(snapshot, KautukaJsonContext.Default.JsonObject), ct);
        var events = await SendTurnAsync(fixture.Services, session, "Continue with the retained context.");
        using var usage = await fixture.SendJsonAsync(HttpMethod.Get, $"/api/sessions/{session.Id}/context-usage", null, token);
        Assert.Equal(window, usage.RootElement.GetProperty("windowTokens").GetInt32());
        if (requestLimit == 1)
        {
            Assert.Single(model.SummaryInputs);
            Assert.DoesNotContain(model.LastRequest, IsMarkedSummary);
            Assert.Contains(events, evt => evt.EventJson.Contains("reached its summary request limit", StringComparison.Ordinal));
            Assert.True(usage.RootElement.GetProperty("autoSuspended").GetBoolean());
        }
        else
        {
            Assert.Contains(model.LastRequest, IsMarkedSummary);
            Assert.InRange(model.SummaryInputs.Count, 1, 3);
            Assert.Contains(events, evt => evt.EventJson.Contains("Session compacted.", StringComparison.Ordinal));
            Assert.DoesNotContain(events, evt => evt.EventJson.Contains("This reply is using the existing history.", StringComparison.Ordinal));
            Assert.DoesNotContain(events, evt => evt.EventJson.Contains("Automatic compaction is paused", StringComparison.Ordinal));
            Assert.False(usage.RootElement.GetProperty("autoSuspended").GetBoolean());
        }
    }

    [Fact]
    public async Task PreCounterConversationCompactsOnItsFirstTurnAfterRestart()
    {
        var config = new CompactionConfiguration { SeparateSummaryModel = true };
        var model = new CompactionModel();
        var (host, session, token) = await StartChatAsync(config, model, AIFunctionFactory.Create(() => "done", "example"));
        await using var fixture = host;
        for (int i = 0; i < 4; i++)
            await SendTurnAsync(fixture.Services, session, $"Saved exchange {i}." + (i < 2 ? new string('x', 9000) : ""));
        var ct = TestContext.Current.CancellationToken;
        await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(fixture.Services.GetRequiredService<KautukaDatabase>().ConnectionString))
        {
            await connection.OpenAsync(ct);
            using var command = connection.CreateCommand();
            command.CommandText = "DROP TABLE maf_session_context; DELETE FROM system_settings WHERE key = $marker";
            command.Parameters.AddWithValue("$marker", GatewayStartupMaintenance.ContextMarker);
            await command.ExecuteNonQueryAsync(ct);
        }
        await fixture.RestartAsync();
        // Force compaction with older history while leaving room for instructions and the retained turns.
        config.Window = 4200;
        using var usage = await fixture.SendJsonAsync(HttpMethod.Get, $"/api/sessions/{session.Id}/context-usage", null, token);
        Assert.True(usage.RootElement.GetProperty("estimatedTokens").GetInt32() > config.Window);
        await SendTurnAsync(fixture.Services, session, "Continue right after the upgrade.");
        Assert.NotEmpty(model.SummaryInputs);
        Assert.Contains(model.LastRequest, IsMarkedSummary);
    }

    [Fact]
    public async Task StartupMaintenanceRetriesAnIncompletePassWithoutRestarting()
    {
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var logs = new ContextBackfillLoggerProvider(() => failed.TrySetResult());
        var (host, session, token) = await StartChatAsync(new CompactionConfiguration(), new CompactionModel(),
            AIFunctionFactory.Create(() => "done", "example"), logs: logs);
        await using var fixture = host;
        var ct = TestContext.Current.CancellationToken;
        await fixture.Services.GetRequiredService<GatewayStartupMaintenance>().ExecuteTask!.WaitAsync(ct);
        await SendTurnAsync(fixture.Services, session, "Saved history for the upgrade.");

        var database = fixture.Services.GetRequiredService<KautukaDatabase>();
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection(database.ConnectionString);
        await connection.OpenAsync(ct);
        using var command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM maf_session_context WHERE session_id = $session;
            DELETE FROM system_settings WHERE key = $marker;
            CREATE TRIGGER reject_backfill BEFORE INSERT ON maf_session_context
            BEGIN SELECT RAISE(ABORT, 'maintenance temporarily unavailable'); END;
            """;
        command.Parameters.AddWithValue("$session", session.Id);
        command.Parameters.AddWithValue("$marker", GatewayStartupMaintenance.ContextMarker);
        await command.ExecuteNonQueryAsync(ct);

        using var configuration = new ConfigurationManager
        {
            ["Kautuka:StartupMaintenance:StartupWaitMilliseconds"] = "0",
            ["Kautuka:StartupMaintenance:RetryDelaySeconds"] = "1",
        };
        using var maintenance = new GatewayStartupMaintenance(database, fixture.Services.GetRequiredService<IAgentDefinitionStore>(),
            configuration, TimeProvider.System, fixture.Services.GetRequiredService<ILogger<GatewayStartupMaintenance>>());
        await maintenance.StartAsync(ct);
        try
        {
            await failed.Task.WaitAsync(TimeSpan.FromSeconds(8), ct);
            Assert.False(maintenance.ExecuteTask!.IsCompleted);
            command.Parameters.Clear();
            command.CommandText = "DROP TRIGGER reject_backfill";
            await command.ExecuteNonQueryAsync(ct);
            await maintenance.ExecuteTask.WaitAsync(TimeSpan.FromSeconds(8), ct);
        }
        finally
        {
            await maintenance.StopAsync(ct);
        }
        using var usage = await fixture.SendJsonAsync(HttpMethod.Get, $"/api/sessions/{session.Id}/context-usage", null, token);
        Assert.True(usage.RootElement.GetProperty("estimatedTokens").GetInt32() > 0);
    }

    [Fact]
    public async Task UpgradeStartsAndMeasuresLaterSessionsWhenOneSavedHistoryCannotBeRead()
    {
        using var unblockRepair = new ManualResetEventSlim(false);
        var repairReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var logs = new ContextBackfillLoggerProvider(() =>
        {
            repairReached.TrySetResult();
            unblockRepair.Wait(TimeSpan.FromSeconds(20));
        });
        var (host, session, token) = await StartChatAsync(new CompactionConfiguration(), new CompactionModel(),
            AIFunctionFactory.Create(() => "done", "example"), logs: logs,
            configureServices: services => services.PostConfigure<HealthCheckServiceOptions>(options =>
                options.Registrations.Remove(options.Registrations.Single(check => check.Name == "credentialshost-ready"))));
        await using var fixture = host;
        var store = fixture.Services.GetRequiredService<IGatewaySessionStore>();
        var earlier = store.EnsureSession("agent", "helper", "test-backfill-1", session.OwnerUserId);
        var unreadable = store.EnsureSession("agent", "helper", "test-backfill-2", session.OwnerUserId);
        var later = store.EnsureSession("agent", "helper", "test-backfill-3", session.OwnerUserId);
        foreach (var saved in new[] { earlier, unreadable, later })
            await SendTurnAsync(fixture.Services, saved, "Save an exchange before the upgrade.");

        var ct = TestContext.Current.CancellationToken;
        await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(fixture.Services.GetRequiredService<KautukaDatabase>().ConnectionString))
        {
            await connection.OpenAsync(ct);
            using var command = connection.CreateCommand();
            // Valid JSON that cannot be measured as typed chat history.
            command.CommandText = """
                UPDATE maf_sessions
                SET stateJson = '{"stateBag":{"InMemoryChatHistoryProvider":{"messages":[null]}}}'
                WHERE session_id = $sid
                """;
            command.Parameters.AddWithValue("$sid", unreadable.Id);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(ct));

            command.Parameters.Clear();
            command.CommandText = "DROP TABLE maf_session_context; DELETE FROM system_settings WHERE key = $marker";
            command.Parameters.AddWithValue("$marker", GatewayStartupMaintenance.ContextMarker);
            await command.ExecuteNonQueryAsync(ct);
        }

        var startup = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await fixture.RestartAsync().WaitAsync(TimeSpan.FromSeconds(12), ct);
            Assert.True(startup.Elapsed < TimeSpan.FromSeconds(12));
            await repairReached.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            using var response = await fixture.Client.GetAsync(new Uri("/health", UriKind.Relative), ct);
            Assert.True(response.IsSuccessStatusCode);
            Assert.False(fixture.Services.GetRequiredService<GatewayStartupMaintenance>().ExecuteTask!.IsCompleted);
        }
        finally
        {
            unblockRepair.Set();
        }
        await fixture.Services.GetRequiredService<GatewayStartupMaintenance>().ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(8), ct);

        foreach (var saved in new[] { earlier, later })
        {
            using var usage = await fixture.SendJsonAsync(HttpMethod.Get, $"/api/sessions/{saved.Id}/context-usage", null, token);
            Assert.True(usage.RootElement.GetProperty("estimatedTokens").GetInt32() > 0);
        }
        using var unknown = await fixture.SendJsonAsync(HttpMethod.Get, $"/api/sessions/{unreadable.Id}/context-usage", null, token);
        Assert.Equal(JsonValueKind.Null, unknown.RootElement.GetProperty("estimatedTokens").ValueKind);
        Assert.Contains(unreadable.Id, Assert.Single(logs.Warnings), StringComparison.Ordinal);

        startup.Restart();
        await fixture.RestartAsync().WaitAsync(TimeSpan.FromSeconds(8), ct);
        Assert.True(startup.Elapsed < TimeSpan.FromSeconds(8));
        Assert.True(fixture.Services.GetRequiredService<GatewayStartupMaintenance>().ExecuteTask!.IsCompletedSuccessfully);
        Assert.Single(logs.Warnings);
    }

    private sealed class ContextBackfillLoggerProvider(Action? onUnreadable = null) : ILoggerProvider
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Warnings { get; } = new();

        public ILogger CreateLogger(string categoryName) => new Capture(Warnings, onUnreadable);

        public void Dispose() { }

        private sealed class Capture(System.Collections.Concurrent.ConcurrentQueue<string> warnings, Action? onUnreadable) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (IsEnabled(logLevel) && eventId.Name == "HistoryUnreadable")
                {
                    warnings.Enqueue(formatter(state, exception));
                    onUnreadable?.Invoke();
                }
            }
        }
    }

    [Fact]
    public async Task UsageAndTranscriptWritesDoNotDeserializeSavedMafHistory()
    {
        var config = new CompactionConfiguration { UseDefaultWindow = true };
        var model = new CompactionModel();
        var (host, session, token) = await StartChatAsync(config, model, AIFunctionFactory.Create(() => "done", "example"));
        await using var fixture = host;
        await SendTurnAsync(fixture.Services, session, "Make a saved estimate.");
        var ct = TestContext.Current.CancellationToken;
        string url = $"/api/sessions/{session.Id}/context-usage";
        using var measured = await fixture.SendJsonAsync(HttpMethod.Get, url, null, token);
        Assert.Equal(CompactionConfiguration.SummaryFallbackWindow, measured.RootElement.GetProperty("windowTokens").GetInt32());
        Assert.Equal(80, measured.RootElement.GetProperty("thresholdPercent").GetInt32());
        var database = fixture.Services.GetRequiredService<KautukaDatabase>();
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection(database.ConnectionString);
        await connection.OpenAsync(ct);
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE maf_sessions SET stateJson = 'unreadable' WHERE session_id = $sid";
        command.Parameters.AddWithValue("$sid", session.Id);
        Assert.Equal(1, await command.ExecuteNonQueryAsync(ct));
        using var cached = await fixture.SendJsonAsync(HttpMethod.Get, url, null, token);
        Assert.Equal(measured.RootElement.GetProperty("estimatedTokens").GetInt32(), cached.RootElement.GetProperty("estimatedTokens").GetInt32());

        command.CommandText = "DELETE FROM maf_session_context WHERE session_id = $sid";
        Assert.Equal(1, await command.ExecuteNonQueryAsync(ct));
        var stores = fixture.Services.GetRequiredService<IGatewaySessionStore>();
        var recorded = stores.AppendUserMessage(session.Id, new GatewayMessage("recorded-after-corruption", "user",
            "Keep this transcript message.", DateTimeOffset.UtcNow.ToString("O"), false, null, null));
        Assert.Contains(recorded.Messages, message => message.Id == "recorded-after-corruption");
        using var unknown = await fixture.SendJsonAsync(HttpMethod.Get, url, null, token);
        Assert.Equal(JsonValueKind.Null, unknown.RootElement.GetProperty("estimatedTokens").ValueKind);
    }

    [Fact]
    public async Task AttachmentAwareCompactionUsesBoundedTextOnlyWorkingNotes()
    {
        using var directory = new ObservationDirectory();
        var config = new CompactionConfiguration { Window = 8000, SeparateSummaryModel = true };
        var model = new CompactionModel { MaxSummaryBytes = CompactionConfiguration.SummaryFallbackWindow * 3 };
        string toolResult = "RESULT_START " + new string('x', 15500) + " RESULT_END";
        var (host, session, token) = await StartChatAsync(config, model, AIFunctionFactory.Create((string key) => toolResult, "lookup"), directory.Root);
        await using var fixture = host;
        var ct = TestContext.Current.CancellationToken;
        var assets = fixture.Services.GetRequiredService<IConversationAssetStore>();
        string commandPath = $"/api/narad/v1/agents/helper/sessions/{session.Id}/messages";
        using var noOp = await fixture.SendJsonAsync(HttpMethod.Post, commandPath, new { message = "/compact" }, token);
        Assert.Contains("Start a new conversation", noOp.RootElement.GetProperty("detail").GetString(), StringComparison.Ordinal);
        using var photo = new MemoryStream(new byte[900_000]);
        var uploaded = await assets.CreateUploadAsync(session.Id, session.OwnerUserId,
            new AssetUploadCommand("photo.png", "image/png", photo.Length, "userUpload", "inlinePreview", photo), ct);
        await SendTurnAsync(fixture.Services, session, "I need the report by Friday.", uploaded.Id);
        await SendTurnAsync(fixture.Services, session, "lookup value");
        await SendTurnAsync(fixture.Services, session, "Keep this reply.");
        await SendTurnAsync(fixture.Services, session, "Keep the recent photo.", uploaded.Id);
        Assert.Contains(model.LastRequest, message => message.Contents.OfType<DataContent>().Any(data => data.Data.Length == photo.Length));
        Assert.Equal(0, model.Summaries);

        var maf = fixture.Services.GetRequiredService<MafSessionStore>();
        JsonNode snapshot = JsonNode.Parse((await maf.LoadAsync(session.Id, ct))!.Value.GetRawText())!;
        var messages = snapshot["stateBag"]!["InMemoryChatHistoryProvider"]!["messages"]!.AsArray();
        var system = new ChatMessage(ChatRole.System, "private-helper-instruction");
        var pdf = new ChatMessage(ChatRole.User, [
            new TextContent("Extracted worksheet text"),
            new DataContent("%PDF-1.7 /Type /Pages /Count 3 /Type /Page /Type /Page /Type /Page"u8.ToArray(), "application/pdf") { Name = "document.pdf" },
        ]);
        messages.Insert(0, JsonSerializer.SerializeToNode(system, KautukaJsonContext.Default.ChatMessage));
        messages.Insert(1, JsonSerializer.SerializeToNode(pdf, KautukaJsonContext.Default.ChatMessage));
        await maf.SaveAsync(session.Id, session.TargetId, "agent", JsonSerializer.SerializeToElement(snapshot, KautukaJsonContext.Default.JsonNode), ct);

        using var usage = await fixture.SendJsonAsync(HttpMethod.Get, $"/api/sessions/{session.Id}/context-usage", null, token);
        Assert.InRange(usage.RootElement.GetProperty("estimatedTokens").GetInt32(), 4300, 16000);
        var memory = config.GetCurrent().Memory;
        Assert.Equal(24 + SessionContextEstimator.EstimateTextTokens("Extracted worksheet text") + 3 * memory.CompactionPdfPageTokens,
            SessionContextEstimator.EstimateMessageTokens(pdf, memory));

        model.FailAfterSummaries = 1;
        config.Window = 4000;
        var events = await SendTurnAsync(fixture.Services, session, "Continue after the failed compact.");
        Assert.Equal(1, model.Summaries);
        Assert.Contains(events, item => item.EventType == Narad.Contracts.NaradEventTypes.MessageTextDelta
            && item.EventJson.Contains("Try a different compaction model", StringComparison.Ordinal));
        Assert.Contains(model.LastRequest, message => message.Text.StartsWith("I need the report by Friday.", StringComparison.Ordinal));
        Assert.DoesNotContain(model.LastRequest, IsMarkedSummary);
        int summaryCallsAfterFailure = model.SummaryInputs.Count;
        await fixture.RestartAsync();
        events = await SendTurnAsync(fixture.Services, session, "Continue without retrying.", uploaded.Id);
        Assert.Equal(summaryCallsAfterFailure, model.SummaryInputs.Count);
        Assert.DoesNotContain(events, item => item.EventJson.Contains("Automatic compaction is paused", StringComparison.Ordinal));

        using var failed = await fixture.SendAsync(HttpMethod.Post, commandPath, new { message = "/compact" }, token);
        Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        Assert.Contains("Advanced settings", await failed.Content.ReadAsStringAsync(ct), StringComparison.Ordinal);
        model.FailAfterSummaries = null;
        var compactor = fixture.Services.GetRequiredService<ISessionCompactionService>();
        int beforeManual = model.SummaryInputs.Count;
        Assert.Equal(CompactionStatus.Applied, (await compactor.CompactManualAsync(session.Id, ct)).Status);
        Assert.InRange(model.SummaryInputs.Count - beforeManual, 2, 4);
        var resumedStore = fixture.Services.GetRequiredService<MafSessionStore>();
        Assert.False(resumedStore.ReadContext(session, config.GetCurrent().Memory).AutoSuspended);
        string notesInput = string.Join("\n", model.SummaryInputs);
        Assert.Contains("I need the report by Friday.", notesInput, StringComparison.Ordinal);
        Assert.Contains("what the helper already told them", notesInput, StringComparison.Ordinal);
        Assert.Contains("document.pdf", notesInput, StringComparison.Ordinal);
        Assert.Contains("photo.png", notesInput, StringComparison.Ordinal);
        Assert.Contains("RESULT_START", notesInput, StringComparison.Ordinal);
        Assert.Contains("RESULT_END", notesInput, StringComparison.Ordinal);
        Assert.Contains("[omitted ", notesInput, StringComparison.Ordinal);
        Assert.DoesNotContain("private-helper-instruction", notesInput, StringComparison.Ordinal);
        const string checker = "Next model request after summary.";
        config.Window = 100_000;
        await SendTurnAsync(fixture.Services, session, checker);
        Assert.Single(model.LastRequest, IsMarkedSummary);
        Assert.Contains(model.LastRequest, message => message.Contents.OfType<DataContent>().Any(data => data.Data.Length == photo.Length));
    }

    [Fact]
    public async Task StableReleaseSummaryAndPendingApprovalResumeAfterUpgrade()
    {
        var config = new CompactionConfiguration { SeparateSummaryModel = true };
        var model = new CompactionModel();
        int calls = 0;
        AIFunction tool = new ApprovalRequiredAIFunction(AIFunctionFactory.Create((string key) =>
        {
            Assert.Equal("invoice", key);
            calls++;
            return "Synthetic result approved.";
        }, "lookup"));
        string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "compaction-v0.1.27.zip");
        await using var fixture = await PersonaSettingsEndpointsTests.PersonaApiFixture.CreateAsync(services =>
        {
            services.AddSingleton<IPlatformConfigurationProvider>(config);
            services.AddSingleton(new KautukaAiClientFactory([new FakeProvider(model, config.ProviderType)], null!));
            services.AddSingleton<IAgentToolCatalog>(new Catalogue(tool));
            services.AddSingleton<IWorkspaceRuntimeTool>(new Workspace());
            services.AddSingleton<IModelCapabilityService>(new Capabilities());
            services.AddSingleton<IAgentExecutionReadinessService>(new Ready());
        }, databaseFixture: path);
        var ct = TestContext.Current.CancellationToken;
        var state = fixture.Services.GetRequiredService<GatewayState>();
        var session = Assert.Single(state.Sessions.Values);
        Assert.True(session.Compacted);
        Assert.NotEmpty(session.CompactSummary!);
        var maf = fixture.Services.GetRequiredService<MafSessionStore>();
        Assert.True(maf.ReadContext(session, config.GetCurrent().Memory).EstimatedTokens > 100);

        var approvals = fixture.Services.GetRequiredService<IGatewayApprovalStore>();
        var approval = Assert.Single(approvals.ListBySession(session.Id));
        Assert.Equal("stable-fixture-call", approval.ToolCallId);
        Assert.Null(approval.Decision);
        var compactor = fixture.Services.GetRequiredService<ISessionCompactionService>();
        var refusal = await compactor.CompactManualAsync(session.Id, ct);
        Assert.Equal(CompactionStatus.Busy, refusal.Status);
        Assert.Contains("Answer the pending approval", refusal.Message, StringComparison.Ordinal);

        config.Window = 100;
        await SendTurnAsync(fixture.Services, session, "A new message while the previous approval waits.");
        Assert.Empty(model.SummaryInputs);
        Assert.Contains(model.LastRequest, message => IsMarkedSummary(message)
            && message.Text.Contains("invoice decision", StringComparison.Ordinal));
        Assert.Equal(0, calls);
        ThreadCommandResult answered = await ResolveExactApprovalAsync(fixture.Services, session, approval.Id, true);
        Assert.Equal(ThreadCommandStatus.Accepted, answered.Status);
        await WaitForExactApprovalRunAsync(fixture.Services, approval.Id);
        Assert.Equal(1, calls);
        Assert.NotNull(approvals.GetToolExecutionResult(approval.Id));
        Assert.Equal(ThreadCommandStatus.AlreadyApplied,
            (await ResolveExactApprovalAsync(fixture.Services, session, approval.Id, true)).Status);
        Assert.Equal(1, calls);
        Assert.Equal(CompactionStatus.Applied, (await compactor.CompactManualAsync(session.Id, ct)).Status);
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
        Assert.Equal(CompactionStatus.Applied, (await compactor.CompactManualAsync(session.Id, ct)).Status);
        int summariesBeforeApproval = model.Summaries;
        await SendTurnAsync(fixture.Services, session, "lookup value");
        // Restore the previous registry layout. The MAF and approval serializers are unchanged.
        await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(fixture.Services.GetRequiredService<KautukaDatabase>().ConnectionString))
        {
            await connection.OpenAsync(ct);
            using var command = connection.CreateCommand();
            command.CommandText = "DROP TABLE maf_session_context; DELETE FROM system_settings WHERE key = $marker";
            command.Parameters.AddWithValue("$marker", GatewayStartupMaintenance.ContextMarker);
            await command.ExecuteNonQueryAsync(ct);
        }
        await fixture.RestartAsync();
        compactor = fixture.Services.GetRequiredService<ISessionCompactionService>();
        var approvals = fixture.Services.GetRequiredService<IGatewayApprovalStore>();
        var pending = Assert.Single(approvals.ListBySession(session.Id));
        Assert.Contains("approval", (await compactor.CompactManualAsync(session.Id, ct)).Message, StringComparison.Ordinal);
        config.Window = 1;
        using var usage = await fixture.SendJsonAsync(HttpMethod.Get, $"/api/sessions/{session.Id}/context-usage", null, token);
        Assert.True(usage.RootElement.GetProperty("estimatedTokens").GetInt32() > config.Window);
        await SendTurnAsync(fixture.Services, session, "another message while waiting");
        Assert.Equal(summariesBeforeApproval, model.Summaries);
        Assert.Equal(0, invocations);
        Assert.True(approvals.Resolve(pending.Id, true, null, session.OwnerUserId, "browser"));
        var chat = fixture.Services.GetRequiredService<IChatGatewayService>();
        var decision = new ToolApprovalResponseInfo(pending.Id, pending.ToolCallId, pending.ToolName, pending.ArgumentsJson, true, null, RunId: pending.RunId);
        await foreach (var item in chat.StreamChatWithApprovalAsync("agent", "helper", session.Id, decision, session.OwnerUserId, cancellationToken: ct))
            Assert.NotEqual(Narad.Contracts.NaradEventTypes.RunError, item.EventType);
        Assert.Equal(1, invocations);
        Assert.Equal(CompactionModel.CallId, pending.ToolCallId);
        Assert.Contains(model.LastRequest, IsMarkedSummary);
        config.Window = 100_000;
        Assert.Equal(CompactionStatus.Applied, (await compactor.CompactManualAsync(session.Id, ct)).Status);
    }
}
