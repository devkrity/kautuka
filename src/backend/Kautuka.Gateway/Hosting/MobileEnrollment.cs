using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Infrastructure.Egress;

namespace Kautuka.Gateway.Hosting;

// Mounted only in Gateway. The relay and phone never receive the OAuth secret.
internal static class MobileEnrollment
{
    internal const string ConfigPath = "/run/kautuka/mobile-enrollment.json";
    private const string MobileTag = "tag:kautuka-mobile";
    private static readonly Uri TokenEndpoint = new("https://api.tailscale.com/api/v2/oauth/token");
    private static readonly Uri KeysEndpoint = new("https://api.tailscale.com/api/v2/tailnet/-/keys");

    internal static bool Available => OperatingSystem.IsLinux() && File.Exists(ConfigPath);

    internal static async Task<string?> ReadLegacyAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux() || !Available) return null;
        var config = new FileInfo(ConfigPath);
        if (config.LinkTarget is not null || config.Length > 8192 ||
            (config.UnixFileMode & ~(UnixFileMode.UserRead | UnixFileMode.UserWrite)) != 0)
            throw new InvalidOperationException("Check legacy enrollment file permissions.");
        return await File.ReadAllTextAsync(ConfigPath, ct).ConfigureAwait(false);
    }

    internal static async Task<bool> AddKeyAsync(HttpContext context, string user, bool away, JsonObject invitation)
    {
        if (context.Features.Get<RemoteConnection>() is not null) return false;
        try
        {
            if (!OperatingSystem.IsLinux()) return false;
            var transport = context.RequestServices.GetRequiredService<GatewayOutboundHttpTransport>();
            using HttpMessageHandler? handler = transport.CreateScopedHandler(
                () => new GatewayEgressScope(user, null, null, "mobile-enrollment", null, PublicOnly: true));
            if (handler is null) return false;
            using var http = new HttpClient(handler, disposeHandler: false)
            {
                Timeout = TimeSpan.FromSeconds(12),
                MaxResponseContentBufferSize = 32768,
            };
            var vault = context.RequestServices.GetService<MobileEnrollmentVault>();
            string? grant = vault is null ? null : await vault.ReadAsync(context.RequestAborted).ConfigureAwait(false);
            if (grant is null)
            {
                var json = await ReadLegacyAsync(context.RequestAborted).ConfigureAwait(false);
                return json is not null && await IssueAsync(http, json, away, invitation, context.RequestAborted).ConfigureAwait(false);
            }
            return await IssueAsync(http, grant, away, invitation, context.RequestAborted,
                context.RequestServices.GetRequiredService<RemoteDeviceStore>()).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Do not copy upstream bodies, request headers or secret-bearing parser errors into diagnostics.
            return false;
        }
    }

    internal static async Task<bool> IssueAsync(HttpClient http, string json, bool away, JsonObject invitation,
        CancellationToken ct, RemoteDeviceStore? store = null)
    {
        using var configuration = JsonDocument.Parse(json);
        var settings = configuration.RootElement;
        string? peer = settings.GetProperty("peer").GetString();
        string? clientId = settings.GetProperty("clientId").GetString();
        string? secret = settings.GetProperty("clientSecret").GetString();
        if (!IPAddress.TryParse(peer, out var ip) || ip.ToString() != peer ||
            ip.GetAddressBytes() is not [100, >= 64 and <= 127, _, _] ||
            string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(secret)) return false;

        bool cleanup = store is not null && settings.GetProperty("serverMarker").GetString() is { Length: 64 };
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = clientId,
            ["client_secret"] = secret,
            ["scope"] = cleanup ? "auth_keys devices:posture_attributes" : "auth_keys",
            ["tags"] = MobileTag,
        });
        using var auth = await http.PostAsync(TokenEndpoint, form, ct).ConfigureAwait(false);
        if (!auth.IsSuccessStatusCode) return false;
        using var token = JsonDocument.Parse(await auth.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
        string? access = token.RootElement.GetProperty("access_token").GetString();
        if (string.IsNullOrWhiteSpace(access)) return false;

        int lifetime = away ? 86400 : 300;
        var body = new JsonObject
        {
            ["expirySeconds"] = lifetime,
            ["capabilities"] = new JsonObject
            {
                ["devices"] = new JsonObject
                {
                    ["create"] = new JsonObject
                    {
                        ["reusable"] = false,
                        ["ephemeral"] = false,
                        ["preauthorized"] = true,
                        ["tags"] = new JsonArray(JsonValue.Create(MobileTag)),
                    },
                },
            },
        };
        string marker = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        if (cleanup)
            body["capabilities"]!["devices"]!["create"]!["nodeAttributes"] = new JsonObject { ["custom:kautuka-pairing"] = marker };
        using var request = new HttpRequestMessage(HttpMethod.Post, KeysEndpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        request.Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return false;
        using var issued = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
        var result = issued.RootElement;
        if (store is not null)
        {
            string keyId = result.GetProperty("id").GetString()!;
            if (!store.AttachAuthKey(invitation["id"]!.GetValue<string>(), keyId, marker))
            {
                await MobileSetup.RevokeAsync(http, access, keyId).ConfigureAwait(false);
                return false;
            }
        }
        var create = result.GetProperty("capabilities").GetProperty("devices").GetProperty("create");
        var tags = create.GetProperty("tags");
        string? key = result.GetProperty("key").GetString();
        if (store is not null && (key is null || MobileSetup.KeyId(key, "tskey-auth-") != result.GetProperty("id").GetString()))
            return false;
        if (cleanup && (!create.TryGetProperty("nodeAttributes", out var attributes) || attributes.GetPropertyCount() != 1 ||
            attributes.GetProperty("custom:kautuka-pairing").GetString() != marker)) return false;
        if (create.GetProperty("reusable").GetBoolean() || create.GetProperty("ephemeral").GetBoolean()
            || !create.GetProperty("preauthorized").GetBoolean() || tags.GetArrayLength() != 1
            || tags[0].GetString() != MobileTag || key is null || !key.StartsWith("tskey-auth-", StringComparison.Ordinal)
            || key.Length is <= 11 or > 512 || key.Any(char.IsWhiteSpace)) return false;
        var expires = result.GetProperty("expires").GetDateTimeOffset();
        var created = result.GetProperty("created").GetDateTimeOffset();
        if (expires <= DateTimeOffset.UtcNow || expires <= created || expires - created > TimeSpan.FromSeconds(lifetime + 1))
            return false;

        invitation["key"] = key;
        invitation["peer"] = peer;
        return true;
    }
}
