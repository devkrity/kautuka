using System.Security.Cryptography;
using System.Text;

namespace Kautuka.Gateway.Domain.Memory;

internal static class ExplicitMemory
{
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
        { EvidenceFingerprint = MemoryClaimEvidence.Hash(MemoryClaimEvidence.Normalize(note)) };
    }
}
