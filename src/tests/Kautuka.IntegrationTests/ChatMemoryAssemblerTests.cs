using Kautuka.Gateway.Domain.Memory;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Kautuka.Gateway.Domain.Sessions;

namespace Kautuka.IntegrationTests;

public sealed class ChatMemoryAssemblerTests
{
    [Fact]
    public void IsEmbeddingRankingEnabledReturnsFalseWhenEmbeddingsDisabled()
    {
        bool enabled = ChatMemoryAssembler.IsEmbeddingRankingEnabled(false, "agent", "hello");

        Assert.False(enabled);
    }

    [Fact]
    public void IsEmbeddingRankingEnabledReturnsFalseForNonAgentTargets()
    {
        bool enabled = ChatMemoryAssembler.IsEmbeddingRankingEnabled(true, "session", "hello");

        Assert.False(enabled);
    }

    [Fact]
    public void IsEmbeddingRankingEnabledReturnsTrueForAgentQueriesWhenEnabled()
    {
        bool enabled = ChatMemoryAssembler.IsEmbeddingRankingEnabled(true, "agent", "hello");

        Assert.True(enabled);
    }

    [Fact]
    public void IsRecoverableEmbeddingFailureReturnsTrueForTimeoutWrappedAggregate()
    {
        using CancellationTokenSource cts = new();
        Exception exception = new AggregateException(
            new TimeoutException("embedding request timed out"),
            new TaskCanceledException("embedding request cancelled by timeout"));

        bool recoverable = ChatMemoryAssembler.IsRecoverableEmbeddingFailure(exception, cts.Token);

        Assert.True(recoverable);
    }

    [Fact]
    public void IsRecoverableEmbeddingFailureReturnsFalseForCallerCancellation()
    {
        using CancellationTokenSource cts = new();
        cts.Cancel();

        bool recoverable = ChatMemoryAssembler.IsRecoverableEmbeddingFailure(new TaskCanceledException(), cts.Token);

        Assert.False(recoverable);
    }

    [Fact]
    public void LexicalRecallFiltersOwnerAndHelperBeforeLimit()
    {
        using var fixture = new MemoryFixture();
        var repository = fixture.Repository;
        repository.UpsertMemoryFacts("shared-agent",
        [
            Fact("mine", "owner", "invoice reference"),
            Fact("foreign", "other", "invoice reference"),
            Fact("other-helper", "owner", "invoice reference") with { TargetId = "another-agent" }
        ]);
        Assert.Equal("mine", Assert.Single(repository.Search("shared-agent", "shared-agent", "owner", "invoice", 0.6, 1, [])).Id);
        Assert.Empty(repository.Search("shared-agent", "shared-agent", "owner", "18 * 7?", 0.6, 1, []));
        Assert.Equal("mine", Assert.Single(repository.Search("shared-agent", "shared-agent", "owner", "x", 0.6, 1, ["foreign", "mine"])).Id);
    }

    [Fact]
    public void DeletedEvidenceCannotBeReplayedOrParaphrasedButCanBeRetaught()
    {
        using var fixture = new MemoryFixture();
        var original = Fact("job-a-0", "owner", "weekday lunch soup");
        var repository = fixture.Repository;
        string before = DateTimeOffset.UtcNow.AddMinutes(-1).ToString("O");
        Assert.NotEmpty(repository.UpsertMemoryFacts("shared-agent", [original], before));
        Assert.True(repository.DeleteMemoryFact("shared-agent", original.Id));
        var reopened = new SqliteAgentMemoryFactRepository(fixture.Database);
        Assert.Empty(reopened.UpsertMemoryFacts("shared-agent", [original], before));
        Assert.Empty(reopened.UpsertMemoryFacts("shared-agent", [original with { Id = "job-b-0", Content = "soup on workdays" }], before));
        Assert.NotEmpty(reopened.UpsertMemoryFacts("shared-agent", [original with { Id = "independent-owner", OwnerUserId = "other" }], before));
        Assert.Empty(reopened.Search("shared-agent", "shared-agent", "owner", "soup", 0.6, 10, []));
        Assert.NotEmpty(reopened.UpsertMemoryFacts("shared-agent", [original with { Id = "job-c-0" }], DateTimeOffset.UtcNow.ToString("O")));
        Assert.Equal("job-c-0", Assert.Single(reopened.Search("shared-agent", "shared-agent", "owner", "soup", 0.6, 10, [])).Id);
    }

