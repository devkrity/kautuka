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
            var actual = await assembler.AssembleAsync("agent", helper, query, "owner", TestContext.Current.CancellationToken);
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
