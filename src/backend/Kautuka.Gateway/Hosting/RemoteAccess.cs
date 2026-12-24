using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.RateLimiting;

using Kautuka.Gateway.Domain.Stores;

using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;

namespace Kautuka.Gateway.Hosting;

// A connection feature installed by Kestrel, never derived from an HTTP header.
internal sealed record RemoteConnection;
internal sealed record RemotePrincipal(GatewayUser User, string Fingerprint, CancellationToken Revoked);
internal static class RemoteAccess
{
    private static readonly KautukaEndpoint endpoint = new()
    {
        Name = "gateway-remote",
        Transport = KautukaTransport.UnixSocket,
        SocketPath = "/run/kautuka/gateway-remote/gateway-remote.sock",
        Port = 443,
        BaseUri = new Uri("https://kautuka.internal"),
    };

    internal static void Configure(WebApplicationBuilder builder, string? socketPath = null)
    {
        if (!builder.Configuration.GetValue<bool>("Kautuka:RemoteAccess:Enabled")) return;
        builder.Services.AddSingleton<RemoteDeviceStore>();
        if (OperatingSystem.IsLinux() && builder.Configuration.GetValue<bool>("Kautuka:Appliance:Enabled"))
        {
            builder.Services.AddSingleton<MobileEnrollmentVault>();
            builder.Services.AddSingleton<MobileSetup>();
            builder.Services.AddHostedService<MobileCleanupService>();
        }
        AddLimits(builder.Services);
        var listener = socketPath is null ? endpoint : endpoint with { SocketPath = socketPath };
        builder.Services.AddSingleton(new RemoteListener(listener));
        builder.WebHost.ConfigureKestrel(server => server.Listen(listener, listen =>
            Bind(listen, server.ApplicationServices.GetRequiredService<RemoteDeviceStore>().ServerCertificate)));
    }

    private sealed record RemoteListener(KautukaEndpoint Endpoint);

