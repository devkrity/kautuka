using Kautuka.Gateway.Domain.Sessions;

namespace Kautuka.IntegrationTests;

internal sealed class NoOpSessionCompactionService : ISessionCompactionService
{
    public ValueTask<SessionCompactionResult> CompactManualAsync(string sessionId, CancellationToken cancellationToken, string? commandText = null)
        => ValueTask.FromResult(new SessionCompactionResult(CompactionStatus.Unchanged, "Nothing to compact."));

    public ValueTask<SessionCompactionResult?> AutoCompactUnderLeaseAsync(GatewaySession session, int threshold, int upcomingTokens, CancellationToken cancellationToken)
        => ValueTask.FromResult<SessionCompactionResult?>(null);
}
