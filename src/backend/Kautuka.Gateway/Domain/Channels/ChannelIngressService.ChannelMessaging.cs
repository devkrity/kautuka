using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Kautuka.Gateway.Infrastructure.Observability;

namespace Kautuka.Gateway.Domain.Channels;

internal sealed partial class ChannelIngressService
{
    public async Task<ChannelIngressResult> ReportIntakeFailureAsync(ChannelInboundEvent evt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(evt.ChannelType) || string.IsNullOrWhiteSpace(evt.OwnerUserId))
            return new(false, "unsupported_event", "Intake notice has no registration owner.");

        await attachmentRegistry.RefreshAttachmentAsync(evt.RegistrationId, evt.OwnerUserId, cancellationToken).ConfigureAwait(false);
        if (!attachmentRegistry.TryGetRegistration(evt.RegistrationId, out GatewayChannelRegistration? registration))
            return new(false, "channel_notice_pending", "Channel registration is unavailable.");
        if (registration is not { IsActive: true }
            || !string.Equals(registration.ChannelType, evt.ChannelType, StringComparison.OrdinalIgnoreCase)
            || !ChannelOutboundDestinations.IsOwnerOnlyMirror(registration, evt.ConversationId, evt.OwnerUserId)
            || registration.Route.ExternalUserId != evt.ExternalUserId)
            return new(false, "not_owner_dm", "Intake notices require a linked owner direct message.");

        string notice = $"Kautuka couldn't accept your {registration.Route.ProviderDisplayName} message. Please send it again.";
        string actionId = registration.ChannelType + "-intake-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{evt.RegistrationId}\0{evt.EventId}")));
        outboxStore.EnqueueOnce(actionId, registration.ChannelType, registration.Id, "send_text",
            JsonSerializer.Serialize(new ChannelTextMessageAction(evt.ConversationId, evt.ConversationThreadId, notice),
                ChannelContractsJsonContext.Default.ChannelTextMessageAction), registration.OwnerUserId);
        return new(true, ChannelInboundEventTypes.IntakeFailed, notice);
    }

    private async Task<bool> SendChannelMessageAsync(
        GatewayChannelRegistration registration,
        string chatId,
        string text,
        string? messageThreadId,
        CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        AgentRunHostCallTracer.AgentRunTraceContext? traceContext = AgentRunHostCallTracer.CaptureCurrentRunTraceContext();
        ChannelOutboundDestination[] destinations = ChannelOutboundDestinations.Resolve(
            attachmentRegistry, registration, chatId, messageThreadId);
        if (destinations.Length == 0) return false;
        foreach (ChannelOutboundDestination destination in destinations)
        {
            outboxStore.Enqueue(
                destination.Registration.ChannelType,
                destination.Registration.Id,
                "send_text",
                JsonSerializer.Serialize(
                    new ChannelTextMessageAction(destination.ConversationId, destination.ConversationThreadId,
                        string.IsNullOrWhiteSpace(text) ? "(empty response)" : text, null),
                    ChannelContractsJsonContext.Default.ChannelTextMessageAction),
                null,
                traceContext?.RunId,
                traceContext?.TraceParent,
                traceContext?.TraceState,
                registration.OwnerUserId);
        }
        return await Task.FromResult(true).ConfigureAwait(false);
    }

    private async Task RunChannelTypingLoopAsync(
        GatewayChannelRegistration registration,
        string chatId,
        string? messageThreadId,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await SendChannelTypingAsync(registration, chatId, messageThreadId, cancellationToken).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromSeconds(4), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task SendChannelTypingAsync(
        GatewayChannelRegistration registration,
        string chatId,
        string? messageThreadId,
        CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        AgentRunHostCallTracer.AgentRunTraceContext? traceContext = AgentRunHostCallTracer.CaptureCurrentRunTraceContext();
        outboxStore.Enqueue(
            registration.ChannelType,
            registration.Id,
            "send_chat_action",
            JsonSerializer.Serialize(new ChannelChatAction(chatId, messageThreadId, "typing"), ChannelContractsJsonContext.Default.ChannelChatAction),
            null,
            traceContext?.RunId,
            traceContext?.TraceParent,
            traceContext?.TraceState,
            registration.OwnerUserId);
        await Task.CompletedTask.ConfigureAwait(false);
    }
}
