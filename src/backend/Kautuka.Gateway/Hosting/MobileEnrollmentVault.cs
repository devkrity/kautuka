using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Infrastructure.Credentials;

namespace Kautuka.Gateway.Hosting;

// The reserved system namespace excludes these values from both runtime credential
// resolution and the generic credential management API. Never cache decrypted data.
internal sealed class MobileEnrollmentVault(CredentialResolverService resolver)
{
    private const string Key = "kautuka.internal.mobile.enrollment.v1";

    internal async Task<bool> IsConfiguredAsync(CancellationToken ct)
        => (await resolver.ListSystemKeysAsync(ct).ConfigureAwait(false)).Contains(Key, StringComparer.Ordinal);

    internal async Task SaveAsync(string peer, string clientId, string clientSecret, CancellationToken ct, string ownerId = "", string serverMarker = "", string nodeId = "")
    {
        if ((nodeId.Length != 0 && !MobileSetup.SafeId(nodeId)) || !Valid(peer, clientId, clientSecret, ownerId, serverMarker))
            throw new ArgumentException("Invalid mobile enrollment configuration.");

        // Replace the whole grant in one mutation so rotations never mix credentials.
        var grant = new JsonObject
        {
            ["peer"] = peer,
            ["clientId"] = clientId,
            ["clientSecret"] = clientSecret,
            ["ownerId"] = ownerId,
            ["serverMarker"] = serverMarker,
        };
        if (nodeId.Length != 0) grant["nodeId"] = nodeId;
        var entries = new Dictionary<string, string>(StringComparer.Ordinal) { [Key] = grant.ToJsonString() };
        if (await resolver.SetSystemAsync(entries, ct).ConfigureAwait(false) != 1)
            throw new InvalidOperationException("Mobile enrollment was not saved.");
    }

    internal async Task<string?> ReadAsync(CancellationToken ct)
    {
        string? value = await resolver.GetSystemAsync(Key, ct).ConfigureAwait(false);
        if (value is null) return null;
        try
        {
            using var grant = JsonDocument.Parse(value);
            var root = grant.RootElement;
            if (root.ValueKind == JsonValueKind.Object && (root.GetPropertyCount() == 5 && !root.TryGetProperty("nodeId", out _)
                    || root.GetPropertyCount() == 6 && MobileSetup.SafeId(Field(root, "nodeId")))
                && Valid(Field(root, "peer"), Field(root, "clientId"), Field(root, "clientSecret"),
                    Field(root, "ownerId"), Field(root, "serverMarker")))
                return value;
        }
        catch (JsonException)
        {
            // Do not include parser details or the secret in operator-facing errors.
        }
        throw new InvalidOperationException("Invalid stored mobile enrollment configuration.");
    }

    internal async Task DeleteAsync(CancellationToken ct)
        => _ = await resolver.DeleteSystemAsync(Key, ct).ConfigureAwait(false);

    private static string? Field(JsonElement root, string key)
        => root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // Discovery may still be pending. Only a canonical tailnet address may replace the empty peer.
    private static bool Valid(string? peer, string? clientId, string? clientSecret, string? ownerId, string? serverMarker)
        => (peer is { Length: 0 } || (IPAddress.TryParse(peer, out var address) && address.ToString() == peer
            && address.GetAddressBytes() is [100, >= 64 and <= 127, _, _]))
            && Identifier(clientId, 512) && Identifier(clientSecret, 4096)
            && (ownerId is { Length: 0 } || Identifier(ownerId, 256))
            && (serverMarker is { Length: 0 } || (serverMarker is { Length: 64 } && serverMarker.All(char.IsAsciiHexDigitLower)));

    private static bool Identifier(string? value, int maximum)
        => value is { Length: > 0 } && value.Length <= maximum
            && !value.Any(static c => char.IsControl(c) || char.IsWhiteSpace(c) || char.IsSurrogate(c));
}
