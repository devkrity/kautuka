namespace Kautuka.Gateway.Domain.Sessions;

internal sealed class SessionTitleService : ISessionTitleService
{
    private const int maxTitleLength = 60;
    private const string defaultTitle = "New Chat";

    public string InitialTitle(string? originator = null) => FormatGeneratedTitle(defaultTitle, originator);

    public string ResolveTitle(string currentTitle, string? originator, string targetType, string targetId, IReadOnlyList<GatewayMessage> messages)
    {
        if (!ShouldGenerateTitle(currentTitle, originator, targetType, targetId))
        {
            return currentTitle;
        }

        GatewayMessage? firstUserMessage = messages.FirstOrDefault(static item =>
            string.Equals(item.Role, "user", StringComparison.OrdinalIgnoreCase)
            && !item.Internal);
        if (firstUserMessage is null || string.IsNullOrWhiteSpace(firstUserMessage.Content))
        {
            return currentTitle;
        }

        string normalized = firstUserMessage.Content.Trim();
        string generatedTitle = normalized.Length <= maxTitleLength
            ? normalized
            : $"{normalized[..maxTitleLength]}...";
        return FormatGeneratedTitle(generatedTitle, originator, currentTitle);
    }

    private static bool ShouldGenerateTitle(string currentTitle, string? originator, string targetType, string targetId)
    {
        if (string.IsNullOrWhiteSpace(currentTitle))
        {
            return true;
        }

        if (string.Equals(currentTitle, FormatGeneratedTitle(defaultTitle, originator, currentTitle), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(currentTitle, defaultTitle, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return string.Equals(currentTitle, $"{targetType}:{targetId}", StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatGeneratedTitle(string title, string? originator, string? currentTitle = null)
    {
        string prefix = ResolvePrefix(originator, currentTitle);
        return string.IsNullOrEmpty(prefix) ? title : $"[{prefix}] {title}";
    }

    internal static string ResolvePrefix(string? originator, string? currentTitle = null)
    {
        if (originator?.StartsWith("channel:", StringComparison.OrdinalIgnoreCase) == true)
        {
            string display = new(originator[8..].Where(static character => !char.IsControl(character) && character is not ('[' or ']')).Take(40).ToArray());
            return string.IsNullOrWhiteSpace(display) ? "Channel" : display;
        }
        // Preserve historical generated display without a provider catalogue in Gateway.
        // Matching is presentation only and never establishes channel authority.
        int closingBracket = currentTitle?.IndexOf("] ", StringComparison.Ordinal) ?? -1;
        if (currentTitle?.StartsWith('[') == true && closingBracket > 1)
        {
            string historical = currentTitle[1..closingBracket];
            if (string.Equals(historical, originator?.Trim(), StringComparison.OrdinalIgnoreCase))
                return historical;
        }
        return NormalizeOrigin(originator) switch
        {
            "AUTOPILOT" => "Autopilot",
            "CHANNEL" => "Channel",
            "AGENT_TOOL" => "Tool",
            _ => "Chat",
        };
    }

    private static string NormalizeOrigin(string? originator)
    {
        if (string.IsNullOrWhiteSpace(originator))
        {
            return "CHAT";
        }

        return originator.Trim().ToUpperInvariant();
    }
}
