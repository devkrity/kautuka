using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Grpc.Core;

using Kautuka.Gateway.Domain.Assets;
using Kautuka.Protos;

namespace Kautuka.Gateway.Domain.Channels;

internal sealed class ChannelFileDelivery(IChannelOutboxStore deliveryOutbox, GatewayState deliveryState,
    IConversationAssetStore assetStore, IChannelOutboundAssetUploadService uploadService)
{
    internal const string FailureNotice = "I couldn’t confirm file delivery here. Please check the conversation in Kautuka.";

    internal const string RetryKind = "retry_file";

    internal static string TransferId(string owner, string attachmentId, string sessionId, string assetId,
        string conversationId, string? threadId, string? retryToken)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Join('\n', owner, attachmentId, sessionId, assetId, conversationId, threadId, retryToken))));

    internal Task<bool> QueueOwnerDeliveryAsync(GatewayChannelRegistration registration, string sessionId,
        string assetId, CancellationToken cancellationToken)
        => QueueAsync(deliveryOutbox, deliveryState, assetStore, uploadService, registration, sessionId,
            assetId, registration.Route.ConversationId, null, null, null, cancellationToken, ownerRequested: true);

    internal static async Task<bool> QueueAsync(
        IChannelOutboxStore outbox,
        GatewayState state,
        IConversationAssetStore? assets,
        IChannelOutboundAssetUploadService? uploads,
        GatewayChannelRegistration registration,
        string sessionId,
        string assetId,
        string conversationId,
        string? threadId,
        string? viewId,
        string? retryToken,
        CancellationToken cancellationToken,
        bool ownerRequested = false)
    {
        // A restarted projector can see the same view after the provider has
        // consumed its upload. Use the durable identity before asking for a lease.
        string key = "file-" + TransferId(registration.OwnerUserId, registration.Id, sessionId, assetId,
            conversationId, threadId, retryToken);
        if (outbox.ContainsAction(key)) return false;

        var stored = assets?.GetAssetsByIds(sessionId, [assetId], registration.OwnerUserId).SingleOrDefault();
        GatewayConversationAsset? file = stored?.Public;
        if (file is null || file.Id != assetId || uploads is null
            || !(file.Origin == "agentOutput" || (ownerRequested && file.Origin == "userUpload")))
        {
            ReportFailure(outbox, registration, conversationId, threadId, key);
            return false;
        }

        var action = new ChannelOutboundFileAction("", conversationId, threadId,
            file.FileName, file.ContentType, file.SizeBytes, null, null, viewId, sessionId, assetId);
        if (stored!.StoragePath == file.FileName)
        {
            outbox.EnqueueOnce(key, registration.ChannelType, registration.Id, "send_file",
                JsonSerializer.Serialize(action, ChannelContractsJsonContext.Default.ChannelOutboundFileAction),
                registration.OwnerUserId);
            return true;
        }

        UploadOutboundAssetResponse? upload = await StageAsync(uploads, sessionId, registration.OwnerUserId, assetId,
            registration.Id, conversationId, threadId, retryToken, cancellationToken).ConfigureAwait(false);
        if (upload is null)
        {
            OfferRetry(outbox, state, registration, action, key);
            return false;
        }

        outbox.EnqueueOnce(key, registration.ChannelType, registration.Id, "send_file",
            JsonSerializer.Serialize(action with { UploadId = upload.UploadId }, ChannelContractsJsonContext.Default.ChannelOutboundFileAction),
            registration.OwnerUserId);
        return true;
    }

    internal static async Task<UploadOutboundAssetResponse?> StageAsync(
        IChannelOutboundAssetUploadService uploads,
        string sessionId,
        string ownerUserId,
        string assetId,
        string registrationId,
        string conversationId,
        string? threadId,
        string? retryToken,
        CancellationToken cancellationToken)
    {
        // Uploads are idempotent per destination. Retry an interrupted transfer once
        // before reporting failure. Provider delivery has its own durable outbox.
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                UploadOutboundAssetResponse response = await uploads.UploadAsync(
                    sessionId, ownerUserId, assetId, registrationId, conversationId, threadId, retryToken, cancellationToken)
                    .ConfigureAwait(false);
                return response.Accepted && !string.IsNullOrWhiteSpace(response.UploadId) ? response : null;
            }
            catch (RpcException ex) when (attempt == 0 && ex.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is RpcException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return null;
            }
        }
        return null;
    }

    internal static void OfferRetry(IChannelOutboxStore outbox, GatewayState state, GatewayChannelRegistration registration,
        ChannelOutboundFileAction file, string key)
    {
        if (string.IsNullOrEmpty(file.SessionId) || string.IsNullOrEmpty(file.AssetId))
        {
            ReportFailure(outbox, registration, file.ConversationId, file.ConversationThreadId, key);
            return;
        }

        // Only the opaque single-use token travels to the recipient. Existing
        // callback storage binds it to this owner, bot, conversation and thread.
        string callback = new ChannelQueueViewStore(state.Database).CreateAction(registration.OwnerUserId,
            ChannelQueueViewStore.RegistrationScope(registration), file.ConversationId,
            ChannelThreadRouting.ProviderTopic(file.ConversationId, file.ConversationThreadId), RetryKind, file.SessionId,
            JsonSerializer.Serialize(file, ChannelContractsJsonContext.Default.ChannelOutboundFileAction));
        const string notice = "The file could not be delivered here.";
        var retry = new ChannelSemanticAction(RetryKind, ChannelSemanticActionTypes.Button, "Retry delivery", callback);
        var message = new ChannelSemanticMessageAction(file.ConversationId, file.ConversationThreadId,
            new ChannelSemanticMessageDocument(ChannelSemanticContractVersions.MessageDocument, "file_delivery", null, notice,
                [new(ChannelSemanticBlockTypes.Section, Text: notice), new(ChannelSemanticBlockTypes.Actions, Actions: [retry])]));
        outbox.EnqueueOnce(key, registration.ChannelType, registration.Id, "send_semantic_message",
            JsonSerializer.Serialize(message, ChannelContractsJsonContext.Default.ChannelSemanticMessageAction), registration.OwnerUserId);
    }

    internal static void ReportFailure(IChannelOutboxStore outbox, GatewayChannelRegistration registration,
        string conversationId, string? threadId, string key, bool unsupported = false)
        => outbox.EnqueueOnce(key, registration.ChannelType, registration.Id, "send_text",
            JsonSerializer.Serialize(new ChannelTextMessageAction(conversationId, threadId,
                unsupported ? "This channel cannot deliver files. Please open the conversation in Kautuka." : FailureNotice),
                ChannelContractsJsonContext.Default.ChannelTextMessageAction), registration.OwnerUserId);
}
