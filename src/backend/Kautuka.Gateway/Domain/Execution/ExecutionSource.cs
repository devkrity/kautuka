namespace Kautuka.Gateway.Domain.Execution;

internal static class ExecutionSource
{
    public static bool AllowsExplicitMemory(string? source, ChannelExecutionContext? channel)
        => channel is not null || source?.ToUpperInvariant() is null or "CHAT" or "WEB" or "BROWSER" or "CHANNEL" or "NARAD";

    public static bool RequiresBusySessionQueue(string? source, ChannelExecutionContext? channel)
        => channel is not null || source?.Trim().ToUpperInvariant() is "CHANNEL" or "NARAD" or "BROWSER";

    // Prompt classification is presentation only. Authorization uses the trusted typed context.
    public static bool IsDirectConversation(string? source)
        => source?.ToUpperInvariant() is "WEB" or "CHAT" or "BROWSER" or "CHANNEL" or "NARAD";
}
