using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Infrastructure.Egress;
using Kautuka.NetworkAccess.Client;

namespace Kautuka.Gateway.Hosting;

// This service is only registered for the appliance Gateway with scoped CONNECT egress.
// The administrator token is confined to two short requests, never saved in the vault.
internal sealed partial class MobileSetup(MobileEnrollmentVault vault, GatewayOutboundHttpTransport transport, INetworkAccessChecker checker) : IDisposable
{
    internal const string Api = "https://api.tailscale.com/api/v2/";
    internal const string ServerTag = "tag:kautuka-remotehost";
    internal const string PhoneTag = "tag:kautuka-mobile";
    internal const string ConsentFile = "/run/kautuka/gateway-remote/owner-enabled";
    internal static void SignalConsent()
    {
        if (!OperatingSystem.IsLinux() || File.Exists(ConsentFile)) return;
        using var file = new FileStream(ConsentFile, new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        });
    }
    internal const string BootstrapFile = "/run/kautuka/gateway-remote/enroll-once";
    internal const string Scopes = "auth_keys devices:core devices:posture_attributes";
    internal const string BasicScopes = "auth_keys devices:core:read";
    internal const string Policy = """
        {
          "tagOwners":{"tag:kautuka-mobile":["autogroup:admin"],"tag:kautuka-remotehost":["autogroup:admin"]},
          "acls":[],
          "grants":[{"src":["tag:kautuka-mobile"],"dst":["tag:kautuka-remotehost"],"ip":["tcp:443"]}]
        }
        """;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly byte[] reviewKey = RandomNumberGenerator.GetBytes(32);

    public void Dispose() => gate.Dispose();

#pragma warning disable CA2000 // Returned HttpClient owns the scoped handler.
    internal HttpClient Client(string owner, int responseLimit = 512 * 1024)
        => CreateClient(transport, checker, owner, responseLimit);

    internal static HttpClient CreateClient(GatewayOutboundHttpTransport transport,
        INetworkAccessChecker checker, string owner, int responseLimit)
    {
        var handler = transport.CreateScopedHandler(
            () => new GatewayEgressScope(owner, null, null, "mobile-enrollment", null, PublicOnly: true))
            ?? throw new InvalidOperationException("Managed network egress unavailable.");
        return new HttpClient(new NetworkAccessCheckHandler(checker, handler))
        {
            Timeout = TimeSpan.FromSeconds(12),
            MaxResponseContentBufferSize = responseLimit,
        };
    }
