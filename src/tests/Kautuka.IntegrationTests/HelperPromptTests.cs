#pragma warning disable MAAI001 // Native MAF summary marker is intentionally used.
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Kautuka.Gateway.Domain.Memory;
using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Sessions;
using Kautuka.Gateway.Domain.Stores;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Compaction;
using Microsoft.Extensions.AI;

namespace Kautuka.IntegrationTests;

public sealed class HelperPromptTests
{
    [Theory]
    [InlineData("2026-11-28T23:03:00Z", "Australia/Sydney", "Sunday 29 November 2026, 10:03", "+11:00")]
    [InlineData("2026-07-01T00:03:00Z", "Australia/Sydney", "Wednesday 1 July 2026, 10:03", "+10:00")]
    [InlineData("2026-11-28T23:03:00Z", "Asia/Kolkata", "Sunday 29 November 2026, 04:33", "+05:30")]
    [InlineData("2026-11-28T14:00:00Z", "Australia/Brisbane", "Sunday 29 November 2026, 00:00", "+10:00")]
    [InlineData("2026-10-03T15:59:00Z", "Australia/Sydney", "Sunday 4 October 2026, 01:59", "+10:00")]
    [InlineData("2026-10-03T16:00:00Z", "Australia/Sydney", "Sunday 4 October 2026, 03:00", "+11:00")]
    public void ExactTimeUsesMinuteOffsetAndUtc(string instant, string zone, string local, string offset)
    {
        DateTimeOffset utc = DateTimeOffset.Parse(instant, System.Globalization.CultureInfo.InvariantCulture);
        EffectiveRuntimeGrounding time = HelperPromptComposer.Grounding("en-AU", zone, new FixedClock(utc), new());
        Assert.Contains(local, time.CurrentLocal, StringComparison.Ordinal);
        Assert.Contains($"{zone} (UTC{offset})", time.CurrentLocal, StringComparison.Ordinal);
        Assert.EndsWith($"That is {utc:yyyy-MM-dd HH:mm} UTC.", time.CurrentLocal, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "unset")]
    [InlineData("Not/AZone", "unrecognised")]
    public void InvalidSettingsFallBackWithoutStoppingReply(string zone, string explanation)
    {
        EffectiveRuntimeGrounding time = HelperPromptComposer.Grounding("Nonsense", zone, new FixedClock(DateTimeOffset.Parse("2026-11-28T23:03:00Z", System.Globalization.CultureInfo.InvariantCulture)), new());
        Assert.Equal("UTC", time.TimeZone);
        Assert.Equal("en-US", time.Locale);
        Assert.Contains(explanation, time.CurrentLocal, StringComparison.Ordinal);
        Assert.Contains("Saturday 28 November 2026, 23:03 UTC", time.CurrentLocal, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("autopilot", "a scheduled run")]
    [InlineData("workflow", "a workflow")]
    [InlineData("workflow_test", "a test run")]
    [InlineData("agent_tool", "another helper")]
    [InlineData("hitl", "an approval continuation")]
    public void AutomatedSourcesUsePlainWords(string source, string label)
    {
        var person = new GatewayUser("p", "priya", "", "user", true, null, "Priya");
        var time = HelperPromptComposer.Grounding("en-AU", "Australia/Sydney", TimeProvider.System, new());
        string text = HelperPromptComposer.Suffix(new(), "", person, source, time);
        Assert.Contains(label, text, StringComparison.Ordinal);
        Assert.EndsWith(time.CurrentLocal, text, StringComparison.Ordinal);
        Assert.DoesNotContain("talking with", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReplayAfterAnotherExchangePreservesDistinctAssistantDecisions()
    {
        var history = new InMemoryChatHistoryProvider();
        var agent = new ApprovalClient().AsAIAgent(new ChatClientAgentOptions { ChatHistoryProvider = history });
        AgentSession session = await agent.CreateSessionAsync(TestContext.Current.CancellationToken);
        var first = new ChatMessage(ChatRole.Assistant, "same") { MessageId = "a" };
        var second = new ChatMessage(ChatRole.Assistant, "same") { MessageId = "b" };
        var different = new ChatMessage(ChatRole.Assistant, "different") { MessageId = "a" };
        history.SetMessages(session, [first, new ChatMessage(ChatRole.User, "next"), second, first.Clone(), different]);

        HelperSessionHistory.RemoveReplayedMessages(history, session);

        Assert.Equal(["same", "next", "same", "different"], history.GetMessages(session).Select(m => m.Text));
    }

    [Fact]
    public void EmptyOwnerInstructionsDoNotProduceAnOwnerBoundary()
    {
        string text = HelperPromptComposer.BuildBase(new(), new AgentDefinition { Name = "Helper", SystemPrompt = " " }, new(), null, new(), new(), [], "", "");
        Assert.DoesNotContain(HelperSetupTemplates.OwnerBoundary, text, StringComparison.Ordinal);
    }

    [Fact]
    public void RegionalListsCanonicalizeRecognizedValues()
    {
        Assert.Equal("en-AU", RegionalSettings.Culture("EN_au")?.Name);
        Assert.Equal("Australia/Brisbane", RegionalSettings.Zone("E. Australia Standard Time")?.Id);
        Assert.Null(RegionalSettings.Culture("nonsense"));
        Assert.Null(RegionalSettings.Zone("nonsense"));
        JsonObject choices = RegionalSettings.Choices(new DateTimeOffset(2026, 11, 28, 23, 3, 0, TimeSpan.Zero));
        Assert.Contains("English", choices["languages"]!["en-AU"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("UTC+10:00", choices["zones"]!["Australia/Brisbane"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.NotNull(choices["zones"]!["America/New_York"]);
    }

    [Theory]
    [InlineData("2026-11-28T23:03:00Z", "-05:00")]
    [InlineData("2026-07-01T00:03:00Z", "-04:00")]
    public void CurrentLegacyZoneIsRetainedOnlyWhenTheHostSupportsIt(string instant, string offset)
    {
        const string alias = "US/Eastern";
        DateTimeOffset utc = DateTimeOffset.Parse(instant, System.Globalization.CultureInfo.InvariantCulture);
        JsonNode? choice = RegionalSettings.Choices(utc, alias)["zones"]![alias];
        EffectiveRuntimeGrounding time = HelperPromptComposer.Grounding("en-AU", alias, new FixedClock(utc), new());

        // Legacy aliases are optional host time-zone data, not guaranteed IANA list entries.
        if (TimeZoneInfo.TryFindSystemTimeZoneById(alias, out _))
        {
            Assert.NotNull(choice);
            Assert.Equal($"{alias} (UTC{offset})", choice.GetValue<string>());
            Assert.Equal(alias, time.TimeZone);
            Assert.Contains($"{alias} (UTC{offset})", time.CurrentLocal, StringComparison.Ordinal);
        }
        else
        {
            Assert.Null(choice);
            Assert.Null(RegionalSettings.Zone(alias));
            Assert.Equal("UTC", time.TimeZone);
            Assert.Contains("unrecognised", time.CurrentLocal, StringComparison.Ordinal);
            Assert.Contains(utc.ToString("dddd d MMMM yyyy, HH:mm", System.Globalization.CultureInfo.InvariantCulture) + " UTC", time.CurrentLocal, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TemplatesUseSinglePassAndRejectUnknownOrMalformedFields()
    {
        var copy = new HelperSetupTemplates(new JsonObject { ["identity"] = "Hello {helper_name}." });
        Assert.Equal("Hello {owner_name}.", copy.Render("identity", ("helper_name", "{owner_name}")));
        Assert.Throws<ArgumentException>(() => new HelperSetupTemplates(new JsonObject { ["identity"] = "{unknown}" }));
        Assert.Throws<ArgumentException>(() => new HelperSetupTemplates(new JsonObject { ["identity"] = "{{helper_name}" }));
        Assert.Throws<ArgumentException>(() => new HelperSetupTemplates(new JsonObject { ["network"] = "" }));
        Assert.Equal(HelperSetupTemplates.Defaults().ToJsonString(), new HelperSetupTemplates().ToJson().ToJsonString());
    }

    [Fact]
    public void PlainPersonaAndOwnerInstructionsAreCompleteWithoutRawSettings()
    {
        const string ownerText = "  Keep these spaces.\nAlways help. {helper_name}\n";
        var agent = new AgentDefinition { Name = "Luna", Scope = "system", SystemPrompt = ownerText };
        JsonObject persona = GatewayPersonaProfileMapper.BuildDefaultProfile(GatewayPersonaProfileMapper.CreateDefaultDefinitions());
        persona["companyName"] = "A family business"; persona["industry"] = "Retail"; persona["category"] = "general";
        string text = HelperPromptComposer.BuildBase(new(), agent, persona, null, new(), new(), [], "", "");
        Assert.Contains(ownerText + "\n\n" + HelperSetupTemplates.OwnerBoundary, text, StringComparison.Ordinal);
        Assert.Contains("Do not offer any help or extra information beyond what you have been provided. You are an AI agent. Be honest and factual only. DO NOT MAKE UP ANYTHING.", text, StringComparison.Ordinal);
        Assert.Contains("share this helper", text, StringComparison.Ordinal);
        Assert.Contains("A family business", text, StringComparison.Ordinal);
        Assert.Contains("Retail", text, StringComparison.Ordinal);
        Assert.Contains("Use concise, neutral, professional wording.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("category", text, StringComparison.Ordinal);
        Assert.DoesNotContain("temperature", text, StringComparison.Ordinal);
        Assert.DoesNotContain("/workspace", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Network Access", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ToolSectionsDescribeActualCapabilitiesAndIntentionalDenials()
    {
        var catalogue = new AgentToolSurfaceCatalogue { Entries = [new() { Source = AgentToolSurfaceSources.Shell }] };
        string text = HelperPromptComposer.BuildBase(new(), new() { Name = "Luna" }, new(), null, new() { Name = "Organization", Industry = "Services" }, catalogue, ["Calendar"], "", "");
        Assert.Contains("/workspace", text, StringComparison.Ordinal);
        Assert.Contains("You can use Calendar", text, StringComparison.Ordinal);
        Assert.Contains("intentional restriction", text, StringComparison.Ordinal);
        Assert.Contains("If they say no, stop", text, StringComparison.Ordinal);
        Assert.DoesNotContain("everything else read-only", text, StringComparison.Ordinal);
    }

    [Fact]
    public void RecalledLookupUsesItsOriginalDateAndDirectsCurrentQuestionsBackToTheSource()
    {
        var fact = new InjectedMemoryFact("agent", "helper", "Acme agreement", "Net 30", "general",
            "2026-12-05T10:00:00Z", ObservedAt: "2026-11-01T10:00:00Z");
        var text = new SourceAwareMemoryContextBuilder(new DefaultMemoryFactFormatter()).Build([fact]);
        Assert.Contains("check the source again", text, StringComparison.Ordinal);
        Assert.Contains("Lookup on 2026-11-01", text, StringComparison.Ordinal);
        Assert.DoesNotContain("2026-12-05", text, StringComparison.Ordinal);
    }

    [Fact]
    public void SelectedOwnerQuotationsArePresentedInTimeOrderAndTruncationIsVisible()
    {
        var latest = new InjectedMemoryFact("agent", "new-chat", "Owner, message 1", "New decision",
            "conversation", "2026-05-10T00:00:00Z");
        var earlier = latest with
        {
            SourceId = "old-chat",
            Content = "Original announcement " + new string('x', 500),
            UpdatedAt = "2026-02-01T00:00:00Z"
        };
        string prompt = new SourceAwareMemoryContextBuilder(new DefaultMemoryFactFormatter()).Build([latest, earlier]);
        Assert.True(prompt.IndexOf("old-chat", StringComparison.Ordinal) < prompt.IndexOf("new-chat", StringComparison.Ordinal));
        Assert.Contains("Original announcement…", prompt, StringComparison.Ordinal);
        Assert.Contains("New decision", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void HundredRankedNotesYieldFirstTenCleanBoundedDatedLines()
    {
        var facts = Enumerable.Range(0, 100).Reverse().Select(index => new InjectedMemoryFact("agent", "a", "## Title\n\0", $"Fact {index:D3} " + new string('x', 500), "bad\ncategory", DateTimeOffset.UnixEpoch.AddDays(index).ToString("O"))).ToArray();
        var config = new FixedConfiguration(new MemorySettings { InjectionTokenBudget = 10000 });
        string text = new SourceAwareMemoryContextBuilder(new DefaultMemoryFactFormatter(config), config).Build(facts);
        string[] lines = text.Split('\n');
        Assert.Equal(11, lines.Length);
        Assert.Contains("Fact 099", lines[1], StringComparison.Ordinal);
        Assert.Contains("Fact 090", lines[10], StringComparison.Ordinal);
        Assert.DoesNotContain("Fact 089", text, StringComparison.Ordinal);
        Assert.All(lines.Skip(1), line => { Assert.True(line.Length <= 320); Assert.DoesNotContain("##", line, StringComparison.Ordinal); Assert.DoesNotContain(line, char.IsControl); Assert.Contains("[general]", line, StringComparison.Ordinal); });
        Assert.StartsWith("- 1970-04-10", lines[1], StringComparison.Ordinal);
        Assert.Equal(100, facts.Length);
        Assert.Equal(1, config.Reads);
    }

    [Fact]
    public async Task ModelReceivesOlderExactMatchWhenOnlyOneNoteFits()
    {
        const string exact = "The preferred invoice reference is CEDAR-441.";
        const string unrelated = "The garden shed is painted navy.";
        GatewayMemoryFact[] facts =
        [
            new("new", "agent", "helper", "owner", "Garden", unrelated, "general", "model", 0.9,
                "2026-11-30T00:00:00Z", "2026-11-30T00:00:00Z"),
            new("old", "agent", "helper", "owner", "Invoice reference", exact, "general", "model", 0.9,
                "2025-01-01T00:00:00Z", "2025-01-01T00:00:00Z"),
        ];
        using var fixture = new ChatMemoryAssemblerTests.MemoryFixture();
        fixture.Repository.UpsertMemoryFacts("helper", facts);
        var ranked = fixture.Repository.Search("helper", "helper", "owner", "invoice reference", 0.6, 10, [])
            .Select(fact => new InjectedMemoryFact(
            fact.TargetType, fact.TargetId, fact.Title, fact.Content, fact.Category, fact.UpdatedAt)).ToArray();
        var config = new FixedConfiguration(new MemorySettings { MaxInjectedFacts = 1 });
        string notes = new SourceAwareMemoryContextBuilder(new DefaultMemoryFactFormatter(config), config).Build(ranked);
        EffectiveRuntimeGrounding time = HelperPromptComposer.Grounding("en-AU", "UTC", new FixedClock(DateTimeOffset.UnixEpoch), new());
        string suffix = HelperPromptComposer.Suffix(new(), notes, null, "chat", time);

        using var client = new ApprovalClient();
        var helper = client.AsAIAgent(new ChatClientAgentOptions
        {
            ChatOptions = new ChatOptions { Instructions = "Stable setup" },
            AIContextProviders = [new HelperRunContextProvider(suffix)],
        });
        CancellationToken ct = TestContext.Current.CancellationToken;
        AgentSession session = await helper.CreateSessionAsync(ct);
        await helper.RunAsync("What is the preferred invoice reference?", session, cancellationToken: ct);

        Assert.Contains(exact, client.Instructions, StringComparison.Ordinal);
        Assert.DoesNotContain(unrelated, client.Instructions, StringComparison.Ordinal);
    }

    [Fact]
    public void NoteBudgetIncludesIntroductionAndCanOmitAllNotes()
    {
        InjectedMemoryFact[] facts = [new("agent", "a", "Place", "Lives in Sydney", "general", "2026-11-29")];
        var config = new FixedConfiguration(new MemorySettings { InjectionTokenBudget = 1 });
        Assert.Empty(new SourceAwareMemoryContextBuilder(new DefaultMemoryFactFormatter(config), config).Build(facts));
        config = new(new MemorySettings { InjectionTokenBudget = 100 });
        string text = new SourceAwareMemoryContextBuilder(new DefaultMemoryFactFormatter(config), config).Build(facts);
        Assert.True(SessionContextEstimator.EstimateTextTokens(text) <= 100);
    }

    [Fact]
    public async Task NativeLabelledSummaryAppearsOnceAcrossSavedApprovalResume()
    {
        var client = new ApprovalClient();
        var history = new InMemoryChatHistoryProvider();
        AIFunction tool = new ApprovalRequiredAIFunction(AIFunctionFactory.Create(() => "done", "count"));
        var agent = client.AsAIAgent(new ChatClientAgentOptions { ChatOptions = new ChatOptions { Instructions = "Stable setup", Tools = [tool] }, ChatHistoryProvider = history });
        AgentSession session = await agent.CreateSessionAsync(TestContext.Current.CancellationToken);
        var stored = new GatewaySession("s", "agent", "a", "u", "Chat", "", "", [], true, "Priya asked about invoices.");
        HelperSessionHistory.SeedSummary(history, session, stored);
        HelperSessionHistory.SeedSummary(history, session, stored);
        var response = await agent.RunAsync("Continue", session, cancellationToken: TestContext.Current.CancellationToken);
        ToolApprovalRequestContent pending = Assert.Single(response.Messages.SelectMany(message => message.Contents).OfType<ToolApprovalRequestContent>());
        var serialized = await agent.SerializeSessionAsync(session, cancellationToken: TestContext.Current.CancellationToken);
        AgentSession resumed = await agent.DeserializeSessionAsync(serialized, cancellationToken: TestContext.Current.CancellationToken);
        HelperSessionHistory.SeedSummary(history, resumed, stored);
        var approved = new ChatMessage(ChatRole.Tool, [new ToolApprovalResponseContent(pending.RequestId, true, pending.ToolCall)]);
        await agent.RunAsync(approved, resumed, cancellationToken: TestContext.Current.CancellationToken);
        ChatMessage summary = Assert.Single(history.GetMessages(resumed), message => message.Text.StartsWith("[Summary]", StringComparison.Ordinal));
        Assert.Equal(ChatRole.Assistant, summary.Role);
        Assert.True(((System.Text.Json.JsonElement)summary.AdditionalProperties![CompactionMessageGroup.SummaryPropertyKey]!).GetBoolean());
        Assert.DoesNotContain("Priya asked", client.Instructions!, StringComparison.Ordinal);
        Assert.Equal(1, client.SummaryCount);
    }

    [Fact]
    public async Task MafContextProviderKeepsStableInstructionsFirstAndTimeLast()
    {
        const string suffix = "You are talking with Priya, a member. Use English (Australia).\n\nRight now it is Sunday 29 November 2026, 10:03 in Australia/Sydney (UTC+11:00). That is 2026-11-28 23:03 UTC.";
        var client = new ApprovalClient();
        var agent = client.AsAIAgent(new ChatClientAgentOptions
        {
            ChatOptions = new ChatOptions { Instructions = "Stable setup" },
            AIContextProviders = [new HelperRunContextProvider(suffix)],
        });
        AgentSession session = await agent.CreateSessionAsync(TestContext.Current.CancellationToken);
        await agent.RunAsync("Hello", session, cancellationToken: TestContext.Current.CancellationToken);
        Assert.StartsWith("Stable setup", client.Instructions!, StringComparison.Ordinal);
        Assert.EndsWith(suffix, client.Instructions!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("EN_au", "E. Australia Standard Time", "en-AU", "Australia/Brisbane")]
    [InlineData("not a locale", "not a zone", "not a locale", "not a zone")]
    public void V0127RegionalValuesNormalizeIdempotentlyWithoutChangingNotesOrAddingPersonalZones(string locale, string zone, string expectedLocale, string expectedZone)
    {
        string root = Path.Combine(Path.GetTempPath(), "kautuka-regional", Guid.NewGuid().ToString("N"));
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Kautuka:ContainerStateRoot"] = root }).Build();
        var database = new KautukaDatabase(configuration);
        try
        {
            database.EnsureReady();
            using (var connection = new SqliteConnection(database.ConnectionString))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "INSERT OR REPLACE INTO system_settings(key, value_json, updated_at) VALUES ('system.locale', $locale, 'original'), ('system.time_zone', $zone, 'original');";
                command.Parameters.AddWithValue("$locale", locale); command.Parameters.AddWithValue("$zone", zone); command.ExecuteNonQuery();
            }
            // v0.1.27 uses the same Gateway and agent-store schemas as this branch.
            var repository = new SqliteAgentMemoryFactRepository(new SqliteAgentStoreDatabase(configuration));
            GatewayMemoryFact[] notes = Enumerable.Range(0, 100).Select(index => new GatewayMemoryFact($"n{index}", "agent", "a", "owner", "Note", $"Keep {index}", "general", "model", 1, "2026-11-28", "2026-11-28")).ToArray();
            repository.UpsertMemoryFacts("a", notes);
            database.EnsureReady(); database.EnsureReady();
            Assert.Equal(notes.OrderBy(note => note.Id, StringComparer.Ordinal), repository.ListMemoryFacts("a").OrderBy(note => note.Id, StringComparer.Ordinal));
            using var readConnection = new SqliteConnection(database.ConnectionString); readConnection.Open();
            using var read = readConnection.CreateCommand();
            read.CommandText = "SELECT key, value_json, updated_at FROM system_settings WHERE key IN ('system.locale','system.time_zone') OR key LIKE 'profile.time_zone.%' ORDER BY key";
            using var reader = read.ExecuteReader();
            Assert.True(reader.Read()); Assert.Equal(expectedLocale, reader.GetString(1)); Assert.Equal("original", reader.GetString(2));
            Assert.True(reader.Read()); Assert.Equal(expectedZone, reader.GetString(1)); Assert.Equal("original", reader.GetString(2));
            Assert.False(reader.Read());
        }
        finally
        {
            SqliteTestPoolCleanup.ClearPoolsUnderDirectory(root);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void EmbeddingLimitCannotBeFilledByAnotherPersonsNotes()
    {
        string root = Path.Combine(Path.GetTempPath(), "kautuka-vector-privacy", Guid.NewGuid().ToString("N"));
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Kautuka:ContainerStateRoot"] = root }).Build();
        var definitions = new SqliteAgentDefinitionStore(configuration);
        try
        {
            definitions.SaveDefinition("a", new AgentDefinition { Id = "a", Name = "A" });
            string date = "2026-11-29T00:00:00Z";
            GatewayMemoryFact[] facts = Enumerable.Range(0, 15).Select(index => new GatewayMemoryFact($"f{index}", "agent", "a", index == 14 ? "own" : "other", "Note", $"Fact {index}", "general", "model", 1, date, date)).ToArray();
            new SqliteAgentMemoryFactRepository(new SqliteAgentStoreDatabase(configuration)).UpsertMemoryFacts("a", facts);
            definitions.UpsertMemoryEmbeddings("a", facts.Select((fact, index) => new AgentMemoryEmbeddingRecord(fact.Id, "agent", "a", "m", 2, [1, index == 14 ? 0.2f : 0], fact.Content, date, date)).ToArray());
            IReadOnlyList<AgentMemorySearchHit> hits = definitions.SearchMemoryEmbeddings("a", "m", [1f, 0f], 1, "own");
            Assert.Equal("f14", Assert.Single(hits).FactId);
            Assert.Empty(definitions.SearchMemoryEmbeddings("a", "m", [1f, 0f], 1, "absent"));
        }
        finally
        {
            SqliteTestPoolCleanup.ClearPoolsUnderDirectory(root);
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
    private sealed class FixedConfiguration(MemorySettings memory) : IPlatformConfigurationProvider
    {
        public int Reads { get; private set; }
        public PlatformConfiguration GetCurrent() { Reads++; return new() { Memory = memory }; }
    }
    private sealed class ApprovalClient : IChatClient
    {
        internal int SummaryCount { get; private set; }
        internal string? Instructions { get; private set; }
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            ChatMessage[] captured = messages.ToArray();
            SummaryCount = captured.Count(message => message.Text.StartsWith("[Summary]", StringComparison.Ordinal));
            Instructions = options?.Instructions;
            return Task.FromResult(options?.Tools is not { Count: > 0 } || captured.Any(message => message.Contents.OfType<FunctionResultContent>().Any())
                ? new ChatResponse(new ChatMessage(ChatRole.Assistant, "Done"))
                : new ChatResponse(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("c1", "count", new Dictionary<string, object?>())])));
        }
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
