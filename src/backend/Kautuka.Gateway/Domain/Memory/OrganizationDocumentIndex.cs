using System.Text.Json.Nodes;
using System.Threading.Channels;

using Kautuka.Gateway.Domain.Observability;
using Kautuka.NetworkAccess.Client;

using Microsoft.Extensions.AI;

namespace Kautuka.Gateway.Domain.Memory;

// Optional and disposable. SQLite publications and their FTS index remain authoritative.
internal sealed class OrganizationDocumentIndex(
    GatewayState state,
    IPlatformConfigurationProvider configuration,
    KautukaAiClientFactory clients,
    ILogger<OrganizationDocumentIndex> logger) : BackgroundService
{
    // Frozen for embeddinggemma:300m with the heading + "organization document" template.
    private const double cutoff = 0.3864889922517732;
    private const int maxSections = 4096;
    private sealed record Identity(string Profile, string Generation, long Epoch);
    private sealed record Entry(DocumentSectionKey Key, float[] Vector);
    private sealed record Snapshot(Identity Identity, OrganizationDocument[] Documents, List<Entry> Entries);

    private readonly Channel<bool> wake = Channel.CreateBounded<bool>(1);
    private readonly object gate = new();
    private long epoch;
    private CancellationTokenSource? activeRequests;
    private volatile Snapshot? snapshot;
    private volatile string status = "building";
    public string Status => status;

    public static bool Supports(MemorySearchModel? profile) =>
        profile is not null && profile.Model.ModelName == "embeddinggemma:300m"
        && string.Equals(profile.Provider.Type, "ollama", StringComparison.OrdinalIgnoreCase)
        && Uri.TryCreate(AiProviderSettings.GetString(profile.Provider.Settings, "base_url"), UriKind.Absolute, out var endpoint)
        && endpoint.Scheme is "http" or "https";

    public void Invalidate()
    {
        CancellationTokenSource? previous;
        lock (gate)
        {
            ++epoch;
            previous = activeRequests;
            activeRequests = null;
            snapshot = null;
            status = "building";
        }
        // Cancellation may run transport callbacks. Never hold the gate through them.
        using (previous) previous?.Cancel();
        wake.Writer.TryWrite(true);
    }

    public override void Dispose()
    {
        base.Dispose();
        Invalidate();
    }

    private CancellationTokenSource RequestTimeout(Identity identity, TimeSpan limit, CancellationToken ct)
    {
        lock (gate)
        {
            if (epoch != identity.Epoch) throw new OperationCanceledException("Document search settings changed.");
            activeRequests ??= new CancellationTokenSource();
            var request = CancellationTokenSource.CreateLinkedTokenSource(ct, activeRequests.Token);
            request.CancelAfter(limit);
            return request;
        }
    }

    private Identity? Resolve(out MemorySearchModel? profile)
    {
        long version = Interlocked.Read(ref epoch);
        var settings = configuration.GetMemorySettings();
        profile = MemorySearchModel.Resolve(state, settings);
        if (!Supports(profile) || string.IsNullOrWhiteSpace(settings.OrganizationEmbeddingGeneration)) return null;
        string key = profile!.Key;
        return key == settings.OrganizationEmbeddingProfileKey
            ? new(key, settings.OrganizationEmbeddingGeneration, version) : null;
    }

    private async Task<IEmbeddingGenerator<string, Embedding<float>>> GeneratorAsync(
        MemorySearchModel profile, Identity identity, CancellationToken ct)
    {
        // Freeze the endpoint used by the factory. Never read a mutable settings object
        // on the far side of an awaited credential lookup.
        var provider = profile.Provider with { Settings = (JsonObject)profile.Provider.Settings.DeepClone() };
        if ((profile with { Provider = provider }).Key != identity.Profile || Resolve(out _) != identity)
            throw new InvalidOperationException("The approved document search provider changed.");
        return await clients.TryCreateEmbeddingGeneratorAsync(provider.Id, provider.Type, provider.Settings,
            profile.Model.ModelName, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Organization document search model unavailable.");
    }

    private static async Task<float[]> EmbedAsync(IEmbeddingGenerator<string, Embedding<float>> generator,
        string input, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var result = await generator.GenerateAsync([input], cancellationToken: ct).WaitAsync(ct).ConfigureAwait(false);
        return Normalize(result.Single().Vector);
    }

    private static float[] Normalize(ReadOnlyMemory<float> vector)
    {
        if (vector.Length != 768) throw new InvalidOperationException("Unexpected organization search vector size.");
        return MemorySearchModel.UnitVector(vector);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await ReconcileAsync(stoppingToken).ConfigureAwait(false);
            using var poll = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            poll.CancelAfter(TimeSpan.FromSeconds(30));
            try { await wake.Reader.ReadAsync(poll.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (poll.IsCancellationRequested) { }
        }
    }

    internal async Task ReconcileAsync(CancellationToken cancellationToken)
    {
        long version = Interlocked.Read(ref epoch);
        try
        {
            var identity = Resolve(out var profile);
            if (identity is null)
            {
                SetState(version, null, "unavailable");
                return;
            }
            var store = state.OrganizationKnowledge;
            var documents = store.Documents().ToArray();
            if (snapshot is { } current && current.Identity == identity && current.Documents.SequenceEqual(documents))
                return;
            if (documents.Sum(d => (long)d.SectionCount) > maxSections)
            {
                SetState(version, null, "too-large");
                return;
            }
            SetState(version, null, "building");
            var entries = new List<Entry>();
            if (documents.Length > 0)
            {
                using var scope = NetworkAccessContext.BeginScope(userId: "system", agentId: "gateway",
                    purpose: "memory-embedding", service: "ai-model");
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromMinutes(5));
                using var generator = await GeneratorAsync(profile!, identity, timeout.Token).ConfigureAwait(false);
                foreach (var doc in documents)
                {
                    var sections = store.SectionsForIndex(doc);
                    if (sections.Count != doc.SectionCount) return;
                    foreach (var section in sections)
                    {
                        if (Resolve(out _) != identity || !store.IsCurrentEdition(doc)) return;
                        using var call = RequestTimeout(identity, TimeSpan.FromSeconds(15), timeout.Token);
                        var input = profile!.Document(section.Heading, "organization document", section.Passage);
                        entries.Add(new(section.Key, await EmbedAsync(generator, input, call.Token).ConfigureAwait(false)));
                    }
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (Resolve(out _) == identity && documents.SequenceEqual(store.Documents()))
                SetState(version, new(identity, documents, entries), "ready");
        }
        catch (OperationCanceledException) when (version != Interlocked.Read(ref epoch)) { }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            SetState(version, null, "unavailable");
            GatewayFailureDiagnostics.Record(logger, "organization.index", ex, includeErrorMessage: false);
        }
    }

    private void SetState(long version, Snapshot? value, string next)
    {
        lock (gate)
        {
            if (version != epoch) return;
            snapshot = value;
            status = next;
        }
    }

    // The assembler checks the private audience, question and lexical miss before calling.
    public async Task<IReadOnlyList<InjectedMemoryFact>> SearchAsync(string query, string userId, string agentId,
        int limit, CancellationToken cancellationToken, float[]? queryVector = null)
    {
        var current = snapshot;
        if (current is null || current.Entries.Count == 0 || limit <= 0 || string.IsNullOrWhiteSpace(query)
            || string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(agentId)) return [];
        try
        {
            var store = state.OrganizationKnowledge;
            if (Resolve(out var profile) != current.Identity || !current.Documents.SequenceEqual(store.Documents())) return [];
            cancellationToken.ThrowIfCancellationRequested();
            float[] vector;
            if (queryVector is null)
            {
                using var scope = NetworkAccessContext.BeginScope(userId: userId, agentId: agentId,
                    purpose: "memory-retrieval", service: "ai-model");
                using var timeout = RequestTimeout(current.Identity, TimeSpan.FromMilliseconds(800), cancellationToken);
                using var generator = await GeneratorAsync(profile!, current.Identity, timeout.Token).ConfigureAwait(false);
                if (Resolve(out _) != current.Identity) return [];
                vector = await EmbedAsync(generator, profile!.Query(query), timeout.Token).ConfigureAwait(false);
            }
            else vector = Normalize(queryVector);

            if (snapshot != current || Resolve(out _) != current.Identity) return [];
            var keys = current.Entries.Select(e => (e.Key, Score: Cosine(e.Vector, vector)))
                .Where(hit => hit.Score >= cutoff).OrderByDescending(hit => hit.Score)
                .Take(Math.Min(limit, 2)).Select(hit => hit.Key);
            var hits = store.SemanticEvidence(keys, limit);
            cancellationToken.ThrowIfCancellationRequested();
            if (!current.Documents.SequenceEqual(store.Documents()) || Resolve(out _) != current.Identity) return [];
            lock (gate)
            {
                if (snapshot != current) return [];
                status = "ready";
                return hits;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && snapshot != current)
        {
            return [];
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // A user's denied network request does not make the index unavailable to others.
            if (ex is not NetworkAccessDeniedException)
            {
                lock (gate) { if (snapshot == current) status = "unavailable"; }
            }
            GatewayFailureDiagnostics.Record(logger, "organization.retrieve", ex, includeErrorMessage: false);
            return [];
        }
    }

    private static double Cosine(float[] left, float[] right)
    {
        double score = 0;
        for (int i = 0; i < left.Length; i++) score += (double)left[i] * right[i];
        return score;
    }
}
