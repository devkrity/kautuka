using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;

using Kautuka.Gateway.Domain.Memory;

namespace Kautuka.IntegrationTests;

public sealed class MemoryEmbeddingComparisonTests
{
    // Deliberately explicit: a measured miss fails this release gate. The endpoint accepts synthetic inputs only.
    [Fact(Explicit = true)]
    public async Task CompareOperatorSelectedEmbeddingModelWithLexicalRecall()
    {
        string model = Environment.GetEnvironmentVariable("KAUTUKA_MEMORY_EVAL_EMBEDDING_MODEL")
            ?? throw new InvalidOperationException("Select the shared embedding model for the experiment.");
        string fixtureTag = Environment.GetEnvironmentVariable("KAUTUKA_MEMORY_EVAL_FIXTURE")
            ?? throw new InvalidOperationException("Set the correlation header for the isolated Envoy fixture.");
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false, CheckCertificateRevocationList = true })
        {
            BaseAddress = new Uri("http://127.0.0.1:19467"),
            Timeout = TimeSpan.FromSeconds(90)
        };
        client.DefaultRequestHeaders.Add("x-fixture", fixtureTag);
        var ct = TestContext.Current.CancellationToken;
        async Task<float[]> Embed(string text)
        {
            using var response = await client.PostAsJsonAsync("/api/embed", new { model, input = text }, ct);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var vector = json.RootElement.GetProperty("embeddings")[0].EnumerateArray().Select(x => x.GetSingle()).ToArray();
            Assert.InRange(vector.Sum(x => (double)x * x), 0.999, 1.001);
            return vector;
        }

        using var fixture = new ChatMemoryAssemblerTests.MemoryFixture();
        const string helper = "evaluation";
        const string owner = "owner";
        var definitions = new SqliteAgentDefinitionStore(fixture.Configuration);
        definitions.SaveDefinition(helper, new AgentDefinition { Id = helper, Name = "Evaluation" });
        var failed = new List<string>();
        foreach (var (round, labels) in new[] { ("original", MemoryComparisonCases.Original), ("additional", MemoryComparisonCases.Additional) })
        {
            foreach (var item in labels)
            {
                var fact = new GatewayMemoryFact(item.Id, "agent", helper, owner, item.Content, item.Content,
                    "general", "fixture", 1, "2026-12-04", "2026-12-04");
                fixture.Repository.UpsertMemoryFacts(helper, [fact]);
                string text = AgentMemoryEmbeddingService.BuildEmbeddingSourceText(fact);
                var watch = Stopwatch.StartNew();
                var vector = await Embed(text);
                definitions.UpsertMemoryEmbeddings(helper, [new(fact.Id, "agent", helper, model, vector.Length, vector,
                    text, fact.CreatedAt, fact.UpdatedAt)]);
                TestContext.Current.TestOutputHelper?.WriteLine($"index|{round}|{item.Id}|{watch.Elapsed.TotalMilliseconds:F2}");
            }

            int naturalHits = 0;
            var requests = labels.Select(x => ("exact", x.Exact, x.Id))
                .Concat(labels.Select(x => ("natural", x.Natural, x.Id)))
                .Concat(MemoryComparisonCases.Empty.Select(q => ("empty", q, "")))
                .Append(("weak", MemoryComparisonCases.Weak, ""));
            foreach (var (kind, query, expected) in requests)
            {
                var watch = Stopwatch.StartNew();
                var lexical = fixture.Repository.Search(helper, helper, owner, query, 0.6, 10, []);
                double lexicalMs = watch.Elapsed.TotalMilliseconds;
                var result = lexical.Select(f => f.Id).ToList();
                double? cosine = null;
                string nearest = "";
                if (lexical.Count == 0)
                {
                    var queryVector = await Embed(query);
                    var hits = definitions.SearchMemoryEmbeddings(helper, model, queryVector, 1, owner);
                    if (hits.Count > 0)
                    {
                        var hit = hits[0];
                        nearest = hit.FactId;
                        double distance = 1 - hit.Score;
                        cosine = 1 - distance * distance / 2;
                        if (cosine >= 0.55)
                            result.AddRange(fixture.Repository.Search(helper, helper, owner, query, 0.6, 1, [hit.FactId]).Select(f => f.Id));
                    }
                }
                double totalMs = watch.Elapsed.TotalMilliseconds;
                TestContext.Current.TestOutputHelper?.WriteLine($"query|{round}|{kind}|{query}|{expected}|{string.Join(",", lexical.Select(f => f.Id))}|{string.Join(",", result)}|{nearest}|{cosine:F4}|{lexicalMs:F2}|{totalMs:F2}");
                bool success = kind switch
                {
                    "exact" => result.Count > 0 && result[0] == expected,
                    "natural" => result.Contains(expected),
                    _ => result.Count == 0
                };
                if (kind == "natural" && success) naturalHits++;
                if (!success && (kind != "natural" || expected is "lunch" or "seat")) failed.Add(query);
            }
            if (naturalHits < 3) failed.Add($"{round}: {naturalHits}/4 natural");
        }
        Assert.True(failed.Count == 0, string.Join("; ", failed));
    }
}
