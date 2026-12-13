using System.Security.Cryptography;
using System.Text;

namespace Kautuka.Gateway.Domain.Memory;

internal static partial class ExplicitMemory
{
    // A possessive alone ("my sister") does not identify the owner as the subject.
    [System.Text.RegularExpressions.GeneratedRegex(@"^\s*(?:I\s+|my\s+(?:favo[u]?rite|preferred|usual|regular)\s+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex DirectOwner();

    internal static string? Subject(string text) => DirectOwner().IsMatch(text) ? "self" : null;

    // Protect hand-written notes. Only a single first-person preference with
    // the very same attribute can enter the ordinary verified replacement path.
    [System.Text.RegularExpressions.GeneratedRegex(@"^\s*my\s+((?:favou?rite|preferred|usual|regular)\s+[\p{L}-]+(?:\s+[\p{L}-]+){0,4})\s+is\s+[^.;!?\r\n]+[.!]?\s*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, 100)]
    private static partial System.Text.RegularExpressions.Regex Preference();

    internal static bool CanCorrect(GatewayMemoryFact prior, string message)
    {
        if (prior.Source != "owner" || prior.SubjectKey != "self" || !prior.Id.StartsWith("explicit-", StringComparison.Ordinal))
            return false;
        var before = Preference().Match(prior.Content);
        var after = Preference().Match(message);
        return before.Success && after.Success
            && string.Equals(before.Groups[1].Value, after.Groups[1].Value, StringComparison.OrdinalIgnoreCase)
            && !prior.Content.Contains(" and ", StringComparison.OrdinalIgnoreCase)
            && !message.Contains(" and ", StringComparison.OrdinalIgnoreCase);
    }

    internal static string? ReadCommand(string message)
    {
        foreach (string prefix in new[] { "remember that", "please remember that", "remember this", "please remember this", "remember:", "/remember" })
        {
            if (message.TrimEnd('.', '!', '?').Equals(prefix, StringComparison.OrdinalIgnoreCase)) return string.Empty;
            if (message.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && (prefix.EndsWith(':') || char.IsWhiteSpace(message[prefix.Length])))
                return message[prefix.Length..].Trim();
        }
        return null;
    }

    internal static GatewayMemoryFact CreateFact(string agent, string owner, string session, string messageId, string note)
    {
        string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', agent, owner, session, messageId))));
        string now = DateTimeOffset.UtcNow.ToString("O");
        return new GatewayMemoryFact($"explicit-{id}", "agent", agent, owner, note, note, "general", "owner", 1, now, now, session)
        {
            EvidenceFingerprint = MemoryClaimEvidence.Hash(MemoryClaimEvidence.Normalize(note)),
            SubjectKey = Subject(note),
            SourceQuote = Subject(note) is null ? null : note
        };
    }
}
