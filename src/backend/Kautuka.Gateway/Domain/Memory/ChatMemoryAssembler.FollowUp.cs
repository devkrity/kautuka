using System.Text.RegularExpressions;

namespace Kautuka.Gateway.Domain.Memory;

internal sealed partial class ChatMemoryAssembler
{
    // An empty topic intentionally returns no facts for this owner comparison.
    private string? ResolveSelfFollowUp(string locator, string agent, string owner, string session,
        string query, double confidence, int limit)
    {
        if (!OwnerComparison().IsMatch(query.Trim())) return null;
        if (!state.Sessions.TryGetValue(session, out var current) || current.TargetType != "agent"
            || current.TargetId != agent || current.OwnerUserId != owner) return string.Empty;
        var previous = current.Messages.LastOrDefault(m => m.Role == "user" && !m.Internal && !m.Compact);
        if (previous?.Source != "narad" || string.IsNullOrWhiteSpace(previous.Content)) return string.Empty;
        var anchors = repository.Search(locator, agent, owner, previous.Content, confidence, limit, []);
        return ComparisonTopic(previous.Content, anchors);
    }

    internal static string ComparisonTopic(string previousQuestion, IReadOnlyList<GatewayMemoryFact> matches)
    {
        string questionWords = " " + string.Join(' ', FollowUpWords().Matches(previousQuestion).Select(m => m.Value)) + " ";
        foreach (var fact in matches)
        {
            if (fact.SubjectKey?.StartsWith("named:", StringComparison.Ordinal) != true) continue;
            string name = fact.SubjectKey["named:".Length..];
            var nameWords = FollowUpWords().Matches(name).Select(m => m.Value).ToArray();
            if (nameWords.Length == 0 || !questionWords.Contains(" " + string.Join(' ', nameWords) + " ", StringComparison.OrdinalIgnoreCase))
                continue;
            var topic = FollowUpWords().Matches(fact.Title).Select(m => m.Value)
                .Where(w => w.Length > 1 && !nameWords.Contains(w, StringComparer.OrdinalIgnoreCase)
                    && !genericTitleWords.Contains(w));
            string result = string.Join(' ', topic);
            if (result.Length != 0) return result;
        }
        return string.Empty;
    }

    private static readonly HashSet<string> genericTitleWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "and", "at", "by", "for", "from", "in", "of", "on", "the", "to", "with",
        "current", "fact", "general", "habit", "owner", "preference", "routine", "usual"
    };

    [GeneratedRegex(@"^(?:(?:and\s+)?(?:what|how)\s+about\s+(?:me|mine)|and\s+(?:me|mine))\s*[?!.]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OwnerComparison();

    [GeneratedRegex(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex FollowUpWords();
}
