using System.Net;
using System.Net.Http.Headers;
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

    internal static async Task<bool> AddKeyAsync(HttpContext context, string user, bool away, JsonObject invitation)
    {
        if (!Available || context.Features.Get<RemoteConnection>() is not null) return false;
        try
        {
            var config = new FileInfo(ConfigPath);
            if (config.LinkTarget is not null || config.Length > 8192 ||
                (config.UnixFileMode & ~(UnixFileMode.UserRead | UnixFileMode.UserWrite)) != 0)
                return false;
            var transport = context.RequestServices.GetRequiredService<GatewayOutboundHttpTransport>();
            using HttpMessageHandler? handler = transport.CreateScopedHandler(
                () => new GatewayEgressScope(user, null, null, "mobile-enrollment", null, PublicOnly: true));
            if (handler is null) return false;
            using var http = new HttpClient(handler, disposeHandler: false)
            {
                Timeout = TimeSpan.FromSeconds(12),
                MaxResponseContentBufferSize = 32768,
            };
            string json = await File.ReadAllTextAsync(ConfigPath, context.RequestAborted).ConfigureAwait(false);
            return await IssueAsync(http, json, away, invitation, context.RequestAborted).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException
            or OperationCanceledException or JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
        {
            // Do not copy upstream bodies, request headers or secret-bearing parser errors into diagnostics.
            return false;
        }
    }

    internal static async Task<bool> IssueAsync(HttpClient http, string json, bool away, JsonObject invitation, CancellationToken ct)
    {
        using var configuration = JsonDocument.Parse(json);
        var settings = configuration.RootElement;
        string? peer = settings.GetProperty("peer").GetString();
        string? clientId = settings.GetProperty("clientId").GetString();
        string? secret = settings.GetProperty("clientSecret").GetString();
        if (!IPAddress.TryParse(peer, out var ip) || ip.ToString() != peer ||
            ip.GetAddressBytes() is not [100, >= 64 and <= 127, _, _] ||
            string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(secret)) return false;

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = clientId,
            ["client_secret"] = secret,
            ["scope"] = "auth_keys",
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
        using var request = new HttpRequestMessage(HttpMethod.Post, KeysEndpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        request.Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return false;
        using var issued = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
        var result = issued.RootElement;
        var create = result.GetProperty("capabilities").GetProperty("devices").GetProperty("create");
        var tags = create.GetProperty("tags");
        string? key = result.GetProperty("key").GetString();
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
