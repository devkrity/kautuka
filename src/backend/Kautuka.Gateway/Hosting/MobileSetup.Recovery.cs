using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kautuka.Gateway.Hosting;

internal sealed partial class MobileSetup
{
    internal sealed record RepairPlan(string State, string Peer, string Node, string Revision);

    // No policy changes or device deletions during recovery. A saved node ID
    // survives OAuth revocation. Older installations must prove their client ID.
    internal static async Task<RepairPlan?> InspectRepairAsync(HttpClient http, string token, string user,
        JsonNode previous, byte[] proof, bool legacy, CancellationToken ct)
    {
        var (policy, etag) = await SendAsync(http, HttpMethod.Get, "tailnet/-/acl", token, null, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(etag) || !JsonNode.DeepEquals(policy, JsonNode.Parse(Policy))) return null;
        var (inventory, _) = await SendAsync(http, HttpMethod.Get, "tailnet/-/devices", token, null, ct).ConfigureAwait(false);
        if (inventory["devices"] is not JsonArray devices) return null;
        string client = previous["clientId"]!.GetValue<string>();
        string peer = previous["peer"]!.GetValue<string>();
        string node = previous["nodeId"]?.GetValue<string>() ?? "";
        string marker = previous["serverMarker"]?.GetValue<string>() ?? "";
        if (!SafeId(client) || (legacy && (node.Length != 0 || marker.Length != 0 || peer.Length == 0))) return null;
        if (node.Length == 0)
        {
            var (keys, _) = await SendAsync(http, HttpMethod.Get, "tailnet/-/keys?all=true", token, null, ct).ConfigureAwait(false);
            if (keys["keys"] is not JsonArray list || !list.Any(k => k?["keyType"]?.GetValue<string>() == "client" &&
                k["id"]?.GetValue<string>() == client && JsonNode.DeepEquals(k["tags"], new JsonArray(PhoneTag)))) return null;
        }
        string state = legacy ? "migrate" : "rotate";
        if (devices.Count == 0 && peer.Length == 0 && node.Length == 0)
            state = "retry";
        else
        {
            var servers = devices.Where(d => JsonNode.DeepEquals(d?["tags"], new JsonArray(ServerTag))).ToArray();
            if (servers.Length != 1 || devices.Any(d => d?["isExternal"]?.GetValue<bool>() != false ||
                (d != servers[0] && !JsonNode.DeepEquals(d["tags"], new JsonArray(PhoneTag))))) return null;
            var server = servers[0]!;
            string actual = server["nodeId"]!.GetValue<string>();
            if (!SafeId(actual) || (node.Length != 0 && actual != node) ||
                server["authorized"]?.GetValue<bool>() != true || server["connectedToControl"]?.GetValue<bool>() != true ||
                server["addresses"] is not JsonArray addresses) return null;
            string? address = addresses.Select(a => a!.GetValue<string>()).FirstOrDefault(a =>
                System.Net.IPAddress.TryParse(a, out var ip) && ip.ToString() == a &&
                ip.GetAddressBytes() is [100, >= 64 and <= 127, _, _]);
            if (address is null || (peer.Length != 0 && address != peer)) return null;
            if (marker.Length > 0)
            {
                var (attrs, _) = await SendAsync(http, HttpMethod.Get, $"device/{actual}/attributes", token, null, ct).ConfigureAwait(false);
                if (attrs["attributes"]?["custom:kautuka-server"]?.GetValue<string>() != marker) return null;
            }
            peer = address;
            node = actual;
        }
        string revision = Convert.ToHexStringLower(HMACSHA256.HashData(proof,
            Encoding.UTF8.GetBytes($"{user}\n{token}\n{etag}\n{client}\n{state}\n{peer}\n{node}\n{marker}")));
        return new RepairPlan(state, peer, node, revision);
    }

    private async Task<IResult> RepairAsync(HttpClient http, JsonElement body, string user, string token, bool apply,
        string saved, bool legacy, CancellationToken ct)
    {
        string id = KeyId(token, "tskey-api-");
        var previous = JsonNode.Parse(saved)!;
        var plan = await InspectRepairAsync(http, token, user, previous, reviewKey, legacy, ct).ConfigureAwait(false);
        if (plan is null || (plan.State == "retry" && File.Exists(BootstrapFile) &&
            File.GetLastWriteTimeUtc(BootstrapFile) > DateTime.UtcNow.AddMinutes(-10))) return Results.Conflict();
        if (!apply) return Results.Json(new JsonObject { ["state"] = plan.State, ["revision"] = plan.Revision },
            KautukaJsonContext.Default.JsonObject);
        if (!body.TryGetProperty("revision", out var revision) || revision.GetString() != plan.Revision) return Results.Conflict();
        bool revoked;
        try
        {
            string marker = previous["serverMarker"]?.GetValue<string>() ?? "";
            if (plan.State == "retry")
            {
                // Reuse the existing client and marker. Only the expired one-use key changes.
                await AccessAsync(http, previous["clientId"]!.GetValue<string>(), previous["clientSecret"]!.GetValue<string>(),
                    marker.Length != 0, ct).ConfigureAwait(false);
                var server = await CreateServerKeyAsync(http, token, marker, ct).ConfigureAwait(false);
                string staging = BootstrapFile + "." + Guid.NewGuid().ToString("N");
                try
                {
                    await StageServerKeyAsync(staging, server.Key, ct).ConfigureAwait(false);
                    File.Move(staging, BootstrapFile, true);
                }
                catch
                {
                    await RevokeAsync(http, token, server.Id).ConfigureAwait(false);
                    throw;
                }
                finally { File.Delete(staging); }
            }
            else
            {
                var grant = await CreateClientAsync(http, token, marker.Length != 0, ct).ConfigureAwait(false);
                try
                {
                    string access = await AccessAsync(http, grant.Id, grant.Secret, marker.Length != 0, ct).ConfigureAwait(false);
                    var (inventory, _) = await SendAsync(http, HttpMethod.Get, "tailnet/-/devices", access, null, ct).ConfigureAwait(false);
                    if (inventory["devices"] is not JsonArray devices || !devices.Any(d => d?["nodeId"]?.GetValue<string>() == plan.Node))
                        throw new InvalidOperationException("Server identity changed.");
                    await vault.SaveAsync(plan.Peer, grant.Id, grant.Secret, ct, user, marker, plan.Node).ConfigureAwait(false);
                }
                catch
                {
                    await RevokeAsync(http, token, grant.Id).ConfigureAwait(false);
                    throw;
                }
                File.Delete(BootstrapFile);
            }
        }
        finally { revoked = await RevokeAsync(http, token, id).ConfigureAwait(false); }
        return Results.Json(new JsonObject { ["state"] = plan.State == "retry" ? "starting" : "ready", ["tokenRevoked"] = revoked },
            KautukaJsonContext.Default.JsonObject);
    }
}