    [Fact]
    public void MixedPendingBatchGivesOwnerAnIdempotentNoticeForTheSourceConversation()
    {
        using var fixture = new MemoryFixture();
        var repository = fixture.Repository;
        var original = Fact("old", "owner", "weekday lunch soup");
        repository.UpsertMemoryFacts("shared-agent", [original]);
        Assert.True(repository.DeleteMemoryFact("shared-agent", original.Id));
        GatewayMemoryFact[] pending = [
            original with { Id = "pending-0", Content = "Soup on weekdays", SessionId = "conversation" },
            Fact("pending-1", "owner", "Send invoices on Friday") with { SessionId = "conversation" },
        ];
        for (int attempt = 0; attempt < 2; attempt++)
            Assert.NotEmpty(repository.UpsertMemoryFacts("shared-agent", pending, DateTimeOffset.UnixEpoch.ToString("O")));
        var reopened = new SqliteAgentMemoryFactRepository(fixture.Database);
        Assert.Equal(new SkippedMemoryExtraction("conversation", 1), Assert.Single(reopened.ListSkippedExtractions("shared-agent", "owner")));
        Assert.Empty(reopened.ListSkippedExtractions("shared-agent", "other-owner"));
        Assert.Equal("pending-1", Assert.Single(reopened.ListMemoryFacts("shared-agent")).Id);
    }

    [Fact]
    public void SameSourceStatementWithNewIdTitleAndWordingCannotReviveDeletedNote()
    {
        using var fixture = new MemoryFixture();
        const string message = "I usually want the window seat.";
        var old = Fact("first", "owner", "User prefers window seats");
        string? evidence = MemoryClaimEvidence.Identify(message, old, 1);
        Assert.NotNull(evidence);
        old = old with { EvidenceFingerprint = evidence };
        fixture.Repository.UpsertMemoryFacts("shared-agent", [old]);
        fixture.Repository.DeleteMemoryFact("shared-agent", old.Id);
        var restatement = Fact("other-job", "owner", "Sit beside the glass when flying");
        restatement = restatement with { EvidenceFingerprint = MemoryClaimEvidence.Identify(message, restatement, 1) };
        Assert.Empty(fixture.Repository.UpsertMemoryFacts("shared-agent", [restatement], DateTimeOffset.UnixEpoch.ToString("O")));
        Assert.Empty(fixture.Repository.ListMemoryFacts("shared-agent"));
    }

    [Fact]
    public async Task ScoreLabelledRetrievalCases()
        => await EvaluateRetrievalAsync(requireSemanticPass: false);

    [Fact(Explicit = true)]
    public async Task ReleaseRequiresNaturalWordingRecall()
        => await EvaluateRetrievalAsync(requireSemanticPass: true);

    private static async Task EvaluateRetrievalAsync(bool requireSemanticPass)
    {
        using var fixture = new MemoryFixture();
        var db = fixture.Database;
        var definitions = new SqliteAgentDefinitionStore(fixture.Configuration);
        var state = GatewayState.Create(new KautukaDatabase(fixture.Configuration), NullLogger<GatewayState>.Instance,
            definitions, new SqliteAgentRuntimeSessionRepository(db), new SqliteAgentRuntimeRunRepository(db),
            fixture.Repository, new GatewayMemoryStore());
        const string helper = "shared-agent";
        // Exercise installations where the storage locator differs from the helper ID.
        state.AgentStorageLocators[helper] = "registered";
        var config = new FixedMemoryConfiguration();
        var assembler = new ChatMemoryAssembler(fixture.Repository, new DefaultMemoryScopePolicy(), config, state,
            new KautukaAiClientFactory([], null!), definitions, NullLogger<ChatMemoryAssembler>.Instance);
        var builder = new SourceAwareMemoryContextBuilder(new DefaultMemoryFactFormatter(config), config);
        var labels = MemoryComparisonCases.Original;
        var empty = MemoryComparisonCases.Empty;
        var saved = labels.Select((item, index) => Fact(item.Id, "owner", item.Content) with
        { UpdatedAt = DateTimeOffset.UnixEpoch.AddDays(index).ToString("O") }).ToArray();
        fixture.Repository.UpsertMemoryFacts("registered", saved);
        int naturalHits = 0;
        bool recalledLunch = false;
        int oldTokens = 0;
        int newTokens = 0;
        foreach (var (query, expected, kind) in labels.Select(item => (item.Exact, item.Content, "exact"))
            .Concat(labels.Select(item => (item.Natural, item.Content, "natural")))
            .Concat(empty.Select(query => (query, "", "empty"))))
        {
            var actual = await assembler.AssembleAsync("agent", helper, query, "owner", cancellationToken: TestContext.Current.CancellationToken);
            var baseline = saved.OrderByDescending(f => f.UpdatedAt, StringComparer.Ordinal)
                .Select(f => new InjectedMemoryFact(f.TargetType, f.TargetId, f.Title, f.Content, f.Category, f.UpdatedAt)).ToArray();
            string prompt = builder.Build(actual);
            oldTokens += SessionContextEstimator.EstimateTextTokens(builder.Build(baseline));
            newTokens += SessionContextEstimator.EstimateTextTokens(prompt);
            if (kind == "empty") Assert.Empty(prompt);
            else if (kind == "exact") Assert.Equal(expected, actual[0].Content);
            else if (prompt.Contains(expected, StringComparison.Ordinal))
            {
                naturalHits++;
                recalledLunch |= expected == labels[0].Content;
            }
            TestContext.Current.TestOutputHelper?.WriteLine($"{kind} | {query} | {string.Join(", ", actual.Select(f => f.Content))}");
        }
        TestContext.Current.TestOutputHelper?.WriteLine($"Natural recall {naturalHits}/4. Required 3/4 including lunch. Estimated note tokens baseline={oldTokens}, FTS5={newTokens}.");
        if (requireSemanticPass)
        {
            Assert.True(naturalHits >= 3 && recalledLunch,
                $"Natural recall reached {naturalHits}/4 and lunch={recalledLunch}. Required at least 3/4 including lunch.");
        }
    }

