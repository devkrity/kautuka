using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Memory;

namespace Kautuka.IntegrationTests;

// Opt-in benchmark. Only the synthetic cases below leave this disposable store, to local Ollama.
// The vector shortlist lives in this test. Running the benchmark never enables a provider in the app.
public sealed class OrganizationDocumentEmbeddingTests
{
    private const string model = "embeddinggemma:300m";
    private const string direct = "Can I fly business class?";
    private const string paraphrase = "Am I allowed a premium seat aboard an aircraft?";
    private const string unrelated = "Where can I find spare notebooks?";
    private const string cabin = "Travel policy / Cabin eligibility";
    private const string hotel = "Travel policy / Hotel bookings";

    private static readonly (string Heading, string Passage, string Related, string Absent)[] calibration =
    [
        ("Collections / Manuscripts", "Preserve rare manuscripts in rooms maintained at forty percent relative humidity.",
            "Moisture target for archived parchment?", "How is the auction value of a manuscript determined?"),
        ("Greenhouse / Irrigation", "Orchid roots require misting every Wednesday morning during winter.",
            "How often should I water the orchids in cold weather?", "What colour are the orchid petals?"),
        ("Workshop / Kiln", "Start the ceramic kiln only after the ventilation fan has been running for ten minutes.",
            "What must run before firing pottery?", "Who supplies the clay for pottery classes?"),
        ("Records / Shredding", "Destroy obsolete contracts in the locked disposal bin beside the copier.",
            "Where should expired agreements go?", "How do I order a replacement copier?"),
        ("Laboratory / Microscopes", "Clean microscope lenses exclusively with optical tissue and distilled water.",
            "How should I wipe an eyepiece?", "Which batteries power the microscope lamp?"),
        ("Kitchen / Composting", "Fruit peel and vegetable scraps go in the green caddy under the sink.",
            "Where do discarded produce trimmings belong?", "Who fixes a leaking kitchen tap?"),
        ("Theatre / Rehearsals", "String players must tune their instruments backstage fifteen minutes before rehearsal.",
            "When do violinists prepare for practice?", "How can I purchase a concert ticket?"),
        ("Archives / Digitisation", "Scan photographic negatives at a minimum resolution of six hundred dots per inch.",
            "Minimum DPI for converting old film to digital?", "Where are spare camera batteries stored?"),
    ];

    private static MemorySearchModel LocalProfile() => new(new("local", "ollama", model, new(), null, ""),
        new("ollama", "Local", "ollama", new JsonObject { ["base_url"] = "http://127.0.0.1:11434" }, ""));

