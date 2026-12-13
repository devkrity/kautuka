using System.Globalization;

using Microsoft.Extensions.AI;

namespace Kautuka.Gateway.Domain.Memory;

internal sealed record MemorySearchModel(GatewayModel Model, GatewayProvider Provider)
{
    private bool IsGemma => Model.ModelName.Contains("embeddinggemma", StringComparison.OrdinalIgnoreCase);
    public string Key => $"{Provider.Id}:{Model.Id}:{Model.ModelName}:v1:{MemoryClaimEvidence.Hash(Provider.Type + Provider.Settings["base_url"])}";
    public string Document(string title, string category, string content) => IsGemma
        ? $"title: {title} | text: Category: {category}\r\n{content}"
        : $"{title}\r\nCategory: {category}\r\n{content}";
    public string Query(string text) => IsGemma ? $"task: search result | query: {text}" : text;

    public static MemorySearchModel? Resolve(GatewayState state, MemorySettings settings) =>
        settings.EmbeddingsEnabled && settings.EmbeddingModelId is string id
        && state.Models.TryGetValue(id, out var model) && state.Providers.TryGetValue(model.ProviderId, out var provider)
            ? new(model, provider) : null;

    public static float[] UnitVector(ReadOnlyMemory<float> input)
    {
        float[] vector = input.ToArray();
        double norm = Math.Sqrt(vector.Sum(x => (double)x * x));
        if (!double.IsFinite(norm) || norm <= 0) throw new InvalidOperationException("The memory model returned an invalid vector.");
        for (int i = 0; i < vector.Length; i++) vector[i] = (float)(vector[i] / norm);
        return vector;
    }

    private static readonly (string Document, string Positive, string Negative)[] calibration =
    [
        ("Ceramic kiln peaks near twelve hundred degrees.", "Peak pottery firing temperature?", "Pottery glaze toxicity?"),
        ("Orchid roots tolerate weekly misting.", "Recommended hydration frequency orchidaceae?", "Orchid petal pigmentation?"),
        ("Cello strings benefit from rosin preceding rehearsal.", "Bow preparation preceding practice?", "Cello concert duration?"),
        ("Manuscript vault humidity remains forty percent.", "Parchment storage moisture target?", "Manuscript valuation estimate?"),
        ("Harbor beacon flashes twice per minute.", "Lighthouse signal cadence?", "Harbor dredging depth?"),
        ("Telescope mirror cleaning needs distilled water.", "Suitable reflector rinsing fluid?", "Telescope magnification range?"),
    ];

    public async Task<double> CalibrateAsync(IEmbeddingGenerator<string, Embedding<float>> generator, CancellationToken ct)
    {
        async Task<float[]> Embed(string text)
        {
            var result = await generator.GenerateAsync([text], cancellationToken: ct).ConfigureAwait(false);
            return UnitVector(result.Single().Vector);
        }
        var documents = new List<float[]>();
        foreach (var item in calibration)
            documents.Add(await Embed(Document(item.Document, "general", item.Document)).ConfigureAwait(false));
        async Task<(int Index, double Score)> Nearest(string query)
        {
            var vector = await Embed(Query(query)).ConfigureAwait(false);
            return documents.Select((doc, idx) => (Index: idx, Score: Dot(doc, vector))).MaxBy(hit => hit.Score);
        }
        var positives = new List<double>();
        double highestNegative = -1;
        for (int i = 0; i < calibration.Length; i++)
        {
            var positive = await Nearest(calibration[i].Positive).ConfigureAwait(false);
            if (positive.Index == i) positives.Add(positive.Score);
            var negative = await Nearest(calibration[i].Negative).ConfigureAwait(false);
            highestNegative = Math.Max(highestNegative, negative.Score);
        }
        double next = positives.Where(x => x > highestNegative).DefaultIfEmpty(double.NaN).Min();
        return double.IsNaN(next) ? Math.BitIncrement(highestNegative) : (highestNegative + next) / 2;
    }

    private static double Dot(float[] left, float[] right)
    {
        if (left.Length != right.Length) throw new InvalidOperationException("The memory model changed vector dimensions.");
        double score = 0;
        for (int i = 0; i < left.Length; i++) score += (double)left[i] * right[i];
        return score;
    }

    public void Publish(GatewayState state, string status, double cutoff)
        => state.PersistMemorySearchState(Model.Id, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["memory.embedding_index_key"] = Key,
            ["memory.embedding_status"] = status,
            ["memory.embedding_cutoff"] = cutoff.ToString("R", CultureInfo.InvariantCulture),
        });
}