    [Fact]
    public void UpgradeIndexesExistingFactsAndMaintainsIndexOnEdit()
    {
        using var fixture = new MemoryFixture();
        var initial = Fact("key", "owner", "Cedar");
        fixture.Repository.UpsertMemoryFacts("shared-agent", [initial]);
        using (var connection = fixture.Database.OpenCurrentConnection("shared-agent"))
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                DROP TRIGGER memory_search_insert;
                DROP TRIGGER memory_search_update;
                DROP TRIGGER memory_search_delete;
                DROP TABLE memory_search;
                DROP TABLE memory_extraction_cutoff;
                UPDATE agent_store_schema SET schema_id='agent-store-2026-09-21.1';
                """;
            cmd.ExecuteNonQuery();
            SqliteAgentStoreSchema.Forget(connection.DataSource);
        }
        Assert.Single(fixture.Repository.Search("shared-agent", "shared-agent", "owner", "Cedar", 0.6, 10, []));
        fixture.Repository.UpsertMemoryFacts("shared-agent", [initial with { Title = "Juniper", Content = "Juniper" }]);
        Assert.Empty(fixture.Repository.Search("shared-agent", "shared-agent", "owner", "Cedar", 0.6, 10, []));
        Assert.Single(fixture.Repository.Search("shared-agent", "shared-agent", "owner", "Juniper", 0.6, 10, []));
    }

    [Fact]
    public void MeasureRareAndCommonTermQueriesAtTwoCorpusSizes()
    {
        using var fixture = new MemoryFixture();
        fixture.Repository.UpsertMemoryFacts("shared-agent", [Fact("needle", "owner", "Cedar")]);
        int inserted = 0;
        foreach (int size in new[] { 100, 10000 })
        {
            var batch = Enumerable.Range(inserted, size - inserted)
                .Select(i => Fact($"noise-{i}", "owner", $"Warehouse item {i}")).ToArray();
            fixture.Repository.UpsertMemoryFacts("shared-agent", batch);
            inserted = size;
            foreach (string query in new[] { "Cedar", "warehouse" })
            {
                double[] milliseconds = new double[25];
                int materialized = 0;
                for (int i = 0; i < milliseconds.Length; i++)
                {
                    long started = System.Diagnostics.Stopwatch.GetTimestamp();
                    materialized = fixture.Repository.Search("shared-agent", "shared-agent", "owner", query, 0.6, 10, []).Count;
                    milliseconds[i] = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                }
                Array.Sort(milliseconds);
                Assert.Equal(query == "Cedar" ? 1 : 10, materialized);
                TestContext.Current.TestOutputHelper?.WriteLine($"distractors={size} query={query} rows={materialized} p50={milliseconds[12]:F2}ms p95={milliseconds[23]:F2}ms");
            }
        }
    }

    [Fact]
    public void PastChatSearchScopesQuotesAndHonoursDeletion()
    {
        using var fixture = new MemoryFixture();
        const string locator = "shared-agent";
        using var connection = fixture.Database.OpenCurrentConnection(locator);
        using var insert = connection.CreateCommand();
        insert.CommandText = """
            INSERT INTO runtime_sessions(id,target_type,target_id,owner_user_id,originator,created_at,updated_at)
            VALUES ('old','agent','shared-agent','owner','chat','2025-01-01','2025-01-01'),
                   ('current','agent','shared-agent','owner','chat','2025-02-01','2025-02-01'),
                   ('foreign','agent','shared-agent','other','chat','2025-01-01','2025-01-01');
            INSERT INTO runtime_session_messages(session_id,sequence,message_id,message_json)
            SELECT id,1,'msg',json_object('role','user','source','narad','internal',0,'compact',0,
                'content','Harbour Finch sold twelve cobalt cups. Which line earned more? Priya handles the library pop-up. What would be worth discussing before we open?','timestamp','2025-01-01T12:00:00Z') FROM runtime_sessions;
            """;
        insert.ExecuteNonQuery();
        var result = fixture.Repository.SearchHistory(locator, locator, "owner", "current", "Make a workbook for Harbour Finch.", true);
        Assert.Equal("old", Assert.Single(result).SourceId);
        Assert.Equal("old", Assert.Single(fixture.Repository.SearchHistory(locator, locator, "owner", "current",
            "make a workbook for harbour finch", true)).SourceId);
        string[] otherProjectQueries = [
            "Who handles the display for our Copper Heron library pop-up?",
            "Which line earned more at the Copper Heron shop?",
            "What would be worth discussing before we open Copper Heron?",
            "who handles the display for our copper heron library pop-up?",
            "which line earned more at the copper heron shop?",
            "what would be worth discussing before we open copper heron?"
        ];
        foreach (var query in otherProjectQueries)
        {
            Assert.Empty(fixture.Repository.SearchHistory(locator, locator, "owner", "current", query, true));
        }
        Assert.Equal("old", Assert.Single(fixture.Repository.SearchHistory(locator, locator, "owner", "current",
            "cobalt", false)).SourceId);
        Assert.Empty(fixture.Repository.SearchHistory(locator, locator, "owner", "foreign", "Harbour Finch", false));
        Assert.Empty(fixture.Repository.SearchHistory(locator, locator, "owner", "current", "Wattle Cove", true));
        fixture.Repository.UpsertMemoryFacts(locator, [Fact("cups", "owner", "Harbour Finch sold twelve cobalt cups.")]);
        Assert.True(fixture.Repository.DeleteMemoryFact(locator, "cups"));
        Assert.Empty(fixture.Repository.SearchHistory(locator, locator, "owner", "current", "Harbour Finch", false));
    }

    [Fact]
    public void PastChatSearchIncludesScopedCorrectionWithoutCrossingTopicChanges()
    {
        using var fixture = new MemoryFixture();
        const string locator = "shared-agent";
        using var connection = fixture.Database.OpenCurrentConnection(locator);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO runtime_sessions(id,target_type,target_id,owner_user_id,originator,created_at,updated_at)
            VALUES ('initial','agent','shared-agent','owner','chat','2025-01-01','2025-01-01'),
                   ('edit','agent','shared-agent','owner','chat','2025-02-01','2025-02-01'),
                   ('event','agent','shared-agent','owner','chat','2025-01-01','2025-01-01'),
                   ('switch','agent','shared-agent','owner','chat','2025-02-10','2025-02-10'),
                     ('receipt','agent','shared-agent','owner','chat','2025-02-10','2025-02-10'),
                     ('different','agent','shared-agent','owner','chat','2025-02-11','2025-02-11'),
                   ('unrelated','agent','shared-agent','owner','chat','2025-02-12','2025-02-12'),
                   ('current','agent','shared-agent','owner','chat','2025-03-01','2025-03-01');
            WITH messages(session_id,seq,day,text) AS (VALUES
                ('initial',1,'2025-01-01','Harbour Finch sold 12 cobalt cups at $9 each.'),
                ('edit',1,'2025-02-01','Make me a workbook for Harbour Finch.'),
                ('edit',3,'2025-02-02','We actually sold 15 cups. Could you update the workbook?'),
                ('event',1,'2025-01-01','The Harbour Finch library pop-up opens on 22 January.'),
                ('event',3,'2025-01-02','The library event moved to 24 February.'),
                ('switch',1,'2025-02-10','Make me a workbook for Harbour Finch.'),
                ('switch',3,'2025-02-11','copper heron actually sold 99 cups.'),
                ('switch',5,'2025-02-12','We actually sold 88 cups.'),
                  ('receipt',1,'2025-02-10','Make me a workbook for Harbour Finch.'),
                  ('receipt',3,'2025-02-11','Actually, the till slip shows 16 cobalt cups. The basket count was right.'),
                  ('different',1,'2025-02-11','Make me a workbook for Harbour Finch.'),
                  ('different',3,'2025-02-12','Actually, the till slip shows copper heron sold 55 cups.'),
                ('unrelated',1,'2025-02-12','Make me a workbook for Harbour Finch.'),
                ('unrelated',3,'2025-02-12','We actually sold 77 umbrellas.'))
            INSERT INTO runtime_session_messages(session_id,sequence,message_id,message_json)
              SELECT session_id,seq,'msg-'||seq,json_object('role','user','source','narad','internal',0,'compact',0,
                  'content',text,'timestamp',day||'T12:00:00Z') FROM messages;
            """;
        cmd.ExecuteNonQuery();
        var hits = fixture.Repository.SearchHistory(locator, locator, "owner", "current", "Brief me on Harbour Finch.", true);
        Assert.Contains("16 cobalt cups", hits[0].Content, StringComparison.Ordinal);
        Assert.Equal("receipt", hits[0].SourceId);
        Assert.Contains(hits, h => h.SourceId == "edit" && h.Content.Contains("15 cups", StringComparison.Ordinal));
        Assert.Contains(hits, h => h.Content.Contains("12 cobalt cups", StringComparison.Ordinal));
        Assert.Contains(hits, h => h.Content.Contains("24 February", StringComparison.Ordinal));
        Assert.DoesNotContain(hits, h => h.Content.Contains("99 cups", StringComparison.Ordinal)
            || h.Content.Contains("88 cups", StringComparison.Ordinal) || h.Content.Contains("77 umbrellas", StringComparison.Ordinal)
            || h.Content.Contains("55 cups", StringComparison.Ordinal));
    }

