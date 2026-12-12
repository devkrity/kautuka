using System.Net;
using System.Text;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Channels;
using Kautuka.Gateway.Domain.Memory;
using Kautuka.NetworkAccess.Client;

using Microsoft.Extensions.Logging.Abstractions;

namespace Kautuka.IntegrationTests;

public sealed class OrganizationDocumentIndexTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RevocationAfterTheLastSettingsReadPreventsDispatch(bool query)
    {
        using var f = new Fixture();
        if (query) await f.Build();
        int calls = f.Checker.Targets.Count;
        // Invalidate just after the pre-dispatch read has taken its snapshot.
        // The read returns the old consent, exactly as in a concurrent settings save.
        f.AfterRead = () =>
        {
            f.Consent = false;
            f.Index.Invalidate();
        };
        if (query) Assert.Empty(await f.Search());
        else await f.Build();
        Assert.False(f.Consent);
        Assert.Equal(calls, f.Checker.Targets.Count);
        Assert.Equal(calls, f.Bodies.Count);
    }

    [Fact]
    public async Task InvalidationCancelsAnOutstandingUploadBeforeRebuilding()
    {
        using var f = new Fixture { Pause = true };
        var pending = f.Build();
        await f.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        f.Index.Invalidate();
        await pending.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        Assert.True(f.PendingToken.IsCancellationRequested);
        Assert.Single(f.Bodies);
        Assert.Empty(await f.Search());
        await f.Build();
        Assert.Single(await f.Search());
    }

    [Fact]
    public void MemoryProjectionTracksPersistedConsentWithoutReadingHelperDefinitions()
    {
        using var memory = new ChatMemoryAssemblerTests.MemoryFixture();
        var database = new KautukaDatabase(memory.Configuration);
        database.EnsureReady();
        var configuration = new SqlitePlatformConfigurationProvider(database, null!);
        Assert.Null(configuration.GetMemorySettings().OrganizationEmbeddingProfileKey);
        using var db = new Microsoft.Data.Sqlite.SqliteConnection(database.ConnectionString);
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            INSERT OR REPLACE INTO system_settings(key,value_json,updated_at)
            VALUES ('memory.organization_embedding_profile','"approved"','now'),
                   ('memory.organization_embedding_generation','"generation"','now')
            """;
        command.ExecuteNonQuery();
        var settings = configuration.GetMemorySettings();
        Assert.Equal("approved", settings.OrganizationEmbeddingProfileKey);
        Assert.Equal("generation", settings.OrganizationEmbeddingGeneration);
    }

    [Fact]
    public async Task AssemblerRequiresAWordSearchMissAndRechecksThePrivateAudienceAfterLookup()
    {
        // Isolate document requests from the existing independent note search.
        using var f = new Fixture { NotesReady = false };
        var assembler = f.CreateAssembler();
        Task<IReadOnlyList<InjectedMemoryFact>> Recall(string question = "reimbursement", bool direct = true) =>
            assembler.AssembleAsync("agent", "helper", question, "alice", "test-chat", direct, TestContext.Current.CancellationToken);

        await f.Build();
        Assert.Equal(2, f.Bodies.Count);
        Assert.Contains("Citrine", Assert.Single(await Recall("citrine")).Content, StringComparison.Ordinal);
        Assert.Empty(await Recall(direct: false));
        Assert.Empty(await Recall("What do I prefer?"));
        f.History = false;
        Assert.Empty(await Recall());
        f.History = true;
        f.Consent = false;
        Assert.Empty(await Recall());
        f.Consent = true;
        Assert.Equal(2, f.Bodies.Count);
        Assert.Contains("Citrine", Assert.Single(await Recall()).Content, StringComparison.Ordinal);
        Assert.Equal(3, f.Bodies.Count);

        f.Pause = true;
        var pending = Recall();
        await f.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        f.MakeChannelSession();
        f.Resume.SetResult();
        Assert.Empty(await pending);
        Assert.Empty(await Recall());
        Assert.Equal(4, f.Bodies.Count);
    }

    [Fact]
    public async Task NoteSearchDoesNotAuthorizeDocumentsAndOnlyTheConsentedProviderIsUsed()
    {
        using var f = new Fixture();
        f.Consent = false;
        await f.Build();
        Assert.Empty(await f.Search());
        Assert.Empty(f.Checker.Targets);
        f.Consent = true;
        f.SetEndpoint("different");
        await f.Build();
        Assert.Empty(f.Checker.Targets);
        f.SetEndpoint("original");
        f.Checker.Allowed = false;
        await f.Build();
        Assert.Equal("unavailable", f.Index.Status);
        Assert.Empty(f.Bodies);
        var denied = Assert.Single(f.Checker.Targets);
        Assert.Equal(("system", "gateway", "memory-embedding", "ai-model"),
            (denied.UserId, denied.AgentId, denied.Purpose, denied.Service));
        Assert.NotEmpty(f.Store.Search("citrine", 2));

        f.Checker.Allowed = true;
        await f.Build();
        Assert.Equal("ready", f.Index.Status);
        Assert.Contains("title: Travel | text: Category: organization document", f.Bodies[0], StringComparison.Ordinal);
        var hit = Assert.Single(await f.Search());
        Assert.Equal("Policy.md (v1) / Travel", hit.Title);
        Assert.Contains("Citrine", hit.Content, StringComparison.Ordinal);
        Assert.Contains("task: search result | query: reimbursement", f.Bodies[^1], StringComparison.Ordinal);
        var query = f.Checker.Targets[^1];
        Assert.Equal(("alice", "helper", "memory-retrieval", "ai-model"),
            (query.UserId, query.AgentId, query.Purpose, query.Service));
        f.Checker.Allowed = false;
        Assert.Empty(await f.Search());
        Assert.Equal(3, f.Bodies.Count);
        Assert.Equal("ready", f.Index.Status);
        f.Checker.Allowed = true;
        Assert.Single(await f.Search());
        Assert.Equal("ready", f.Index.Status);
    }

    [Fact]
    public async Task ScoreGateAndReusedVectorsNeverRequireAnExtraProviderRequest()
    {
        using var f = new Fixture();
        await f.Build();
        Assert.Single(await f.Search(Fixture.Vector(0.39f)));
        Assert.Empty(await f.Search(Fixture.Vector(0.38f)));
        Assert.Empty(await f.Search([1f]));
        Assert.Empty(await f.Search(new float[768]));
        Assert.Empty(await f.Search(Fixture.Vector(float.NaN)));
        Assert.Equal(2, f.Checker.Targets.Count);
        Assert.Single(await f.Search(Fixture.Vector(1)));
        Assert.Equal("ready", f.Index.Status);
    }

    [Theory]
    [InlineData(false, "replace")]
    [InlineData(true, "replace")]
    [InlineData(false, "withdraw")]
    [InlineData(true, "withdraw")]
    [InlineData(false, "revoke")]
    [InlineData(true, "revoke")]
    [InlineData(false, "disable")]
    [InlineData(true, "disable")]
    [InlineData(false, "generation")]
    [InlineData(true, "generation")]
    [InlineData(false, "profile")]
    [InlineData(true, "profile")]
    [InlineData(false, "invalidate")]
    [InlineData(true, "invalidate")]
    public async Task LateProviderResultsCannotCrossAnEditionConsentOrEndpointChange(bool query, string action)
    {
        using var f = new Fixture();
        if (query) await f.Build();
        f.Pause = true;
        var work = query ? f.Search() : null;
        Task pending = work ?? f.Build();
        await f.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        int calls = f.Bodies.Count;
        switch (action)
        {
            case "replace": f.Replace(); break;
            case "withdraw": Assert.True(f.Store.WithdrawDocument(f.Doc.Id, f.Doc.Revision)); break;
            case "revoke": f.Consent = false; break;
            case "disable": f.Enabled = false; break;
            case "generation": f.Generation = "regranted"; break;
            case "profile": f.SetEndpoint("changed"); break;
            case "invalidate": f.Index.Invalidate(); break;
        }
        f.Resume.SetResult();
        await pending;
        if (work is not null) Assert.Empty(await work);
        Assert.Empty(await f.Search());
        Assert.Equal(calls, f.Bodies.Count);
        if (action is "replace" or "withdraw") Assert.Empty(f.Store.Search("citrine", 3));
        if (action is "withdraw" or "revoke" or "disable" or "profile")
        {
            await f.Build();
            Assert.Equal(calls, f.Bodies.Count);
            return;
        }
        await f.Build();
        var result = Assert.Single(await f.Search());
        Assert.Contains(action == "replace" ? "Indigo" : "Citrine", result.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InterruptedRebuildNeverPublishesPartialResultsAndQueryTimeoutKeepsWordSearch()
    {
        using var f = new Fixture { FailAt = 2 };
        await f.Build();
        Assert.Equal("unavailable", f.Index.Status);
        Assert.Empty(await f.Search());
        Assert.Equal(2, f.Bodies.Count);
        Assert.NotEmpty(f.Store.Search("citrine", 2));
        await f.Build();
        f.Pause = true;
        Assert.Empty(await f.Search());
        Assert.Equal("unavailable", f.Index.Status);
        Assert.NotEmpty(f.Store.Search("citrine", 2));
        Assert.Single(await f.Search());
        Assert.Equal("ready", f.Index.Status);
    }

    [Fact]
    public async Task OversizedCorpusUsesOnlyWordSearch()
    {
        using var f = new Fixture();
        var sections = Enumerable.Repeat(new OrganizationSection("Heading", "Passage"), 4096).ToList();
        Assert.NotNull(f.Store.PublishDocument("admin", null, 0, "Big.md", sections, TestContext.Current.CancellationToken));
        await f.Build();
        Assert.Equal("too-large", f.Index.Status);
        Assert.Empty(f.Checker.Targets);
        Assert.Empty(await f.Search());
        Assert.NotEmpty(f.Store.Search("citrine", 2));
    }

    private sealed class Fixture : IPlatformConfigurationProvider, IDisposable
    {
        private readonly ChatMemoryAssemblerTests.MemoryFixture memory = new();
        private readonly GatewayState state;
        private readonly string approvedKey;
        internal OrganizationDocumentIndex Index { get; }
        internal OrganizationKnowledgeStore Store => state.OrganizationKnowledge;
        internal OrganizationDocument Doc { get; }
        internal RetryNetworkChecker Checker { get; } = new() { Allowed = true };
        internal List<string> Bodies { get; } = [];
        internal bool Consent { get; set; } = true;
        internal bool Enabled { get; set; } = true;
        internal bool NotesReady { get; init; } = true;
        internal bool History { get; set; } = true;
        internal string Generation { get; set; } = "initial";
        internal bool Pause { get; set; }
        internal CancellationToken PendingToken { get; set; }
        internal Action? AfterRead { get; set; }
        private bool generatorCreated;
        internal int FailAt { get; init; }
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Fixture()
        {
            state = GatewayState.Create(new KautukaDatabase(memory.Configuration), NullLogger<GatewayState>.Instance,
                new SqliteAgentDefinitionStore(memory.Configuration), new SqliteAgentRuntimeSessionRepository(memory.Database),
                new SqliteAgentRuntimeRunRepository(memory.Database), memory.Repository, new GatewayMemoryStore());
            state.Database.EnsureReady();
            SetEndpoint("original");
            state.Models["embedding"] = new("embedding", "provider", "embeddinggemma:300m", new(), null, "");
            approvedKey = new MemorySearchModel(state.Models["embedding"], state.Providers["provider"]).Key;
            Doc = Store.PublishDocument("admin", null, 0, "Policy.md", Content("Citrine"), TestContext.Current.CancellationToken)!;
            var provider = new OllamaAiClientProvider(transportFactory: _ =>
            {
                generatorCreated = true;
                return new NetworkAccessCheckHandler(Checker, new Transport(this));
            });
            Index = new(state, this, new KautukaAiClientFactory([provider], null!), NullLogger<OrganizationDocumentIndex>.Instance);
        }

        internal void SetEndpoint(string name) => state.Providers["provider"] = new("provider", "Test", "ollama",
            new JsonObject { ["base_url"] = $"https://{name}.example.test" }, "");

        internal ChatMemoryAssembler CreateAssembler()
        {
            state.AgentStorageLocators["helper"] = "helper-store";
            using var db = memory.Database.OpenCurrentConnection("helper-store");
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                INSERT INTO runtime_sessions(id,target_type,target_id,owner_user_id,originator,created_at,updated_at)
                VALUES ('test-chat','agent','helper','alice','chat','2026-01-01','2026-01-01')
                """;
            cmd.ExecuteNonQuery();
            var channels = new ChannelAttachmentRegistry(state, null!, null!, NullLogger<ChannelAttachmentRegistry>.Instance);
            return new ChatMemoryAssembler(memory.Repository, new DefaultMemoryScopePolicy(), this, state,
                new KautukaAiClientFactory([], null!), state.AgentDefinitionStore, NullLogger<ChatMemoryAssembler>.Instance,
                channels, Index);
        }

        internal void MakeChannelSession()
        {
            using var db = memory.Database.OpenCurrentConnection("helper-store");
            using var cmd = db.CreateCommand();
            cmd.CommandText = "UPDATE runtime_sessions SET originator='channel' WHERE id='test-chat'";
            Assert.Equal(1, cmd.ExecuteNonQuery());
        }

        public MemorySettings GetMemorySettings()
        {
            var snapshot = GetCurrent().Memory;
            if (generatorCreated)
            {
                generatorCreated = false;
                AfterRead?.Invoke();
            }
            return snapshot;
        }

        public PlatformConfiguration GetCurrent() => new()
        {
            Agents = [new AgentDefinition { Id = "helper", Scope = "system", Session = new() { HistoryEnabled = History } }],
            Memory = new MemorySettings
            {
                EmbeddingsEnabled = Enabled,
                EmbeddingModelId = "embedding",
                EmbeddingIndexKey = approvedKey,
                EmbeddingStatus = NotesReady ? "ready" : "building",
                OrganizationEmbeddingProfileKey = Consent ? approvedKey : null,
                OrganizationEmbeddingGeneration = Generation,
            }
        };

        private static List<OrganizationSection> Content(string destination) =>
            OrganizationSection.Split($"# Travel\nFile expenses at {destination}.\n# Security\nWear a badge.");

        internal void Replace() => Assert.NotNull(Store.PublishDocument("admin", Doc.Id, Doc.Revision,
            "Policy.md", Content("Indigo"), TestContext.Current.CancellationToken));

        internal Task Build() => Index.ReconcileAsync(TestContext.Current.CancellationToken);
        internal Task<IReadOnlyList<InjectedMemoryFact>> Search(float[]? vector = null) =>
            Index.SearchAsync("reimbursement", "alice", "helper", 2, TestContext.Current.CancellationToken, vector);

        internal static float[] Vector(float first)
        {
            var vector = new float[768];
            vector[0] = first;
            vector[1] = MathF.Sqrt(1 - first * first);
            return vector;
        }

        private sealed class Transport(Fixture fixture) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string input = await request.Content!.ReadAsStringAsync(cancellationToken);
                fixture.Bodies.Add(input);
                if (fixture.Pause)
                {
                    fixture.Pause = false;
                    fixture.PendingToken = cancellationToken;
                    fixture.Entered.SetResult();
                    await fixture.Resume.Task.WaitAsync(cancellationToken);
                }
                if (fixture.FailAt == fixture.Bodies.Count) return new(HttpStatusCode.ServiceUnavailable);
                var vector = Vector(input.Contains("Security", StringComparison.Ordinal) ? -1 : 1);
                string response = "{\"model\":\"embeddinggemma:300m\",\"embeddings\":[[" + string.Join(',', vector) + "]]}";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(response, Encoding.UTF8, "application/json"),
                };
            }
        }

        public void Dispose()
        {
            Index.Dispose();
            memory.Dispose();
        }
    }
}
