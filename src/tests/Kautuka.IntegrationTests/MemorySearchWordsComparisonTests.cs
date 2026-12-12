using System.Text.Json;
using System.Text.RegularExpressions;

using Kautuka.Gateway.Domain.Memory;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kautuka.IntegrationTests;

public sealed class MemorySearchWordsComparisonTests
{
    [Fact(Explicit = true)]
    public async Task ScoreExtractionSearchWordsBeforeAdoption()
    {
        var model = Environment.GetEnvironmentVariable("KAUTUKA_MEMORY_EVAL_MODEL")
            ?? throw new InvalidOperationException("Set the local extraction model.");
        var options = new OpenAI.OpenAIClientOptions { Endpoint = new Uri("http://127.0.0.1:11434/v1") };
        using var client = new SearchWordsClient(new OpenAI.OpenAIClient(new System.ClientModel.ApiKeyCredential("local"), options)
            .GetChatClient(model).AsIChatClient());
        var extractor = new ChatMemoryFactExtractor(
            new ModelMemoryFactExtractor(new JsonMemoryResponseParser(NullLogger<JsonMemoryResponseParser>.Instance),
                NullLogger<ModelMemoryFactExtractor>.Instance),
            new HeuristicMemoryFactExtractor(NullLogger<HeuristicMemoryFactExtractor>.Instance));
        using var fixture = new ChatMemoryAssemblerTests.MemoryFixture();
        var labels = MemoryComparisonCases.Original.Concat(MemoryComparisonCases.Additional).ToArray();
        foreach (var label in labels)
        {
            var facts = await extractor.ExtractAsync(client, "agent", "helper", "owner", label.Content, "",
                DateTimeOffset.UtcNow, null, TestContext.Current.CancellationToken);
            var accepted = facts.Where(f => f.Confidence >= new MemorySettings().FactPersistThreshold).ToList();
            for (int i = 0; i < accepted.Count; i++)
            {
                var fact = accepted[i] with { Id = $"{label.Id}/{i}" };
                var words = client.Words.GetValueOrDefault(fact.Content, "");
                fixture.Repository.UpsertMemoryFacts("control", [fact]);
                fixture.Repository.UpsertMemoryFacts("candidate", [fact with { Content = fact.Content + "\n" + words }]);
                TestContext.Current.TestOutputHelper?.WriteLine($"stored|{label.Id}|{fact.Title}|{fact.Content}|{words}");
            }
        }
        Assert.Equal(8, client.CallCount);
        int natural = 0, exact = 0, empty = 0;
        var queries = labels.Select(x => ("exact", x.Exact, x.Id)).Concat(labels.Select(x => ("natural", x.Natural, x.Id)))
            .Concat(MemoryComparisonCases.Empty.Select(q => ("empty", q, ""))).Append(("weak", MemoryComparisonCases.Weak, ""));
        var failures = new List<string>();
        foreach (var (kind, query, expected) in queries)
        {
            string[] Search(string locator) => fixture.Repository.Search(locator, "helper", "owner", query, 0.6, 10, [])
                .Select(f => f.Id.Split('/')[0]).ToArray();
            var control = Search("control");
            var candidate = Search("candidate");
            bool matched = candidate.Contains(expected);
            if (kind == "exact" && candidate.FirstOrDefault() == expected) exact++;
            if (kind == "natural" && matched) natural++;
            if (kind == "empty" && candidate.Length == 0) empty++;
            if (kind == "weak" && candidate.Length > 0) failures.Add("weak match");
            TestContext.Current.TestOutputHelper?.WriteLine($"query|{kind}|{query}|{expected}|{string.Join(",", control)}|{string.Join(",", candidate)}");
        }
        TestContext.Current.TestOutputHelper?.WriteLine($"exact={exact}/8; natural={natural}/8; empty={empty}/4; extraction={client.CallCount}; recall provider calls=0");
        Assert.True(exact == 8 && natural >= 6 && empty == 4 && failures.Count == 0, $"exact={exact}; natural={natural}; empty={empty}; {string.Join(", ", failures)}");
    }

    // Evaluate the proposal without changing the shipped extraction prompt. Both arms share the same model output.
    private sealed class SearchWordsClient(IChatClient inner) : DelegatingChatClient(inner)
    {
        public int CallCount { get; private set; }
        public Dictionary<string, string> Words { get; } = new(StringComparer.Ordinal);

        public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            Words.Clear();
            var message = messages.Single();
            const string instruction = "For each retained memory add a search_words array of up to six everyday words a person might use when asking about that fact. Choose other ordinary words for the same subject or action. Leave the factual sentence unchanged.\n\n";
            int boundary = message.Text.LastIndexOf("User: ", StringComparison.Ordinal);
            var response = await base.GetResponseAsync([new ChatMessage(message.Role, message.Text.Insert(boundary, instruction))],
                options, cancellationToken);
            try
            {
                using var json = JsonDocument.Parse(response.Text);
                if (json.RootElement.TryGetProperty("memories", out var memories) && memories.ValueKind == JsonValueKind.Array)
                    foreach (var item in memories.EnumerateArray())
                        if (item.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String
                            && item.TryGetProperty("search_words", out var words) && words.ValueKind == JsonValueKind.Array)
                            Words[content.GetString()!.Trim()] = string.Join(" ", words.EnumerateArray()
                                .Where(w => w.ValueKind == JsonValueKind.String).Select(w => w.GetString()!)
                                .Where(w => Regex.IsMatch(w, @"^[\p{L}\p{N}-]{1,32}$")).Take(6));
            }
            catch (JsonException)
            {
                // Malformed responses go through the normal extraction fallback.
            }
            return response;
        }
    }
}
