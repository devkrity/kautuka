using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Kautuka.Gateway.Domain.Memory;

internal static partial class MemoryClaimEvidence
{
    // Tie a generated claim to a statement in the owner's message across jobs and rewordings.
    internal static string? Identify(string message, GatewayMemoryFact fact, int claimCount)
    {
        var clauses = Boundaries().Split(message).Select(Normalize).Where(s => s.Length > 0).ToArray();
        if (clauses.Length == 1 && claimCount == 1) return Hash(clauses[0]);
        string content = Normalize(fact.Content);
        var matches = clauses.Where(c => c.Length >= 8 && content.Contains(c, StringComparison.Ordinal)).ToArray();
        return matches.Length == 1 ? Hash(matches[0]) : null;
    }

    internal static string Normalize(string text) => string.Join(' ', Words().Matches(text).Select(m => m.Value.ToUpperInvariant()));
    internal static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    [GeneratedRegex(@"[.!?;\r\n]+|\band\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Boundaries();

    [GeneratedRegex(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex Words();
}
