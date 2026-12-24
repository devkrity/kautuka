using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text;

using Narad.Contracts;

namespace Kautuka.Gateway.Domain.Execution;

/// <summary>
/// One producer per stream. Publish the first delta immediately, then amortize journal commits
/// across adjacent deltas of the same kind. The timer also drains a stalled provider's last chunk.
/// </summary>
internal sealed class AgentStreamDeltaWriter(
    Func<GatewayChatTokenDelta, ValueTask<NaradPersistedEvent?>> publish,
    CancellationToken cancellationToken) : IAsyncDisposable
{
    private const int MaxBufferedChars = 1024;
    private readonly StringBuilder pending = new();
    private readonly SemaphoreSlim gate = new(1, 1);
    private PeriodicTimer? timer;
    private Task? pump;
    private ExceptionDispatchInfo? pendingFailure;
    private bool? reasoning;
    private long previousFragment;

    public async ValueTask WriteAsync(string text, bool isThinking)
    {
        long now = Stopwatch.GetTimestamp();
        if (previousFragment != 0)
            NaradDeliveryMetrics.ProviderGap.Record(Stopwatch.GetElapsedTime(previousFragment, now).TotalMilliseconds);
        previousFragment = now;
        NaradDeliveryMetrics.ProviderFragments.Add(1);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowPendingFailure();

            bool first = reasoning != isThinking;
            if (first || pending.Length + text.Length > MaxBufferedChars)
                await FlushCoreAsync().ConfigureAwait(false);
            reasoning = isThinking;
            if (first || text.Length >= MaxBufferedChars)
            {
                await publish(new GatewayChatTokenDelta(text, isThinking)).ConfigureAwait(false);
                return;
            }
            pending.Append(text);
            if (timer is null)
            {
                timer = new PeriodicTimer(TimeSpan.FromMilliseconds(40));
                pump = FlushPeriodicallyAsync(timer);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    public async ValueTask CompleteSegmentAsync()
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ThrowPendingFailure();
            await FlushCoreAsync().ConfigureAwait(false);
            reasoning = null;
        }
        finally
        {
            gate.Release();
        }
    }

    private void ThrowPendingFailure()
    {
        ExceptionDispatchInfo? failure = pendingFailure;
        pendingFailure = null;
        failure?.Throw();
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "Rethrown on the producer at its next write, boundary or disposal.")]
    private async Task FlushPeriodicallyAsync(PeriodicTimer clock)
    {
        while (await clock.WaitForNextTickAsync().ConfigureAwait(false))
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                await FlushCoreAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                pendingFailure = ExceptionDispatchInfo.Capture(ex);
                return;
            }
            finally
            {
                gate.Release();
            }
        }
    }

    private async ValueTask FlushCoreAsync()
    {
        if (pending.Length == 0 || cancellationToken.IsCancellationRequested)
            return;
        var delta = new GatewayChatTokenDelta(pending.ToString(), reasoning == true);
        // A journal append can commit before downstream publication fails. Never replay it.
        pending.Clear();
        await publish(delta).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        timer?.Dispose();
        try
        {
            if (pump is not null)
                await pump.ConfigureAwait(false);
            ThrowPendingFailure();
            await FlushCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            gate.Dispose();
        }
    }
}