    private static Microsoft.Extensions.AI.IEmbeddingGenerator<string, Microsoft.Extensions.AI.Embedding<float>> LocalGenerator(MemorySearchModel profile)
    {
        var provider = new OllamaAiClientProvider(transportFactory: _ => new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
        return provider.TryCreateEmbeddingGenerator(profile.Provider.Settings, model, null)
            ?? throw new InvalidOperationException("Local Ollama is required.");
    }

    [Fact(Explicit = true)]
    public async Task LocalPolicyFallbackMustRecoverBothEditionsWithoutFalseMatches()
    {
        var ct = TestContext.Current.CancellationToken;
        using var fixture = new ChatMemoryAssemblerTests.MemoryFixture();
        var db = new KautukaDatabase(fixture.Configuration);
        db.EnsureReady();
        var store = new OrganizationKnowledgeStore(db);
        var profile = LocalProfile();
        using var generator = LocalGenerator(profile);
        int calls = 0;
        void Log(string line) => TestContext.Current.TestOutputHelper!.WriteLine(line);
        async Task<float[]> Embed(string stage, string input)
        {
            var timer = Stopwatch.StartNew();
            var vector = MemorySearchModel.UnitVector((await generator.GenerateAsync([input], cancellationToken: ct)).Single().Vector);
            Log(FormattableString.Invariant($"CALL {++calls} {stage} {timer.Elapsed.TotalMilliseconds:F2}ms {input.ReplaceLineEndings("\\r\\n")}"));
            return vector;
        }
        Task<float[]> Document(string stage, string heading, string text)
            => Embed(stage, profile.Document(heading, "organization document", text));

        var samples = new List<(string Heading, float[] Vector)>();
        foreach (var row in calibration) samples.Add((row.Heading, await Document("calibrate", row.Heading, row.Passage)));
        var positives = new List<double>();
        double highestNegative = -1;
        foreach (var row in calibration)
        {
            var positive = Rank(samples, await Embed("calibrate", profile.Query(row.Related)))[0];
            var negative = Rank(samples, await Embed("calibrate", profile.Query(row.Absent)))[0];
            if (positive.Heading == row.Heading) positives.Add(positive.Score);
            else highestNegative = Math.Max(highestNegative, positive.Score);
            highestNegative = Math.Max(highestNegative, negative.Score);
            Log(FormattableString.Invariant($"CAL {row.Heading} wanted={positive.Heading} {positive.Score:F6} absent={negative.Heading} {negative.Score:F6}"));
        }
        double next = positives.Where(x => x > highestNegative).DefaultIfEmpty(double.NaN).Min();
        // No separation means no eligible fallback. Still record the raw held-out scores.
        double cutoff = double.IsNaN(next) ? 2 : (highestNegative + next) / 2;
        Log(FormattableString.Invariant($"FROZEN cutoff={cutoff:R} negative={highestNegative:R} next={next:R} accepted={positives.Count(x => x >= cutoff)}/{calibration.Length}"));

        var failures = new List<string>();
        var index = new Dictionary<(string Id, int Revision), List<(string Heading, float[] Vector)>>();
        async Task Check(string stage, string query, string? expected)
        {
            int before = calls;
            var timer = Stopwatch.StartNew();
            var lexical = store.Search(query, 10);
            string? actual = lexical.FirstOrDefault()?.Title;
            double lexicalMs = timer.Elapsed.TotalMilliseconds;
            string scores = "skipped";
            if (actual is null && index.Count > 0)
            {
                var queryVector = await Embed("fallback", profile.Query(query));
                var ranking = Rank(index.Values.SelectMany(v => v), queryVector);
                scores = string.Join(" | ", ranking.Take(2).Select(x => FormattableString.Invariant($"{x.Heading} {x.Score:F6}")));
                if (ranking[0].Score >= cutoff) actual = ranking[0].Heading;
            }
            bool correct = expected is null ? actual is null : actual?.EndsWith(expected, StringComparison.Ordinal) == true;
            if (!correct) failures.Add(stage);
            Log(FormattableString.Invariant($"CASE {stage} expected={expected ?? "empty"} FTS={lexical.FirstOrDefault()?.Title ?? "empty"} hybrid={actual ?? "empty"} nearest={scores} calls={calls - before} FTSms={lexicalMs:F2} totalMs={timer.Elapsed.TotalMilliseconds:F2} pass={correct}"));
        }
        await Check("before", direct, null);
        OrganizationDocument? current = null;
        foreach (int hours in new[] { 8, 11 })
        {
            var source = OrganizationSection.Split($"""
                # Travel policy
                ## Cabin eligibility
                Employees may fly business class on flights over {hours} hours. Contractors must always fly economy, regardless of flight duration.
                ## Hotel bookings
                Book accommodation through Juniper Lantern using reference PLUM-4827.
                """);
            var published = store.PublishDocument("admin", current?.Id, current?.Revision ?? 0, "Travel-policy.md", source, ct)!;
            if (current is not null)
            {
                Assert.False(store.WithdrawDocument(current.Id, current.Revision));
                Assert.True(index.Remove((current.Id, current.Revision)));
            }
            current = published;
            var passages = new List<(string Heading, float[] Vector)>();
            foreach (var section in source)
                passages.Add((section.Heading, await Document("index", section.Heading, section.Passage)));
            index.Add((current.Id, current.Revision), passages);
            string stage = "v" + current.Revision.ToString(CultureInfo.InvariantCulture);
            var evidence = Assert.Single(store.Search(direct, 10));
            Assert.Contains($"over {hours} hours", evidence.Content, StringComparison.Ordinal);
            Assert.Contains("Contractors must always fly economy", evidence.Content, StringComparison.Ordinal);
            await Check(stage + "-direct", direct, cabin);
            await Check(stage + "-hotel", "Hotel bookings", hotel);
            await Check(stage + "-premium", paraphrase, cabin);
            await Check(stage + "-notebooks", unrelated, null);
            await Check(stage + "-unrelated", "How do I prune a lemon tree?", null);
            await Check(stage + "-weak", "Where can I renew my passport?", null);
            await Check(stage + "-adjacent", "What is the checked luggage allowance?", null);
        }
        Assert.True(store.WithdrawDocument(current!.Id, current.Revision));
        Assert.Empty(store.Documents());
        index.Clear();
        await Check("withdrawn", direct, null);
        await Check("withdrawn-premium", paraphrase, null);
        Log($"SUMMARY calls={calls} failed={string.Join(", ", failures)}");
        Assert.Empty(failures);
    }

    // Separate replication set. This is the frozen local calibration value from the first run.
    // Never use these queries for threshold selection. Score abstention independently of recall.
    [Fact(Explicit = true)]
    public async Task FrozenThresholdMustGeneralizeToNewHandbookTopics()
    {
        const double cutoff = 0.3864889922517732;
        (string Heading, string Passage, string Related, string Absent)[] handbook =
        [
            ("Parental leave", "New parents receive twelve weeks of paid time off after birth or adoption.",
                "How long can I stay home with a new baby and still get my salary?", "How much is the childcare subsidy?"),
            ("Bicycle parking", "Staff must lock bicycles in the basement cage next to the lift.",
                "Where should I secure my bike?", "Are bike repairs reimbursed?"),
            ("Invoice settlement", "Finance pays supplier invoices within thirty calendar days of receipt.",
                "When will a vendor get their money after sending a bill?", "What penalty applies to overdue invoices?"),
            ("Visitor access", "Guests must sign in at reception and wear a temporary badge throughout the visit.",
                "Do people coming to see me need to register at the front desk?", "Can a visitor use the gym?"),
            ("Pet policy", "Only trained assistance dogs may enter the workplace. All other animals must stay outside.",
                "Can I bring my puppy into the office?", "Who covers the vet bills for assistance dogs?"),
            ("Equipment returns", "Departing employees must hand laptops and power adapters to IT before their last shift ends.",
                "Who gets my notebook computer and charger when I quit?", "How much does a replacement laptop cost?"),
            ("Meal reimbursement", "The evening meal allowance is forty dollars when working past nine at night.",
                "What can I expense for dinner if I work late?", "Are alcoholic drinks included in the evening meal allowance?"),
            ("Training budget", "Employees can spend up to six hundred dollars annually on professional courses with manager approval.",
                "How much funding is available each year for learning new skills?", "Do professional courses count toward overtime?"),
        ];
        var ct = TestContext.Current.CancellationToken;
        using var fixture = new ChatMemoryAssemblerTests.MemoryFixture();
        var db = new KautukaDatabase(fixture.Configuration);
        db.EnsureReady();
        var store = new OrganizationKnowledgeStore(db);
        var profile = LocalProfile();
        using var generator = LocalGenerator(profile);
        void Log(string line) => TestContext.Current.TestOutputHelper!.WriteLine(line);
        async Task<float[]> Embed(string text)
        {
            var timer = Stopwatch.StartNew();
            var vector = MemorySearchModel.UnitVector((await generator.GenerateAsync([text], cancellationToken: ct)).Single().Vector);
            Log(FormattableString.Invariant($"INPUT {timer.Elapsed.TotalMilliseconds:F2}ms {text.ReplaceLineEndings("\\r\\n")}"));
            return vector;
        }
        var sections = OrganizationSection.Split(string.Join("\n", handbook.Select(h => $"## {h.Heading}\n{h.Passage}")));
        Assert.Equal(handbook.Length, sections.Count);
        store.PublishDocument("admin", null, 0, "Handbook.md", sections, ct);
        var index = new List<(string Heading, float[] Vector)>();
        foreach (var part in sections)
            index.Add((part.Heading, await Embed(profile.Document(part.Heading, "organization document", part.Passage))));
        int directHits = 0, semanticHits = 0, wrong = 0, unsupported = 0;
        foreach (var row in handbook)
        {
            foreach (var (kind, query) in new[] { ("direct", row.Heading), ("related", row.Related), ("absent", row.Absent) })
            {
                var first = store.Search(query, 10).FirstOrDefault();
                string? actual = first?.Title;
                string nearest = "skipped";
                if (first is null)
                {
                    var ranked = Rank(index, await Embed(profile.Query(query)));
                    nearest = string.Join(" | ", ranked.Take(2).Select(r => FormattableString.Invariant($"{r.Heading} {r.Score:F6}")));
                    if (ranked[0].Score >= cutoff) actual = ranked[0].Heading;
                }
                bool match = actual?.EndsWith(row.Heading, StringComparison.Ordinal) == true;
                if (kind == "absent") unsupported += actual is null ? 0 : 1;
                else if (match && kind == "direct" && first is not null) directHits++;
                else if (match && kind == "related") semanticHits++;
                else if (actual is not null) wrong++;
                Log($"RESULT {kind} {row.Heading} query={query} FTS={first?.Title ?? "empty"} nearest={nearest} hybrid={actual ?? "empty"}");
            }
        }
        Log($"SUMMARY direct={directHits} paraphrases={semanticHits} wrong={wrong} unsupported={unsupported}");
        Assert.True(directHits == 8 && semanticHits >= 6 && wrong == 0 && unsupported == 0);
    }

    private static (string Heading, double Score)[] Rank(IEnumerable<(string Heading, float[] Vector)> candidates, float[] query)
        => candidates.Select(row =>
        {
            Assert.Equal(row.Vector.Length, query.Length);
            double score = 0;
            for (int i = 0; i < query.Length; i++) score += (double)query[i] * row.Vector[i];
            return (row.Heading, Score: score);
        }).OrderByDescending(x => x.Score).ToArray();
}
