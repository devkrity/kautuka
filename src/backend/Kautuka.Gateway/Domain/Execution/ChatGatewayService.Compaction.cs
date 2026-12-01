using Kautuka.ChannelContracts.Assets;
using Kautuka.Gateway.Domain.AgentFiles;
using Kautuka.Gateway.Domain.Sessions;

namespace Kautuka.Gateway.Domain.Execution;

internal sealed partial class ChatGatewayService
{
    private async ValueTask<GatewaySession> TryAutoCompactSessionAsync(
        GatewaySession session,
        string targetType,
        string targetId,
        string currentMessage,
        GatewayConversationAsset[] assets,
        AgentWorkspaceFileReference[] workspaceFiles,
        CancellationToken cancellationToken)
    {
        PlatformConfiguration config = configProvider.GetCurrent();
        if (!SessionContextLimits.TryResolve(config, targetType, targetId, out var limits))
        {
            return session;
        }

        string requestText = AgentChatService.BuildUserTurnText(currentMessage, assets, workspaceFiles);
        long upcomingTokens = SessionContextEstimator.EstimateUserMessageTokens(requestText);
        if (assets.Length > 0 || workspaceFiles.Length > 0)
        {
            var settings = state.SystemSettings;
            var extensions = settings.DocumentIngestionParseRequiredExtensions.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(ext => ext.StartsWith('.') ? ext : "." + ext).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var files = assets.Select(asset => (asset.FileName, asset.ContentType, asset.SizeBytes))
                .Concat(workspaceFiles.Select(file => (file.FileName, file.ContentType, file.SizeBytes)));
            foreach (var file in files)
            {
                var category = AttachmentCategoryClassifier.Classify(file.FileName, file.ContentType, extensions);
                if (category is AttachmentCategory.DirectText or AttachmentCategory.DirectImage
                    || (category == AttachmentCategory.ParseRequiredDocument && (settings.DocumentIngestionEnabled
                        || (settings.DocumentIngestionPdfImageFallbackEnabled && settings.DocumentIngestionVisionRouteAllowed
                            && file.FileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)))))
                {
                    // Parsed and multimodal token counts are provider-specific. Use the source size at admission.
                    upcomingTokens += file.SizeBytes / 4;
                }
            }
        }
        return await sessionCompactionService.AutoCompactUnderLeaseAsync(session, limits.ThresholdTokens,
            (int)Math.Min(upcomingTokens, int.MaxValue), cancellationToken).ConfigureAwait(false);
    }
}
