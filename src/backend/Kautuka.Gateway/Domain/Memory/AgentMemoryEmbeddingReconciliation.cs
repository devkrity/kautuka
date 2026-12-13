using System.Threading.Channels;

using Kautuka.Gateway.Domain.Observability;

namespace Kautuka.Gateway.Domain.Memory;

internal enum AgentMemoryEmbeddingOperation
{
    Persist,
    Delete,
}

internal sealed record AgentMemoryEmbeddingWork(AgentMemoryEmbeddingOperation Operation, GatewayMemoryFact Fact);

internal interface IAgentMemoryEmbeddingQueue
{
    bool TryEnqueue(AgentMemoryEmbeddingWork work);

    bool TryDequeue(out AgentMemoryEmbeddingWork? work);

    IAsyncEnumerable<AgentMemoryEmbeddingWork> DequeueAllAsync(CancellationToken cancellationToken);
}

internal sealed class AgentMemoryEmbeddingQueue : IAgentMemoryEmbeddingQueue
{
    private readonly Channel<AgentMemoryEmbeddingWork> channel = Channel.CreateBounded<AgentMemoryEmbeddingWork>(
        new BoundedChannelOptions(128)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
        });

    public bool TryEnqueue(AgentMemoryEmbeddingWork work) => channel.Writer.TryWrite(work);

    public bool TryDequeue(out AgentMemoryEmbeddingWork? work)
    {
        bool success = channel.Reader.TryRead(out AgentMemoryEmbeddingWork? value);
        work = success ? value : null;
        return success;
    }

    public IAsyncEnumerable<AgentMemoryEmbeddingWork> DequeueAllAsync(CancellationToken cancellationToken)
        => channel.Reader.ReadAllAsync(cancellationToken);
}

internal sealed partial class AgentMemoryEmbeddingReconciliationService(
    GatewayState state,
    IAgentDefinitionStore agentDefinitionStore,
    IAgentMemoryEmbeddingService embeddingService,
    IPlatformConfigurationProvider configProvider,
    ILogger<AgentMemoryEmbeddingReconciliationService> logger,
    KautukaAiClientFactory aiClientFactory) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        try
        {
            do
            {
                await ReconcileAsync(stoppingToken).ConfigureAwait(false);
            } while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal host shutdown.
        }
    }

    private DateTimeOffset lastSweep;

    internal async Task ReconcileAsync(CancellationToken cancellationToken)
    {
        var settings = configProvider.GetMemorySettings();
        var profile = MemorySearchModel.Resolve(state, settings);
        if (profile is null) return;
        bool sameProfile = settings.EmbeddingIndexKey == profile.Key;
        if (sameProfile && settings.EmbeddingStatus == "ready" && DateTimeOffset.UtcNow - lastSweep < TimeSpan.FromHours(1)) return;
        double cutoff = sameProfile ? settings.EmbeddingCutoff : 2;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            if (!sameProfile || cutoff > 1 || settings.EmbeddingStatus == "unavailable")
            {
                using var scope = Kautuka.NetworkAccess.Client.NetworkAccessContext.BeginScope(userId: "system",
                    agentId: "gateway", purpose: "memory-embedding", service: "ai-model");
                using var generator = await aiClientFactory.TryCreateEmbeddingGeneratorAsync(profile.Provider.Id, profile.Provider.Type,
                    profile.Provider.Settings, profile.Model.ModelName, timeout.Token).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("Memory search model unavailable.");
                if (!sameProfile || cutoff > 1)
                    cutoff = await profile.CalibrateAsync(generator, timeout.Token).ConfigureAwait(false);
                else
                    await generator.GenerateAsync([profile.Query("connection check")], cancellationToken: timeout.Token).ConfigureAwait(false);
            }
            profile.Publish(state, "building", cutoff);
            foreach (var (agent, locator) in state.AgentStorageLocators.ToArray())
            {
                var facts = state.MemoryStore.List("agent", agent);
                var existing = agentDefinitionStore.ListMemoryEmbeddingStates(locator);
                var ids = facts.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
                foreach (var id in existing.Keys.Where(id => !ids.Contains(id)))
                    agentDefinitionStore.DeleteMemoryEmbedding(locator, id);
                var stale = facts.Where(f => !existing.TryGetValue(f.Id, out var indexed)
                    || indexed.ModelKey != profile.Key || indexed.UpdatedAt != f.UpdatedAt).ToArray();
                foreach (var batch in stale.Chunk(32))
                {
                    if (MemorySearchModel.Resolve(state, configProvider.GetMemorySettings())?.Key != profile.Key) return;
                    await embeddingService.PersistFactsAsync("agent", agent, batch, timeout.Token).ConfigureAwait(false);
                    var written = agentDefinitionStore.ListMemoryEmbeddingStates(locator);
                    if (batch.Any(f => !written.TryGetValue(f.Id, out var entry) || entry.ModelKey != profile.Key))
                        throw new InvalidOperationException("Memory index could not be prepared.");
                }
                LogReconciled(logger, agent, facts.Count, stale.Length);
            }
            if (MemorySearchModel.Resolve(state, configProvider.GetMemorySettings())?.Key == profile.Key)
                profile.Publish(state, "ready", cutoff);
            lastSweep = DateTimeOffset.UtcNow;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            if (MemorySearchModel.Resolve(state, configProvider.GetMemorySettings())?.Key == profile.Key)
                profile.Publish(state, "unavailable", cutoff);
            GatewayFailureDiagnostics.Record(logger, "memory.index", ex, profile.Model.Id);
        }
    }

    [LoggerMessage(EventId = 172, Level = LogLevel.Information, Message = "Reconciled memory embeddings for agent {AgentId}; authoritativeFactCount={FactCount}, refreshedCount={RefreshedCount}")]
    private static partial void LogReconciled(ILogger logger, string agentId, int factCount, int refreshedCount);
}

internal sealed partial class AgentMemoryEmbeddingDispatcherService(
    IAgentMemoryEmbeddingQueue queue,
    IAgentMemoryEmbeddingService embeddingService,
    ILogger<AgentMemoryEmbeddingDispatcherService> logger,
    GatewayState? state = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (AgentMemoryEmbeddingWork work in queue.DequeueAllAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    switch (work.Operation)
                    {
                        case AgentMemoryEmbeddingOperation.Persist:
                            await embeddingService.PersistFactAsync(work.Fact, stoppingToken).ConfigureAwait(false);
                            break;
                        case AgentMemoryEmbeddingOperation.Delete:
                            await embeddingService.DeleteFactAsync(work.Fact, stoppingToken).ConfigureAwait(false);
                            break;
                        default:
                            LogUnknownOperation(logger, work.Operation, work.Fact.Id, work.Fact.TargetId);
                            break;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    // Provider timeouts arrive as TaskCanceledException; do not stop the host.
                    GatewayFailureDiagnostics.Record(logger, "memory.embedding-work", ex, work.Fact.Id,
                        GatewayFailureDiagnostics.CaptureEnabled(state?.SystemSettings.CaptureMessageContent ?? false));
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }


    [LoggerMessage(EventId = 171, Level = LogLevel.Warning, Message = "Embedding reconciliation skipped unknown operation {Operation} for fact {FactId} on agent {AgentId}")]
    private static partial void LogUnknownOperation(ILogger logger, AgentMemoryEmbeddingOperation operation, string factId, string agentId);
}
