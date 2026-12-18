using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

using Kautuka.Gateway.Infrastructure.Egress;

namespace Kautuka.Gateway.Hosting;

// Revocation is local and synchronous. Only this retryable worker needs the control
// plane. Neither the issuing key nor the network identity comes from the phone.
internal sealed class MobileCleanupService(RemoteDeviceStore store, MobileEnrollmentVault vault,
    GatewayOutboundHttpTransport transport, MobileSetup setup) : BackgroundService
{
    private const string MobileTag = MobileSetup.PhoneTag;
    private const string Api = MobileSetup.Api;
    private static readonly Uri TokenEndpoint = new(Api + "oauth/token");
    private static readonly Uri Inventory = new(Api + "tailnet/-/devices?fields=all&tags=tag%3Akautuka-mobile");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                if (File.Exists(MobileSetup.BootstrapFile) || !File.Exists(MobileSetup.ConsentFile))
                    await setup.StatusAsync(stoppingToken).ConfigureAwait(false);
                var pending = store.PendingCleanup();
                if (pending.Count != 0)
                    await RunAsync(pending, stoppingToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // Leave pending work visible for retry. Avoid logging credentials, control
                // plane response bodies or exception details from the credential resolver.
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    private async Task RunAsync(IReadOnlyList<RemoteCleanup> pending, CancellationToken ct)
    {
        string? json = await vault.ReadAsync(ct).ConfigureAwait(false);
        if (json is null) return;
        using var configuration = JsonDocument.Parse(json);
        var grant = configuration.RootElement;
        string? owner = grant.GetProperty("ownerId").GetString();
        if (string.IsNullOrWhiteSpace(owner)) return;
        bool keyOnly = grant.GetProperty("serverMarker").GetString() is { Length: 0 };
        using var handler = transport.CreateScopedHandler(
            () => new GatewayEgressScope(owner, null, null, "mobile-enrollment", null, PublicOnly: true));
        if (handler is null) return;
        using var http = new HttpClient(handler, disposeHandler: false)
        {
            Timeout = TimeSpan.FromSeconds(12),
            MaxResponseContentBufferSize = 2 * 1024 * 1024,
        };
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = grant.GetProperty("clientId").GetString()!,
            ["client_secret"] = grant.GetProperty("clientSecret").GetString()!,
            ["scope"] = keyOnly ? "auth_keys" : "auth_keys devices:core devices:posture_attributes:read",
            ["tags"] = MobileTag,
        });
        using var response = await http.PostAsync(TokenEndpoint, form, ct).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK) return;
        using var token = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
        string? access = token.RootElement.GetProperty("access_token").GetString();
        if (string.IsNullOrWhiteSpace(access)) return;
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", access);
        await ProcessAsync(http, store, pending, keyOnly, ct).ConfigureAwait(false);
    }

    internal static async Task ProcessAsync(HttpClient http, RemoteDeviceStore devices,
        IReadOnlyList<RemoteCleanup> pending, bool keyOnly, CancellationToken ct)
    {
        // Close enrollment first. A used single-use key may already be gone.
        Dictionary<string, RemoteCleanup> revoked = new(StringComparer.Ordinal);
        foreach (var work in pending)
        {
            if (!MobileSetup.SafeId(work.KeyId) || work.Marker.Length != 64 || !work.Marker.All(char.IsAsciiHexDigitLower)) continue;
            using var deletion = await http.DeleteAsync(new Uri(Api + "tailnet/-/keys/" + work.KeyId), ct).ConfigureAwait(false);
            if (deletion.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.NoContent or HttpStatusCode.NotFound)) continue;
            // Basic grants have no verified device binding. Only the auth key belongs
            // to this job. The owner manages already-enrolled nodes in Tailscale.
            if (keyOnly) devices.CompleteCleanup(work, absent: false);
            else revoked.Add(work.Marker, work);
        }
        if (revoked.Count == 0) return;

        // Complete the full scan before deciding anything. Duplicate markers and
        // changed tags must never pick a winner or be interpreted as absence.
        using var inventory = await ReadAsync(http, Inventory, ct).ConfigureAwait(false);
        Dictionary<string, string?> matches = new(StringComparer.Ordinal);
        foreach (var device in inventory.RootElement.GetProperty("devices").EnumerateArray())
        {
            string? id = device.GetProperty("nodeId").GetString();
            if (id is null || !MobileSetup.SafeId(id)) return;
            string? marker = await MarkerAsync(http, id, ct).ConfigureAwait(false);
            if (marker is null || !revoked.ContainsKey(marker)) continue;
            if (!MobileOnly(device) || !matches.TryAdd(marker, id)) matches[marker] = null;
        }

        foreach (var (marker, work) in revoked)
        {
            if (!matches.TryGetValue(marker, out var id))
            {
                devices.CompleteCleanup(work, absent: true);
                continue;
            }
            if (id is null) continue;
            var uri = new Uri(Api + "device/" + id);
            using var current = await ReadAsync(http, new Uri(uri, "?fields=all"), ct).ConfigureAwait(false);
            var node = current.RootElement;
            if (node.GetProperty("nodeId").GetString() != id || !MobileOnly(node)
                || await MarkerAsync(http, id, ct).ConfigureAwait(false) != marker) continue;
            using var result = await http.DeleteAsync(uri, ct).ConfigureAwait(false);
            if (result.StatusCode is HttpStatusCode.OK or HttpStatusCode.NoContent)
                devices.CompleteCleanup(work, absent: false);
        }
    }

    private static bool MobileOnly(JsonElement device)
    {
        var tags = device.GetProperty("tags");
        return tags.GetArrayLength() == 1 && tags[0].GetString() == MobileTag && !device.GetProperty("isExternal").GetBoolean();
    }

    private static async Task<string?> MarkerAsync(HttpClient http, string id, CancellationToken ct)
    {
        using var document = await ReadAsync(http, new Uri(Api + "device/" + id + "/attributes"), ct).ConfigureAwait(false);
        return document.RootElement.GetProperty("attributes").TryGetProperty("custom:kautuka-pairing", out var value)
            ? value.GetString() : null;
    }

    private static async Task<JsonDocument> ReadAsync(HttpClient http, Uri uri, CancellationToken ct)
    {
        using var response = await http.GetAsync(uri, ct).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK) throw new HttpRequestException("Mobile inventory unavailable.");
        return JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
    }
}
