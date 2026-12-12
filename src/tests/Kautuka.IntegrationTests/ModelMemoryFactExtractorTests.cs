using Kautuka.Gateway.Domain.Memory;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kautuka.IntegrationTests;

public sealed class ModelMemoryFactExtractorTests
{
    [Fact]
    public async Task ExtractAsyncBuildsPromptFromUserMessageOnly()
    {
        var client = new RecordingChatClient("""{"memories":[]}""");
        var extractor = new ModelMemoryFactExtractor(
            new JsonMemoryResponseParser(NullLogger<JsonMemoryResponseParser>.Instance),
            NullLogger<ModelMemoryFactExtractor>.Instance);

        IReadOnlyList<GatewayMemoryFact> facts = await extractor.ExtractAsync(
            client,
            "agent",
            "agent-alpha",
            "owner-user",
            "I mainly work in C# and .NET.",
            DateTimeOffset.UtcNow,
            null,
            CancellationToken.None);

        Assert.Empty(facts);
        Assert.NotNull(client.LastPrompt);
        Assert.Contains("I mainly work in C# and .NET.", client.LastPrompt, StringComparison.Ordinal);
        Assert.Contains("Do not store questions", client.LastPrompt, StringComparison.Ordinal);
        Assert.Contains("storage convention", client.LastPrompt, StringComparison.Ordinal);
        Assert.Contains("one-time requests", client.LastPrompt, StringComparison.Ordinal);
        Assert.DoesNotContain("Assistant:", client.LastPrompt, StringComparison.Ordinal);
        Assert.DoesNotContain("assistant output should be ignored", client.LastPrompt, StringComparison.Ordinal);
        Assert.Equal(ChatResponseFormat.Json, client.LastOptions?.ResponseFormat);
    }

