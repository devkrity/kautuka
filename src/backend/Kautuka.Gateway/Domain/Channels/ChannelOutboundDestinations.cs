namespace Kautuka.Gateway.Domain.Channels;

internal sealed record ChannelOutboundDestination(
    GatewayChannelRegistration Registration,
    string ConversationId,
    string? ConversationThreadId);

/// <summary>
/// Resolves the owner's linked chat destinations for a user-visible outbound message.
/// Preserve the exact source conversation, and mirror to each other provider's paired DM.
/// Provider-specific agent bots remain the destination for their own provider.
/// </summary>
internal static class ChannelOutboundDestinations
{
    public static List<(GatewayChannelRegistration Registration, string ChatId)> OwnerMirrors(
        IChannelAttachmentRegistry attachments, string userId, string? eventAgentId)
    {
        List<(GatewayChannelRegistration Registration, string ChatId)> destinations = [];
        foreach (GatewayChannelRegistration linked in attachments.GetActiveChatRegistrations(userId))
        {
            string chatId = linked.Route.ConversationId;
            if (linked.OwnerUserId == userId && CanRoute(linked)
                && destinations.All(item => item.Registration.Id != linked.Id))
                destinations.Add((linked, chatId));
        }
        if (!string.IsNullOrWhiteSpace(eventAgentId)
            && attachments.TryResolveAgentBot(userId, eventAgentId, out string? agentRegistrationId, out string? agentChatId)
            && !string.IsNullOrWhiteSpace(agentRegistrationId)
            && !string.IsNullOrWhiteSpace(agentChatId)
            && attachments.TryGetRegistration(agentRegistrationId, out GatewayChannelRegistration? agentRegistration)
            && agentRegistration is not null && CanRoute(agentRegistration)
            && agentRegistration.OwnerUserId == userId
            && agentRegistration.Route.ConversationId == agentChatId
            && destinations.All(item => item.Registration.Id != agentRegistration.Id))
        {
            destinations.RemoveAll(item => string.Equals(item.Registration.ChannelType, agentRegistration.ChannelType, StringComparison.OrdinalIgnoreCase));
            destinations.Add((agentRegistration, agentChatId));
        }
        return destinations;
    }

    internal static bool CanRoute(GatewayChannelRegistration registration)
        => registration.IsActive
            && !string.IsNullOrWhiteSpace(registration.Route.ConversationId)
            && (!registration.Route.PairedDirectMessage || !string.IsNullOrWhiteSpace(registration.Route.ExternalUserId));

    internal static bool IsOwnerOnlyMirror(GatewayChannelRegistration registration, string chatId, string owner)
        => registration.OwnerUserId == owner && registration.Route.PairedDirectMessage
            && !string.IsNullOrWhiteSpace(registration.Route.ExternalUserId)
            && !string.IsNullOrWhiteSpace(chatId) && chatId == registration.Route.ConversationId;

    internal static bool MatchesRecipient(GatewayChannelRegistration registration, string chatId, string externalUserId)
        => !string.IsNullOrWhiteSpace(chatId) && chatId == registration.Route.ConversationId
            && (!registration.Route.PairedDirectMessage
                || (!string.IsNullOrWhiteSpace(externalUserId) && externalUserId == registration.Route.ExternalUserId));

    public static string? ResolveExternalUserId(GatewayChannelRegistration registration, string conversationId)
        => conversationId == registration.Route.ConversationId ? registration.Route.ExternalUserId : null;

    public static ChannelOutboundDestination[] Resolve(
        IChannelAttachmentRegistry attachments,
        GatewayChannelRegistration source,
        string sourceConversationId,
        string? sourceThreadId)
    {
        ArgumentNullException.ThrowIfNull(attachments);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceConversationId);

        if (!source.IsActive || (source.Route.PairedDirectMessage && !IsOwnerOnlyMirror(source, sourceConversationId, source.OwnerUserId)))
            return [];

        List<ChannelOutboundDestination> destinations = [new(source, sourceConversationId, sourceThreadId)];
        foreach ((GatewayChannelRegistration linked, string conversationId) in OwnerMirrors(attachments, source.OwnerUserId, null))
        {
            if (linked.Id == source.Id || string.Equals(linked.ChannelType, source.ChannelType, StringComparison.OrdinalIgnoreCase)) continue;
            destinations.Add(new(linked, conversationId, null));
        }

        return [.. destinations];
    }
}
