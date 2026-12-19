using System.Diagnostics.Metrics;

namespace Kautuka.Gateway.Domain.Execution;

// Aggregate measurements only. Never tag by user, prompt, device, event or session.
internal static class NaradDeliveryMetrics
{
    private static readonly Meter Meter = new("Kautuka.Narad.Delivery");
    internal static readonly Counter<long> ProviderFragments = Meter.CreateCounter<long>("narad.provider.fragments");
    internal static readonly Histogram<double> ProviderGap = Meter.CreateHistogram<double>("narad.provider.gap", "ms");
    internal static readonly Histogram<double> JournalAppend = Meter.CreateHistogram<double>("narad.journal.append", "ms");
    internal static readonly Histogram<double> OutboxDispatch = Meter.CreateHistogram<double>("narad.outbox.dispatch", "ms");
    internal static readonly Histogram<double> SseFlush = Meter.CreateHistogram<double>("narad.sse.flush", "ms");
}