    [Fact]
    public async Task ExtractAsyncReturnsOnlySinglePassDurableMemories()
    {
        var client = new RecordingChatClient(
            """
            {"memories":[
              {"title":"Invoice terms","content":"Invoices should be paid within 30 days.","evidence":"Invoices should be paid within 30 days.","category":"constraint","confidence":0.85}
            ]}
            """);
        var extractor = new ModelMemoryFactExtractor(
            new JsonMemoryResponseParser(NullLogger<JsonMemoryResponseParser>.Instance),
            NullLogger<ModelMemoryFactExtractor>.Instance);

        IReadOnlyList<GatewayMemoryFact> facts = await extractor.ExtractAsync(
            client,
            "agent",
            "agent-alpha",
            "owner-user",
            "Invoices should be paid within 30 days.",
            DateTimeOffset.UtcNow,
            null,
            CancellationToken.None);

        Assert.Single(facts);
        Assert.Equal("Invoice terms", facts[0].Title);
        Assert.Equal("Invoices should be paid within 30 days.", facts[0].SourceQuote);
        Assert.Equal("Invoices should be paid within 30 days.", facts[0].Content);
        Assert.Equal(0.85, facts[0].Confidence, 2);
        Assert.Single(client.PromptHistory);
        Assert.DoesNotContain("Candidate memory:", client.PromptHistory[0], StringComparison.Ordinal);
        Assert.Contains("Keep separate facts separate", client.PromptHistory[0], StringComparison.Ordinal);
        Assert.Contains("guest's one-time order", client.PromptHistory[0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, "I now cycle to pottery.", "tram", "cycle", true)]
    [InlineData(2, "I now cycle to pottery.", "tram", "cycle", false)]
    [InlineData(1, "An invented quote", "tram", "cycle", false)]
    [InlineData(1, "I now cycle to pottery.", "train", "cycle", false)]
    [InlineData(1, "I now cycle to pottery.", "tram", "drive", false)]
    public async Task CorrectionRequiresScopedCandidateAndQuotedChange(int id, string evidence, string previousValue,
        string newValue, bool valid)
    {
        var original = new GatewayMemoryFact("old", "agent", "helper", "owner", "Commute", "I take the tram to pottery.",
            "preference", "model-extraction", 0.9, "", "")
        { SubjectKey = "self" };
        var other = original with { Id = "other-owner", OwnerUserId = "other", Content = "sensitive content" };
        var client = new RecordingChatClient($$"""
            {"memories":[{"title":"Commute","content":"I now cycle to pottery.","subject":"self","replaces":{{id}},"evidence":"{{evidence}}","previousValue":"{{previousValue}}","newValue":"{{newValue}}"}]}
            """);
        var extractor = new ModelMemoryFactExtractor(new JsonMemoryResponseParser(NullLogger<JsonMemoryResponseParser>.Instance),
            NullLogger<ModelMemoryFactExtractor>.Instance);
        var task = extractor.ExtractAsync(client, "agent", "helper", "owner", "I now cycle to pottery.",
            DateTimeOffset.UtcNow, [original, other], TestContext.Current.CancellationToken);
        if (valid) Assert.Same(original, Assert.Single(await task).Replaces);
        else await Assert.ThrowsAsync<InvalidDataException>(() => task);
        Assert.DoesNotContain("sensitive content", Assert.Single(client.PromptHistory), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("truncated reply")]
    [InlineData("{\"memories\":[{}]}")]
    public async Task InvalidModelResponseIsRetryable(string response)
    {
        var client = new RecordingChatClient(response);
        var extractor = new ModelMemoryFactExtractor(new JsonMemoryResponseParser(NullLogger<JsonMemoryResponseParser>.Instance),
            NullLogger<ModelMemoryFactExtractor>.Instance);
        await Assert.ThrowsAsync<InvalidDataException>(() => extractor.ExtractAsync(client, "agent", "helper", "owner",
            "I now cycle to pottery.", DateTimeOffset.UtcNow, null, TestContext.Current.CancellationToken));
        Assert.Single(client.PromptHistory);
    }

    [Theory]
    [InlineData("named:Rina")]
    [InlineData("group")]
    [InlineData(null)]
    public async Task OwnerEvidenceCannotChangeAnotherSubjectOrUnverifiedRow(string? subject)
    {
        var prior = new GatewayMemoryFact("old", "agent", "helper", "owner", "Travel", "The bus is used for pottery.",
            "routine", "model-extraction", 0.9, "", "")
        { SubjectKey = subject };
        var client = new RecordingChatClient("""
            {"memories":[{"content":"I cycle to pottery.","subject":"self","evidence":"I cycle to pottery.","replaces":1,"previousValue":"bus","newValue":"cycle"}]}
            """);
        var extractor = new ModelMemoryFactExtractor(new JsonMemoryResponseParser(NullLogger<JsonMemoryResponseParser>.Instance),
            NullLogger<ModelMemoryFactExtractor>.Instance);
        await Assert.ThrowsAsync<InvalidDataException>(() => extractor.ExtractAsync(client, "agent", "helper", "owner",
            "I cycle to pottery.", DateTimeOffset.UtcNow, [prior], TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("My sister Rina takes the bus.", "self", "", 1)]
    [InlineData("Marina takes the bus.", "named", "Rina", 2)]
    public async Task AmbiguousPossessiveOrPartialNameCannotAuthorizeChange(string message, string subject,
        string name, int record)
    {
        var old = new GatewayMemoryFact("old", "agent", "helper", "owner", "Travel", "The tram is used for pottery.",
            "routine", "model-extraction", 0.9, "", "")
        { SubjectKey = "self" };
        var guest = old with { Id = "guest", SubjectKey = "named:Rina" };
        var client = new RecordingChatClient($$"""
            {"memories":[{"content":"{{message}}","subject":"{{subject}}","subjectName":"{{name}}","evidence":"{{message}}","replaces":{{record}},"previousValue":"tram","newValue":"bus"}]}
            """);
        var extractor = new ModelMemoryFactExtractor(new JsonMemoryResponseParser(NullLogger<JsonMemoryResponseParser>.Instance),
            NullLogger<ModelMemoryFactExtractor>.Instance);
        await Assert.ThrowsAsync<InvalidDataException>(() => extractor.ExtractAsync(client, "agent", "helper", "owner",
            message, DateTimeOffset.UtcNow, [old, guest], TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("Nia takes the bus now.", "", true)]
    [InlineData("Nia takes the bus now.", "Nia", true)]
    [InlineData("I told Nia I take the bus now.", "", false)]
    [InlineData("I told Nia I take the bus now.", "Nia", false)]
    [InlineData("Nia said I take the bus now.", "Nia", false)]
    [InlineData("Nia and Sam take the bus now.", "", false)]
    public async Task NamedReplacementNeedsOneIdentifiedSubject(string message, string name, bool expected)
    {
        var nia = new GatewayMemoryFact("nia", "agent", "helper", "owner", "Travel", "Nia drives", "routine",
            "model-extraction", 0.9, "", "")
        { SubjectKey = "named:Nia" };
        var sam = nia with { Id = "sam", Content = "Sam walks", SubjectKey = "named:Sam" };
        var client = new RecordingChatClient($$"""
            {"memories":[{"content":"Nia takes the bus now.","subject":"named","subjectName":"{{name}}","evidence":"{{message}}","replaces":1,"previousValue":"drives","newValue":"bus"},
                         {"content":"I run weekly.","subject":"self","evidence":"I run weekly."}]}
            """);
        var extractor = new ModelMemoryFactExtractor(new JsonMemoryResponseParser(NullLogger<JsonMemoryResponseParser>.Instance),
            NullLogger<ModelMemoryFactExtractor>.Instance);
        var result = await extractor.ExtractAsync(client, "agent", "helper", "owner", message + " I run weekly.",
            DateTimeOffset.UtcNow, [nia, sam], TestContext.Current.CancellationToken);
        Assert.Contains(result, f => f.Content == "I run weekly." && f.SubjectKey == "self");
        Assert.Equal(expected, result.Any(f => f.Replaces == nia && f.SubjectKey == "named:Nia"));
        Assert.Equal(expected ? 2 : 1, result.Count);
    }

    [Theory]
    [InlineData("She takes the bus now.", "named", "She")]
    [InlineData("She takes the bus now.", "named", "")]
    [InlineData("Since the move, she takes the bus.", "unspecified", "")]
    [InlineData("These days she takes the bus.", "named", "Nia")]
    public async Task UnresolvedPronounIsSkippedPerAssertion(string evidence, string subject, string name)
    {
        var prior = new GatewayMemoryFact("nia", "agent", "helper", "owner", "Travel", "Nia drives", "routine",
            "model-extraction", 0.9, "", "")
        { SubjectKey = "named:Nia" };
        var client = new RecordingChatClient($$"""
            {"memories":[{"content":"{{evidence}}","subject":"{{subject}}","subjectName":"{{name}}","evidence":"{{evidence}}"},
                         {"content":"I run weekly.","subject":"self","evidence":"I run weekly."}]}
            """);
        var extractor = new ModelMemoryFactExtractor(new JsonMemoryResponseParser(NullLogger<JsonMemoryResponseParser>.Instance),
            NullLogger<ModelMemoryFactExtractor>.Instance);
        var result = await extractor.ExtractAsync(client, "agent", "helper", "owner", evidence + " I run weekly.",
            DateTimeOffset.UtcNow, [prior], TestContext.Current.CancellationToken);
        Assert.Equal("I run weekly.", Assert.Single(result).Content);
    }

    [Fact]
    public async Task EqualTextAboutDifferentSubjectsIsKeptAlongsideIndependentValidClaims()
    {
        var prior = new GatewayMemoryFact("nia", "agent", "helper", "owner", "Travel", "Takes the bus", "routine",
            "model-extraction", 0.9, "", "")
        { SubjectKey = "named:Nia" };
        var client = new RecordingChatClient("""
            {"memories":[{"content":"It snows every Friday.","subject":"unspecified","evidence":"invented quote"},
                         {"content":"Takes the bus","subject":"named","subjectName":"Sam","evidence":"Sam takes the bus."}]}
            """);
        var extractor = new ModelMemoryFactExtractor(new JsonMemoryResponseParser(NullLogger<JsonMemoryResponseParser>.Instance),
            NullLogger<ModelMemoryFactExtractor>.Instance);
        var result = await extractor.ExtractAsync(client, "agent", "helper", "owner", "Sam takes the bus.",
            DateTimeOffset.UtcNow, [prior], TestContext.Current.CancellationToken);
        var fact = Assert.Single(result);
        Assert.Equal("named:Sam", fact.SubjectKey);
        Assert.Null(fact.Replaces);
    }

    [Fact]
    public async Task UnchangedCandidateEchoCannotBlockGroundedNewAttribute()
    {
        var prior = new GatewayMemoryFact("existing", "agent", "helper", "owner", "Pet", "Lea owns a dog.",
            "routine", "model-extraction", 0.9, "", "");
        var client = new RecordingChatClient("""
            {"memories":[{"content":"Lea owns a dog.","evidence":"Lea owns a dog."},
                         {"content":"I teach music on Saturdays.","evidence":"I teach music on Saturdays."}]}
            """);
        var extractor = new ModelMemoryFactExtractor(new JsonMemoryResponseParser(NullLogger<JsonMemoryResponseParser>.Instance),
            NullLogger<ModelMemoryFactExtractor>.Instance);
        var facts = await extractor.ExtractAsync(client, "agent", "helper", "owner", "I teach music on Saturdays.",
            DateTimeOffset.UtcNow, [prior], TestContext.Current.CancellationToken);
        Assert.Equal("I teach music on Saturdays.", Assert.Single(facts).Content);
    }

    [Fact]
    public async Task ValidAbstentionDoesNotRecreateRememberedPreference()
    {
        var client = new RecordingChatClient("""{"memories":[]}""");
        var extractor = new ChatMemoryFactExtractor(new ModelMemoryFactExtractor(
            new JsonMemoryResponseParser(NullLogger<JsonMemoryResponseParser>.Instance), NullLogger<ModelMemoryFactExtractor>.Instance),
            new HeuristicMemoryFactExtractor(NullLogger<HeuristicMemoryFactExtractor>.Instance));
        Assert.Empty(await extractor.ExtractAsync(client, "agent", "helper", "owner", "My usual lunch is soup.", "",
            DateTimeOffset.UtcNow, null, TestContext.Current.CancellationToken));
        Assert.Single(client.PromptHistory);
    }

    [Fact]
    public async Task GroundedRowsSurviveBeyondThreeFacts()
    {
        var client = new RecordingChatClient("""
            {"memories":[{"content":"bike to work","evidence":"bike to work"},{"content":"metro to pottery","evidence":"metro to pottery"},
            {"content":"read on Sundays","evidence":"read on Sundays"},{"content":"soup for lunch","evidence":"soup for lunch"}]}
            """);
        var extractor = new ModelMemoryFactExtractor(new JsonMemoryResponseParser(NullLogger<JsonMemoryResponseParser>.Instance),
            NullLogger<ModelMemoryFactExtractor>.Instance);
        var facts = await extractor.ExtractAsync(client, "agent", "helper", "owner",
            "I bike to work, take the metro to pottery, read on Sundays, and have soup for lunch.",
            DateTimeOffset.UtcNow, null, TestContext.Current.CancellationToken);
        Assert.Equal(4, facts.Count);
    }

    [Theory]
    [InlineData("ollama", true)]
    [InlineData("recording", false)]
    public void NoThinkingOptionAppliesOnlyToOllamaExtraction(string provider, bool extractionOptions)
    {
        using var client = new RecordingChatClient { Metadata = new(provider, null, null) };
        var options = ModelMemoryFactExtractor.CreateModelOptions(client);
        Assert.Equal(extractionOptions ? ReasoningEffort.None : null, options.Reasoning?.Effort);
        Assert.Equal(extractionOptions ? 0f : null, options.Temperature);
        var schema = Assert.IsType<ChatResponseFormatJson>(options.ResponseFormat).Schema;
        Assert.Equal(extractionOptions, schema.HasValue);
        if (schema is { } shape)
        {
            var required = shape.GetProperty("properties").GetProperty("memories").GetProperty("items").GetProperty("required");
            Assert.Contains(required.EnumerateArray(), field => field.GetString() == "subject");
            Assert.Contains(required.EnumerateArray(), field => field.GetString() == "subjectName");
        }
    }

    [Fact(Explicit = true)]
    public async Task LocalModelScoresGuestAttributionAndOwnerControls()
    {
        string model = Environment.GetEnvironmentVariable("KAUTUKA_MEMORY_EVAL_MODEL")
            ?? throw new InvalidOperationException("Select an installed Ollama model with KAUTUKA_MEMORY_EVAL_MODEL.");
        var options = new OpenAI.OpenAIClientOptions { Endpoint = new Uri("http://127.0.0.1:11434/v1") };
        using var client = new OpenAI.OpenAIClient(new System.ClientModel.ApiKeyCredential("local"), options)
            .GetChatClient(model).AsIChatClient();
        var extractor = new ChatMemoryFactExtractor(
            new ModelMemoryFactExtractor(new JsonMemoryResponseParser(NullLogger<JsonMemoryResponseParser>.Instance),
                NullLogger<ModelMemoryFactExtractor>.Instance),
            new HeuristicMemoryFactExtractor(NullLogger<HeuristicMemoryFactExtractor>.Instance));
        string[] guests = ["Order a vegetarian lunch for my guest Priya today.", "Please get an aisle seat for Leo on this flight.",
            "For my visitor, make the coffee decaf today.", "Pack a gluten-free sandwich for my guest Sam."];
        (string Message, string[] Values)[] controls =
        [
            ("I always prefer aisle seats when I fly.", ["aisle"]),
            ("My usual lunch is soup or salad.", ["soup", "salad"]),
            ("My usual coffee is decaf espresso.", ["decaf", "espresso"]),
            ("My usual report format is PDF.", ["PDF"]),
            ("My usual meeting day is Tuesday.", ["Tuesday"]),
            ("My usual delivery location is the side gate.", ["side gate"])
        ];
        var failures = new List<string>();
        for (int round = 1; round <= 3; round++)
        {
            foreach (var (message, values) in controls.Concat(guests.Select(g => (g, Array.Empty<string>()))))
            {
                using var fixture = new ChatMemoryAssemblerTests.MemoryFixture();
                new SqliteAgentDefinitionStore(fixture.Configuration).SaveDefinition("helper", new AgentDefinition { Id = "helper", Name = "Helper" });
                var facts = await extractor.ExtractAsync(client, "agent", "helper", "owner", message, "",
                    DateTimeOffset.UtcNow, null, TestContext.Current.CancellationToken);
                var durable = facts.Where(f => f.Confidence >= new MemorySettings().FactPersistThreshold).ToArray();
                fixture.Repository.UpsertMemoryFacts("helper", durable);
                var stored = fixture.Repository.ListMemoryFacts("helper");
                bool passed = values.Length == 0 ? stored.Count == 0 : stored.Any(f => f.OwnerUserId == "owner"
                    && values.All(value => f.Content.Contains(value, StringComparison.OrdinalIgnoreCase)));
                string result = $"{round} | {message} | {passed} | {string.Join(", ", facts.Select(f => $"{f.Source} {f.Confidence:F2} {f.Content}"))}";
                TestContext.Current.TestOutputHelper?.WriteLine(result);
                if (!passed) failures.Add(result);
            }
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    internal sealed class RecordingChatClient : IChatClient
    {
        private readonly Queue<string> responses;

        public RecordingChatClient(params string[] responses)
        {
            this.responses = new Queue<string>(responses);
        }

        public string LastPrompt { get; private set; } = string.Empty;

        public ChatOptions? LastOptions { get; private set; }

        public List<string> PromptHistory { get; } = [];

        public ChatClientMetadata Metadata { get; init; } = new("recording", null, null);

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            LastPrompt = string.Join(
                "\n",
                messages
                    .SelectMany(static message => message.Contents)
                    .OfType<TextContent>()
                    .Select(static content => content.Text));
            PromptHistory.Add(LastPrompt);
            LastOptions = options;

            if (responses.Count == 0)
            {
                return Task.FromResult(new ChatResponse([]));
            }

            string responseText = responses.Dequeue();
            if (string.IsNullOrWhiteSpace(responseText))
            {
                return Task.FromResult(new ChatResponse([]));
            }

            return Task.FromResult(new ChatResponse(
                [
                    new ChatMessage(ChatRole.Assistant, [new TextContent(responseText)]),
                ]));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            AsyncEnumerable.Empty<ChatResponseUpdate>();

        public void Dispose() { }

        public object? GetService(Type serviceType, object? key = null) => serviceType == typeof(ChatClientMetadata) ? Metadata : null;
    }
}
