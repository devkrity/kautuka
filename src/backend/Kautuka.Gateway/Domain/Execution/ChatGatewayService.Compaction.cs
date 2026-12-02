using Kautuka.Gateway.Domain.Sessions;

using Microsoft.Extensions.AI;

namespace Kautuka.Gateway.Domain.Execution;

internal sealed partial class ChatGatewayService
{
    private async ValueTask<SessionCompactionResult?> TryAutoCompactSessionAsync(
        GatewaySession session, string targetType, string targetId, ChatMessage userMessage, CancellationToken cancellationToken)
    {
        PlatformConfiguration config = configProvider.GetCurrent();
        if (!SessionContextLimits.TryResolve(config, targetType, targetId, out var limits))
            return null;

        return await sessionCompactionService.AutoCompactUnderLeaseAsync(session, limits.ThresholdTokens,
            SessionContextEstimator.EstimateMessageTokens(userMessage, config.Memory), cancellationToken).ConfigureAwait(false);
    }
}