    [Fact]
    public void RelativeScheduleChangeTravelsWithItsOriginalSubjectAndSource()
    {
        using var fixture = new MemoryFixture();
        const string locator = "shared-agent";
        using var connection = fixture.Database.OpenCurrentConnection(locator);
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO runtime_sessions(id,target_type,target_id,owner_user_id,originator,created_at,updated_at)
            VALUES ('old','agent','shared-agent','owner','chat','2026-03-01','2026-03-01'),
                   ('current','agent','shared-agent','owner','chat','2026-04-01','2026-04-01');
            WITH turns(seq,utterance) AS (VALUES
                (1,'We are discussing the Green Pavilion rehearsal.'),
                (3,'We moved it forward by two days.'))
            INSERT INTO runtime_session_messages(session_id,sequence,message_id,message_json)
            SELECT 'old',seq,'msg-'||seq,json_object('role','user','source','narad','internal',0,'compact',0,
              'content',utterance,'timestamp','2026-03-01T12:00:00Z') FROM turns;
            """;
        command.ExecuteNonQuery();
        var quote = Assert.Single(fixture.Repository.SearchHistory(locator, locator, "owner", "current",
            "When is the Green Pavilion rehearsal?", true));
        Assert.Contains("Green Pavilion", quote.Content, StringComparison.Ordinal);
        Assert.Contains("moved it forward by two days", quote.Content, StringComparison.Ordinal);
        Assert.Equal("old", quote.SourceId);
        Assert.Empty(fixture.Repository.SearchHistory(locator, locator, "owner", "current", "Amber Studio", true));
    }

    internal sealed class MemoryFixture : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "kautuka-recall", Guid.NewGuid().ToString("N"));
        public IConfiguration Configuration { get; }
        public SqliteAgentStoreDatabase Database { get; }
        public SqliteAgentMemoryFactRepository Repository { get; }

        public MemoryFixture()
        {
            Configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Kautuka:ContainerStateRoot"] = root }).Build();
            Database = new(Configuration);
            Repository = new(Database);
        }

        public void Dispose()
        {
            SqliteTestPoolCleanup.ClearPoolsUnderDirectory(root);
            Directory.Delete(root, recursive: true);
        }
    }

    private static GatewayMemoryFact Fact(string id, string ownerUserId, string content)
        => new(
            id,
            "agent",
            "shared-agent",
            ownerUserId,
            content,
            content,
            "general",
            "model",
            0.9,
            "2026-10-10T00:00:00Z",
            "2026-10-10T00:00:00Z");

    private sealed class FixedMemoryConfiguration : IPlatformConfigurationProvider
    {
        public PlatformConfiguration GetCurrent() => new();
    }
}
