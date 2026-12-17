using System.Text.Json.Nodes;

using Kautuka.Protos;

namespace Kautuka.ChannelHost.Hosting;

internal sealed partial class ChannelAttachmentStore
{
    // Historical bindings can outlive a pairing or destination change. Recheck the
    // current route for both staging and delivery, including each outbox retry.
    internal bool IsCurrentFileRecipient(string attachmentId, string conversationId)
    {
        lock (sync)
        {
            EnsureLoadedLocked();
            return !string.IsNullOrWhiteSpace(conversationId)
                && attachments.TryGetValue(attachmentId, out ChannelAttachmentState? state)
                && state.Status == AttachmentStatus.Active
                && BuildRoute(state.ProviderKey, state.Settings).ConversationId == conversationId
                && IsConversationBound(attachmentId, conversationId);
        }
    }

    internal static ChannelAttachmentRoute BuildRoute(string providerKey, JsonObject settings)
    {
        if (string.Equals(providerKey, "slack", StringComparison.OrdinalIgnoreCase))
        {
            string conversation = ReadString(settings, "slack_dm_channel_id");
            string owner = ReadString(settings, "slack_owner_user_id");
            bool paired = conversation.StartsWith('D') && !string.IsNullOrWhiteSpace(owner);
            return new ChannelAttachmentRoute
            {
                PrimaryCredentialField = "bot_token",
                ProviderDisplayName = "Slack",
                PairedDirectMessage = true,
                SupportsThreads = true,
                ConversationId = paired ? conversation : string.Empty,
                ExternalUserId = paired ? owner : string.Empty,
            };
        }

        if (string.Equals(providerKey, telegramProviderKey, StringComparison.OrdinalIgnoreCase))
        {
            // Legacy target topics are retained for cleanup, never for new outbound messages.
            string chat = ReadString(settings, "channel_device_id");
            return new ChannelAttachmentRoute
            {
                PrimaryCredentialField = "bot_token",
                ProviderDisplayName = "Telegram",
                ConversationId = chat,
                ExternalUserId = chat,
            };
        }

        return new ChannelAttachmentRoute();
    }
}