#pragma warning restore CA2000

    internal static async Task<(JsonObject Body, string? ETag)> SendAsync(HttpClient client, HttpMethod method,
        string path, string token, string? body, CancellationToken ct, string? match = null)
    {
        using var request = new HttpRequestMessage(method, Api + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (match is not null) request.Headers.IfMatch.Add(new EntityTagHeaderValue(match));
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var result = await client.SendAsync(request, ct).ConfigureAwait(false);
        if (!result.IsSuccessStatusCode) throw new HttpRequestException("Network administration failed.");
        string raw = await result.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return (string.IsNullOrWhiteSpace(raw) ? new JsonObject() :
            JsonNode.Parse(raw)?.AsObject() ?? throw new JsonException(), result.Headers.ETag?.ToString());
    }

    internal static bool SafeId(string? id) => id is { Length: > 0 and <= 128 } && id.All(char.IsAsciiLetterOrDigit);

    internal static async Task<JsonObject> ReviewAsync(HttpClient client, string token, string user, byte[] key, CancellationToken ct)
    {
        var (policy, etag) = await SendAsync(client, HttpMethod.Get, "tailnet/-/acl", token, null, ct).ConfigureAwait(false);
        var (inventory, _) = await SendAsync(client, HttpMethod.Get, "tailnet/-/devices", token, null, ct).ConfigureAwait(false);
        int count = inventory["devices"]!.AsArray().Count;
        string state = "shared";
        var (keys, _) = await SendAsync(client, HttpMethod.Get, "tailnet/-/keys?all=true", token, null, ct).ConfigureAwait(false);
        if (count == 0 && !string.IsNullOrWhiteSpace(etag) && keys["keys"] is JsonArray { Count: 1 } active &&
            active[0]?["keyType"]?.GetValue<string>() == "api" && active[0]?["id"]?.GetValue<string>() == KeyId(token, "tskey-api-"))
        {
            if (JsonNode.DeepEquals(policy, JsonNode.Parse(Policy))) state = "compatible";
            // If-Match: "ts-default" on the write is the authoritative test. A custom
            // allow-all policy that looks like the default must still be rejected.
            else if (policy["grants"] is JsonArray { Count: 1 } grants &&
                    JsonNode.DeepEquals(grants[0], JsonNode.Parse("""{"src":["*"],"dst":["*"],"ip":["*"]}""")) ||
                policy["acls"] is JsonArray { Count: 1 } rules &&
                    JsonNode.DeepEquals(rules[0], JsonNode.Parse("""{"action":"accept","src":["*"],"dst":["*:*"]}""")))
                state = "new";
        }
        string proof = Convert.ToHexStringLower(HMACSHA256.HashData(key,
            Encoding.UTF8.GetBytes($"{user}\n{token}\n{etag}\n{state}\n{count}")));
        return new JsonObject { ["state"] = state, ["deviceCount"] = count, ["revision"] = proof };
    }

    internal static async Task ApplyPolicyAsync(HttpClient client, string token, CancellationToken ct)
    {
        var (validation, _) = await SendAsync(client, HttpMethod.Post, "tailnet/-/acl/validate", token, Policy, ct).ConfigureAwait(false);
        if (validation.Count != 0) throw new InvalidOperationException("Policy validation failed.");
        await SendAsync(client, HttpMethod.Post, "tailnet/-/acl", token, Policy, ct, "\"ts-default\"").ConfigureAwait(false);
        var (saved, _) = await SendAsync(client, HttpMethod.Get, "tailnet/-/acl", token, null, ct).ConfigureAwait(false);
        if (!JsonNode.DeepEquals(saved, JsonNode.Parse(Policy))) throw new InvalidOperationException("Unexpected saved policy.");
    }

    internal static async Task<bool> RevokeAsync(HttpClient client, string token, string id)
    {
        if (!SafeId(id)) return false;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            // DELETE has no JSON response contract. A successful non-object
            // response must not turn a completed revocation into a failure.
            using var request = new HttpRequestMessage(HttpMethod.Delete, Api + "tailnet/-/keys/" + id);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (Exception error) when (error is not OutOfMemoryException) { return false; }
    }

    internal static string KeyId(string key, string prefix)
    {
        if (!key.StartsWith(prefix, StringComparison.Ordinal) || key.Length > 512 || key.Any(char.IsWhiteSpace))
            throw new InvalidOperationException("Invalid credential.");
        int end = key.IndexOf('-', prefix.Length);
        if (end < 0 || end == key.Length - 1 || !SafeId(key[prefix.Length..end]))
            throw new InvalidOperationException("Invalid credential.");
        return key[prefix.Length..end];
    }

    internal static async Task<(string Id, string Secret)> CreateClientAsync(HttpClient client, string token, bool cleanup, CancellationToken ct)
    {
        var (grant, _) = await SendAsync(client, HttpMethod.Post, "tailnet/-/keys", token,
            cleanup ? """{"keyType":"client","description":"Kautuka mobile devices","scopes":["auth_keys","devices:core","devices:posture_attributes"],"tags":["tag:kautuka-mobile"]}""" :
                """{"keyType":"client","description":"Kautuka mobile enrollment","scopes":["auth_keys","devices:core:read"],"tags":["tag:kautuka-mobile"]}""", ct).ConfigureAwait(false);
        string id = grant["id"]!.GetValue<string>();
        try
        {
            string secret = grant["key"]!.GetValue<string>();
            if (!SafeId(id) || grant["keyType"]?.GetValue<string>() != "client" ||
                !JsonNode.DeepEquals(grant["tags"], new JsonArray(PhoneTag)) ||
                grant["scopes"] is not JsonArray scopes || !(cleanup ? Scopes : BasicScopes).Split(' ').ToHashSet(StringComparer.Ordinal)
                    .SetEquals(scopes.Select(static x => x!.GetValue<string>())) || KeyId(secret, "tskey-client-") != id)
                throw new InvalidOperationException("Unexpected network credential.");
            return (id, secret);
        }
        catch
        {
            await RevokeAsync(client, token, id).ConfigureAwait(false);
            throw;
        }
    }

    internal static async Task<(string Id, string Key)> CreateServerKeyAsync(HttpClient client, string token, string marker, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["expirySeconds"] = 600,
            ["capabilities"] = new JsonObject
            {
                ["devices"] = new JsonObject
                {
                    ["create"] = new JsonObject
                    {
                        ["reusable"] = false,
                        ["ephemeral"] = false,
                        ["preauthorized"] = true,
                        ["tags"] = new JsonArray(ServerTag),
                    }
                }
            },
        };
        if (marker.Length > 0)
            body["capabilities"]!["devices"]!["create"]!["nodeAttributes"] = new JsonObject { ["custom:kautuka-server"] = marker };
        var (issued, _) = await SendAsync(client, HttpMethod.Post, "tailnet/-/keys", token, body.ToJsonString(), ct).ConfigureAwait(false);
        string id = issued["id"]!.GetValue<string>();
        try
        {
            string key = issued["key"]!.GetValue<string>();
            var create = issued["capabilities"]!["devices"]!["create"]!;
            if (KeyId(key, "tskey-auth-") != id || create["reusable"]?.GetValue<bool>() != false ||
                create["ephemeral"]?.GetValue<bool>() != false || create["preauthorized"]?.GetValue<bool>() != true ||
                !JsonNode.DeepEquals(create["tags"], new JsonArray(ServerTag)) ||
                !JsonNode.DeepEquals(create["nodeAttributes"], body["capabilities"]!["devices"]!["create"]!["nodeAttributes"]) ||
                issued["expires"]!.GetValue<DateTimeOffset>() <= DateTimeOffset.UtcNow ||
                issued["expires"]!.GetValue<DateTimeOffset>() > DateTimeOffset.UtcNow.AddMinutes(11))
                throw new InvalidOperationException("Invalid server key.");
            return (id, key);
        }
        catch
        {
            await RevokeAsync(client, token, id).ConfigureAwait(false);
            throw;
        }
    }

    internal async Task<IResult> SetupAsync(JsonElement body, string user, CancellationToken ct)
    {
        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("token", out var value) ||
            value.ValueKind != JsonValueKind.String || !body.TryGetProperty("apply", out var flag) ||
            flag.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return Results.BadRequest();
        if (!await gate.WaitAsync(0, ct).ConfigureAwait(false)) return Results.Conflict();
        try
        {
            var saved = await vault.ReadAsync(ct).ConfigureAwait(false);
            using var scope = NetworkAccessContext.BeginScope(user, purpose: "mobile-enrollment");
            var previous = saved ?? await MobileEnrollment.ReadLegacyAsync(ct).ConfigureAwait(false);
            if (previous is not null)
            {
                using var repair = Client(user);
                return await RepairAsync(repair, body, user, value.GetString()!, flag.GetBoolean(), previous, saved is null, ct).ConfigureAwait(false);
            }
            if (File.Exists(BootstrapFile)) return Results.Conflict();
            using var http = Client(user);
            string token = value.GetString()!;
            string tokenId = KeyId(token, "tskey-api-");
            var review = await ReviewAsync(http, token, user, reviewKey, ct).ConfigureAwait(false);
            if (!flag.GetBoolean()) return Results.Json(review, KautukaJsonContext.Default.JsonObject);
            if (!body.TryGetProperty("revision", out var revision) || revision.GetString() != review["revision"]!.GetValue<string>() ||
                review["state"]!.GetValue<string>() is not ("new" or "compatible")) return Results.Conflict();
            bool revoked;
            try
            {
                if (review["state"]!.GetValue<string>() == "new") await ApplyPolicyAsync(http, token, ct).ConfigureAwait(false);
                var after = await ReviewAsync(http, token, user, reviewKey, ct).ConfigureAwait(false);
                if (after["state"]!.GetValue<string>() != "compatible") return Results.Conflict();
                bool cleanup = body.TryGetProperty("cleanup", out var choice) && choice.ValueKind == JsonValueKind.True;
                await ProvisionAsync(http, token, user, cleanup, ct).ConfigureAwait(false);
            }
            finally
            {
                revoked = await RevokeAsync(http, token, tokenId).ConfigureAwait(false);
            }
            return Results.Json(new JsonObject { ["state"] = "starting", ["tokenRevoked"] = revoked },
                KautukaJsonContext.Default.JsonObject);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // No exception details, Tailscale responses or form values leave this boundary.
            return Results.StatusCode(StatusCodes.Status502BadGateway);
        }
        finally { gate.Release(); }
    }

    private static async Task StageServerKeyAsync(string staging, string key, CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        using (var file = new FileStream(staging, new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        }))
        {
            await file.WriteAsync(Encoding.ASCII.GetBytes(key), ct).ConfigureAwait(false);
        }
    }

    private async Task ProvisionAsync(HttpClient http, string token, string user, bool cleanup, CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        string marker = cleanup ? Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)) : "";
        string staging = BootstrapFile + "." + Guid.NewGuid().ToString("N");
        var grant = await CreateClientAsync(http, token, cleanup, ct).ConfigureAwait(false);
        bool saved = false;
        try
        {
            // Check the grant before persisting anything or enrolling a node.
            string access = await AccessAsync(http, grant.Id, grant.Secret, cleanup, ct).ConfigureAwait(false);
            await SendAsync(http, HttpMethod.Get, "tailnet/-/devices", access, null, ct).ConfigureAwait(false);
            var server = await CreateServerKeyAsync(http, token, marker, ct).ConfigureAwait(false);
            try
            {
                await StageServerKeyAsync(staging, server.Key, ct).ConfigureAwait(false);
                await vault.SaveAsync("", grant.Id, grant.Secret, ct, user, marker).ConfigureAwait(false);
                saved = true;
                File.Move(staging, BootstrapFile);
            }
            catch
            {
                await RevokeAsync(http, token, server.Id).ConfigureAwait(false);
                if (saved) await vault.DeleteAsync(CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }
        catch
        {
            await RevokeAsync(http, token, grant.Id).ConfigureAwait(false);
            throw;
        }
        finally { File.Delete(staging); }
    }

    internal static async Task<string> AccessAsync(HttpClient http, string clientId, string secret, bool cleanup, CancellationToken ct)
    {
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = clientId,
            ["client_secret"] = secret,
            ["scope"] = cleanup ? Scopes : BasicScopes,
            ["tags"] = PhoneTag,
        });
        using var result = await http.PostAsync(new Uri(Api + "oauth/token"), form, ct).ConfigureAwait(false);
        result.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await result.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
        return doc.RootElement.GetProperty("access_token").GetString() ?? throw new JsonException();
    }

    internal static async Task<string?> DiscoverAsync(HttpClient client, string access, string marker, CancellationToken ct, Action<string>? remember = null)
    {
        if (marker.Length is not (0 or 64)) return null;
        var (inventory, _) = await SendAsync(client, HttpMethod.Get, "tailnet/-/devices", access, null, ct).ConfigureAwait(false);
        if (inventory["devices"] is not JsonArray { Count: 1 } devices || devices[0] is not JsonObject server ||
            server["authorized"]?.GetValue<bool>() != true || server["connectedToControl"]?.GetValue<bool>() != true ||
            server["isExternal"]?.GetValue<bool>() != false || !JsonNode.DeepEquals(server["tags"], new JsonArray(ServerTag))) return null;
        string id = server["nodeId"]!.GetValue<string>();
        if (!SafeId(id)) return null;
        if (marker.Length > 0)
        {
            var (attrs, _) = await SendAsync(client, HttpMethod.Get, $"device/{id}/attributes", access, null, ct).ConfigureAwait(false);
            if (attrs["attributes"]?["custom:kautuka-server"]?.GetValue<string>() != marker) return null;
        }
        foreach (var address in server["addresses"]!.AsArray())
        {
            var peer = address!.GetValue<string>();
            if (IPAddress.TryParse(peer, out var ip) && ip.ToString() == peer &&
                ip.GetAddressBytes() is [100, >= 64 and <= 127, _, _]) { remember?.Invoke(id); return peer; }
        }
        return null;
    }

    internal async Task<string> StatusAsync(CancellationToken ct)
    {
        if (!await gate.WaitAsync(0, ct).ConfigureAwait(false)) return "starting";
        try
        {
            string? saved = await vault.ReadAsync(ct).ConfigureAwait(false);
            if (saved is null)
            {
                File.Delete(ConsentFile);
                return MobileEnrollment.Available ? "legacy" : "available";
            }
            SignalConsent();
            var config = JsonNode.Parse(saved)!;
            if (config["peer"]!.GetValue<string>().Length > 0)
                return config["serverMarker"]!.GetValue<string>().Length == 64 ? "managed" : "ready";
            string owner = config["ownerId"]!.GetValue<string>();
            string id = config["clientId"]!.GetValue<string>();
            string secret = config["clientSecret"]!.GetValue<string>();
            string marker = config["serverMarker"]!.GetValue<string>();
            using var scope = NetworkAccessContext.BeginScope(owner, purpose: "mobile-enrollment");
            using var http = Client(owner);
            string access = await AccessAsync(http, id, secret, marker.Length > 0, ct).ConfigureAwait(false);
            string node = "";
            string? peer = await DiscoverAsync(http, access, marker, ct, value => node = value).ConfigureAwait(false);
            if (peer is null) return File.Exists(BootstrapFile) && File.GetLastWriteTimeUtc(BootstrapFile) > DateTime.UtcNow.AddMinutes(-10)
                ? "starting" : "interrupted";
            await vault.SaveAsync(peer, id, secret, ct, owner, marker, node).ConfigureAwait(false);
            File.Delete(BootstrapFile);
            return marker.Length > 0 ? "managed" : "ready";
        }
        catch (Exception error) when (error is not OutOfMemoryException) { return "unavailable"; }
        finally { gate.Release(); }
    }
}