    private static void AddLimits(IServiceCollection services)
    {
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            {
                if (context.Features.Get<RemoteConnection>() is null)
                    return RateLimitPartition.GetNoLimiter("local");
                RemotePrincipal? principal = context.Features.Get<RemotePrincipal>();
                // Only approved devices get a private bucket. Rotating untrusted certs
                // cannot allocate unlimited partitions or bypass the pairing budget.
                return RateLimitPartition.GetFixedWindowLimiter(principal?.Fingerprint ?? "claim", _ =>
                    new FixedWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromMinutes(1),
                        PermitLimit = principal is null ? 10 : 240,
                        QueueLimit = 0,
                    });
            });
        });
    }

    private static void Bind(ListenOptions listen, X509Certificate2 certificate)
    {
        listen.Use(next => connection =>
        {
            connection.Items[typeof(RemoteConnection)] = new RemoteConnection();
            return next(connection);
        });
        listen.UseHttps(options =>
        {
            options.ServerCertificate = certificate;
#pragma warning disable CA5398 // Mobile pairing requires TLS 1.3. Never negotiate legacy TLS with an intermediary.
            options.SslProtocols = SslProtocols.Tls13;
#pragma warning restore CA5398
            options.ClientCertificateMode = ClientCertificateMode.RequireCertificate;
            // TLS proves possession. Only an independently confirmed fingerprint grants access.
            options.ClientCertificateValidation = (client, _, _) => IsDeviceKey(client);
        });
    }

    private static bool IsDeviceKey(X509Certificate2 certificate)
    {
        using ECDsa? key = certificate.GetECDsaPublicKey();
        return key?.KeySize == 256 && key.ExportParameters(false).Curve.Oid.Value == ECCurve.NamedCurves.nistP256.Oid.Value
            && certificate.NotBefore.ToUniversalTime() <= DateTime.UtcNow
            && certificate.NotAfter.ToUniversalTime() > DateTime.UtcNow;
    }

    private static RemotePrincipal? AuthorizeDevice(RemoteDeviceStore store, string fingerprint, IServiceProvider services)
    {
        string? owner = store.Authorize(fingerprint, out CancellationToken revoked);
        if (owner is null || !services.GetRequiredService<IGatewayUserStore>().TryGetUserById(owner, out var user)
            || user is null || user.Id != owner || !user.IsActive || revoked.IsCancellationRequested)
            return null;
        return new RemotePrincipal(user, fingerprint, revoked);
    }

    internal static bool Allowed(string method, string? template) => method switch
    {
        "GET" => template is "/api/remote/members"
            or "/api/workflows"
            or "/api/workflows/instances"
            or "/api/workflows/{workflowId}"
            or "/api/autopilot/schedules"
            or "/api/memories/personal"
            or "/api/memories/agents/{agentId}"
            or "/api/memories/agents/{agentId}/preferences"
            or "/api/narad/v1/agents/{agentId}/sessions/{sessionId}/queue"
            or "/api/auth/me" or "/api/remote/devices"
            or "/api/narad/v1/capabilities" or "/api/narad/v1/sessions"
            or "/api/narad/v1/sessions/{sessionId}" or "/api/narad/v1/sessions/{sessionId}/events"
            or "/api/narad/v1/sessions/{sessionId}/snapshot"
            or "/api/narad/v1/sessions/{sessionId}/stream" or "/api/narad/v1/sessions/{sessionId}/watch"
            or "/api/narad/v1/workspace/watch" or "/api/approvals/pending" or "/api/approvals/history"
            or "/api/approvals/{requestId}" or "/api/approvals/session/{sessionId}"
            or "/api/settings/agents" or "/api/settings/models" or "/api/settings/providers"
            or "/api/network-access/requests" or "/api/network-access/rules"
            or "/api/sessions/{sessionId}/assets" or "/api/sessions/{sessionId}/assets/{assetId}"
            or "/api/settings/agents/{agentId}/revisions"
            or "/api/settings/agents/{agentId}/revisions/{revision}/diff"
            or "/api/skills" or "/api/settings/me/channels"
            or "/api/settings/provider-types" or "/api/connectors" or "/api/connectors/{serverId}",
        "POST" => template is "/api/workflows"
            or "/api/workflows/{workflowId}/instances"
            or "/api/autopilot/schedules"
            or "/api/memories/agents/{agentId}/facts/{factId}/personal"
            or "/api/settings/me/channels/{providerKey}/pairing"
            or "/api/settings/me/channels/{providerKey}/test-message"
            or "/api/settings/me/channels/{providerKey}/lifecycle"
            or "/api/skills/import"
            or "/api/narad/v1/agents/{agentId}/sessions/{sessionId}/queue/remove"
            or "/api/connectors/test" or "/api/remote/claim" or "/api/remote/invitations" or "/api/remote/devices/{id}/approve"
            or "/api/narad/v1/sessions" or "/api/narad/v1/agents/{agentId}/sessions/{sessionId}/messages"
            or "/api/narad/v1/commands/resolve-interrupt"
            or "/api/narad/v1/agents/{agentId}/sessions/{sessionId}/commands/stop-active-root"
            or "/api/network-access/requests/{id}/decision" or "/api/sessions/{sessionId}/assets"
            or "/api/settings/providers/test" or "/api/settings/providers/save"
            or "/api/settings/models/discover" or "/api/settings/models/reasoning" or "/api/settings/models/save" or "/api/settings/models/{modelId}/probe"
            or "/api/credentials/connector-drafts" or "/api/connectors/drafts/{draftId}/test"
            or "/api/connectors/drafts/{draftId}/save",
        "PUT" => template is "/api/memories/agents/{agentId}/preferences"
            or "/api/sessions/{sessionId}/history-sharing"
            or "/api/memories/personal/{factId}"
            or "/api/settings/users/{userId}/import-permissions"
            or "/api/settings/me/channels/{channelType}"
            or "/api/settings/agents/{agentId}" or "/api/connectors/{serverId}/enabled",
        "DELETE" => template is "/api/memories/personal/{factId}"
            or "/api/remote/devices/{id}" or "/api/credentials/connector-drafts/{draftId}",
        _ => false,
    };

    internal static void Map(WebApplication app)
    {
        var store = app.Services.GetService<RemoteDeviceStore>();
        var setup = app.Services.GetService<MobileSetup>();
        bool guidedOnly = app.Configuration.GetValue<bool>("Kautuka:RemoteAccess:GuidedOnly");
        app.MapGet("/api/remote/members", (HttpContext ctx, IGatewayAuthGuard auth, IGatewayUserStore users) =>
        {
            IResult? denied = auth.RequireAdmin(ctx, out _);
            if (denied is not null) return denied;
            ctx.Response.Headers.CacheControl = "no-store";
            var members = new JsonArray();
            foreach (var member in users.ListUsers())
            {
                members.Add((JsonNode)new JsonObject
                {
                    ["id"] = member.Id,
                    ["name"] = member.DisplayName ?? member.Username,
                    ["username"] = member.Username,
                    ["role"] = member.Role,
                    ["active"] = member.IsActive,
                    ["canImportConnectors"] = member.CanImportConnectors,
                    ["canImportSkills"] = member.CanImportSkills,
                });
            }
            return Json(new JsonObject { ["members"] = members });
        });
        app.MapGet("/api/remote/devices", async (HttpContext ctx, IGatewayAuthGuard auth) =>
        {
            if (!auth.TryAuthorize(ctx, out var user) || user is null) return Results.Unauthorized();
            ctx.Response.Headers.CacheControl = "no-store";
            var inventory = store?.List(user.Id, GatewayOwnershipAccess.IsAdmin(user)) ??
                new JsonObject { ["enabled"] = false, ["paused"] = false, ["devices"] = new JsonArray() };
            inventory["managedEnrollment"] = store is not null && (guidedOnly || MobileEnrollment.Available);
            if (guidedOnly && !File.Exists(MobileSetup.ConsentFile) && !GatewayOwnershipAccess.IsAdmin(user))
                inventory["enabled"] = false;
            if (store is not null && setup is not null &&
                GatewayOwnershipAccess.IsAdmin(user) && ctx.Features.Get<RemoteConnection>() is null)
            {
                string state = await setup.StatusAsync(ctx.RequestAborted).ConfigureAwait(false);
                inventory["setupAvailable"] = state == "available";
                inventory["setupState"] = state == "managed" ? "ready" : state;
                inventory["managedEnrollment"] = state is "ready" or "managed" or "legacy";
                inventory["guidedOnly"] = guidedOnly;
                inventory["managedCleanup"] = state == "managed";
                inventory["cleanupPending"] = store.PendingCleanup().Count;
            }
            return Json(inventory);
        });
        if (store is null) return;
        if (setup is not null)
        {
            app.MapPost("/api/remote/setup", async (HttpContext ctx, JsonElement body, IGatewayAuthGuard auth) =>
            {
                ctx.Response.Headers.CacheControl = "no-store";
                if (ctx.Features.Get<RemoteConnection>() is not null) return Results.NotFound();
                var denied = auth.RequireAdmin(ctx, out var owner);
                if (denied is not null || owner is null) return denied ?? Results.Unauthorized();
                return await setup.SetupAsync(body, owner.Id, ctx.RequestAborted).ConfigureAwait(false);
            });
        }
        app.GrantSocketGroupAccessWhenStarted(app.Services.GetRequiredService<RemoteListener>().Endpoint);
        app.Use(async (ctx, next) =>
        {
            if (ctx.Features.Get<IConnectionItemsFeature>()?.Items.TryGetValue(typeof(RemoteConnection), out var marker) != true
                || marker is not RemoteConnection remoteConnection)
            {
                // In this configuration the ordinary Gateway socket is plaintext.
                // Fail closed if a TLS connection loses its listener metadata.
                if (ctx.Request.IsHttps)
                {
                    ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }
                await next(ctx).ConfigureAwait(false);
                return;
            }
            ctx.Features.Set(remoteConnection);
            string? route = (ctx.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
            if ((guidedOnly && !File.Exists(MobileSetup.ConsentFile)) || !Allowed(ctx.Request.Method, route) || !ctx.Request.IsHttps || ctx.Request.Host.Host != "kautuka.internal")
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            ctx.Response.Headers.CacheControl = "no-store";
            foreach (string name in ctx.Request.Headers.Keys.Where(IsUntrustedHeader).ToArray()) ctx.Request.Headers.Remove(name);
            X509Certificate2? cert = await ctx.Connection.GetClientCertificateAsync(ctx.RequestAborted).ConfigureAwait(false);
            if (cert is null || !IsDeviceKey(cert))
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }
            string fingerprint = cert.GetCertHashString(HashAlgorithmName.SHA256);
            if (route == "/api/remote/claim")
            {
                await next(ctx).ConfigureAwait(false);
                return;
            }
            RemotePrincipal? principal = AuthorizeDevice(store, fingerprint, ctx.RequestServices);
            if (principal is null)
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }
            ctx.Features.Set(principal);
            CancellationToken revoked = principal.Revoked;
            using var cancel = revoked.Register(ctx.Abort);
            if (revoked.IsCancellationRequested || ctx.RequestAborted.IsCancellationRequested) return;
            await next(ctx).ConfigureAwait(false);
        });

        app.MapPost("/api/remote/claim", (HttpContext ctx, JsonElement body) =>
        {
            if (ctx.Features.Get<RemoteConnection>() is null || ctx.Connection.ClientCertificate is not { } cert)
                return Results.NotFound();
            if (body.ValueKind != JsonValueKind.Object) return Results.BadRequest();
            string id = body.GetStringProperty("id", "");
            string secret = body.GetStringProperty("secret", "");
            string label = body.GetStringProperty("label", "Android").Trim();
            if (id.Length != 32 || secret.Length != 64 || label.Length is < 1 or > 64 || label.Any(char.IsControl))
                return Results.BadRequest();
            string? code = store.Claim(id, secret, cert.GetCertHashString(HashAlgorithmName.SHA256), label);
            return code is null ? Results.Conflict() : Json(new JsonObject { ["code"] = code });
        }).AllowAnonymous();

        app.MapPost("/api/remote/invitations", async (HttpContext ctx, JsonElement body, IGatewayAuthGuard auth, IGatewayUserStore users) =>
        {
            if (!auth.TryAuthorize(ctx, out var user) || user is null) return Results.Unauthorized();
            if (body.ValueKind != JsonValueKind.Object) return Results.BadRequest();
            bool managed = body.TryGetProperty("managed", out var automatic) && automatic.ValueKind == JsonValueKind.True;
            if (guidedOnly && (!managed || !File.Exists(MobileSetup.ConsentFile))) return Results.Conflict();
            if (managed && (!GatewayOwnershipAccess.IsAdmin(user) || ctx.Features.Get<RemoteConnection>() is not null))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            bool remote = body.TryGetProperty("remote", out var mode) && mode.ValueKind == JsonValueKind.True;
            string target = body.GetStringProperty("userId", user.Id);
            if ((remote || target != user.Id || ctx.Features.Get<RemoteConnection>() is not null)
                && !GatewayOwnershipAccess.IsAdmin(user)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!users.TryGetUserById(target, out var recipient) || recipient is null || !recipient.IsActive)
                return Results.NotFound();
            if (target != user.Id && GatewayOwnershipAccess.IsAdmin(recipient)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            ctx.Response.Headers.CacheControl = "no-store";
            var invitation = store.Invite(user.Id, target, remote, ctx.Features.Get<RemotePrincipal>()?.Fingerprint);
            if (invitation is null) return Results.Conflict();
            if (managed && !await MobileEnrollment.AddKeyAsync(ctx, user.Id, remote, invitation).ConfigureAwait(false))
            {
                store.Remove(invitation["id"]!.GetValue<string>(), user.Id, true);
                return Results.StatusCode(StatusCodes.Status502BadGateway);
            }
            return Json(invitation);
        });

        app.MapPost("/api/remote/devices/{id}/approve", (HttpContext ctx, string id, JsonElement body, IGatewayAuthGuard auth) =>
        {
            if (!auth.TryAuthorize(ctx, out var user) || user is null) return Results.Unauthorized();
            // The signed-in recipient must confirm the code from an existing session.
            // Issuing a member invitation must never let an admin impersonate that member.
            if (body.ValueKind != JsonValueKind.Object) return Results.BadRequest();
            // A phone may be removed between request admission and this write.
            return store.Approve(id, user.Id, body.GetStringProperty("code", ""), ctx.Features.Get<RemotePrincipal>()?.Fingerprint)
                ? Results.NoContent() : Results.Conflict();
        });
        app.MapDelete("/api/remote/devices/{id}", (HttpContext ctx, string id, IGatewayAuthGuard auth) =>
        {
            if (!auth.TryAuthorize(ctx, out var user) || user is null) return Results.Unauthorized();
            return store.Remove(id, user.Id, GatewayOwnershipAccess.IsAdmin(user)) ? Results.NoContent() : Results.NotFound();
        });
        app.MapPut("/api/remote/pause", (HttpContext ctx, JsonElement body, IGatewayAuthGuard auth) =>
        {
            var denied = auth.RequireAdmin(ctx, out _);
            if (denied is not null) return denied;
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("paused", out var paused)
                || paused.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return Results.BadRequest();
            store.Pause(paused.GetBoolean());
            return Results.NoContent();
        });
    }

    private static IResult Json(JsonObject data) => Results.Json(data, KautukaJsonContext.Default.JsonObject);

    private static bool IsUntrustedHeader(string name) =>
        name.Equals("Authorization", StringComparison.OrdinalIgnoreCase) || name.Equals("Cookie", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Forwarded", StringComparison.OrdinalIgnoreCase) || name.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("X-Original-", StringComparison.OrdinalIgnoreCase) || name.Equals("X-Real-IP", StringComparison.OrdinalIgnoreCase);
}
