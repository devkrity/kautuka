using System.Text;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Auth;
using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Stores;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Kautuka.IntegrationTests;

public sealed partial class RemoteAdmissionTests
{
    // A disposable user and registry on a private UDS. Never point this test at
    // an installation. A physical phone needs its own isolated relay and tailnet.
    [Fact(Explicit = true)]
    public async Task AndroidClaimsConfirmsReadsAndRevokes()
    {
        string root = Environment.GetEnvironmentVariable("KAUTUKA_EMULATOR_FIXTURE") ?? throw new InvalidOperationException();
        if (!OperatingSystem.IsLinux() || !Path.IsPathFullyQualified(root) ||
            File.GetUnixFileMode(root) != (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute))
            throw new InvalidOperationException("A private Linux test directory is required.");
        bool physical = Environment.GetEnvironmentVariable("KAUTUKA_TEST_OWNER_BROWSER") == "1";
        using var fixture = new Fixture();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(physical ? 60 : 8));
        var ct = timeout.Token;
        async Task<string> ReadAsync(string file)
        {
            string path = Path.Combine(root, file);
            while (!File.Exists(path)) await Task.Delay(200, ct);
            return (await File.ReadAllTextAsync(path, ct)).Trim();
        }
        string peer = await ReadAsync("peer");
        var message = NaradTestSupport.AuthorityEvent("event-1", NaradEventTypes.MessageUserRecorded, "session-1", 2, "turn", "turn", 2,
            body: new JsonObject { ["messageId"] = "msg-1", ["messageScope"] = "run", ["content"] = "Hello from Gateway" });
        await using WebApplication app = await NaradTestSupport.BuildAppAsync([
            NaradTestSupport.AuthorityEvent("start", NaradEventTypes.RunStarted, "session-1", 1, "turn", "turn", 1,
                body: new JsonObject { ["trigger"] = "user" }),
            message,
            NaradTestSupport.AuthorityEvent("progress", "progress.recorded", "session-1", 3, "turn", "turn", 3,
                body: new JsonObject { ["progressId"] = "step", ["category"] = "model", ["label"] = "Preparing preview", ["status"] = "completed", ["privacy"] = "public" }),
            NaradTestSupport.AuthorityEvent("event-2", NaradEventTypes.MessageTextStarted, "session-1", 4, "turn", "turn", 4,
                body: new JsonObject { ["messageId"] = "reply", ["role"] = "assistant", ["messageScope"] = "run" }),
            NaradTestSupport.AuthorityEvent("event-3", NaradEventTypes.MessageTextDelta, "session-1", 5, "turn", "turn", 5,
                body: new JsonObject { ["messageId"] = "reply", ["delta"] = "## Preview\n\n" +
                    string.Join("\n", Enumerable.Range(1, 28).Select(i => $"- **Item** {i}")) +
                    "\n\n```js\nconst ready = true;\n```\n\nHello from Gateway" }),
            NaradTestSupport.AuthorityEvent("event-4", NaradEventTypes.MessageTextCompleted, "session-1", 6, "turn", "turn", 6,
                body: new JsonObject { ["messageId"] = "reply" }),
            NaradTestSupport.AuthorityEvent("end", NaradEventTypes.RunFinished, "session-1", 7, "turn", "turn", 7,
                body: new JsonObject { ["usage"] = new JsonObject { ["promptTokens"] = 123, ["completionTokens"] = 45, ["totalTokens"] = 168 } }),
        ], configureHost: builder =>
        {
            builder.Configuration["Kautuka:RemoteAccess:Enabled"] = "true";
            builder.Services.AddSingleton(fixture.Database);
            builder.Services.AddSingleton(TimeProvider.System);
            builder.Services.AddSingleton<IGatewayUserStore, ThreadCommandTestSupport.ThreadCommandUserStore>();
            builder.Services.AddSingleton<IGatewayTokenStore, GatewayTokenStore>();
            builder.Services.AddSingleton<IGatewayAuthGuard, GatewayAuthGuard>();
            builder.Services.AddAuthentication(GatewayBearerAuthenticationHandler.AuthenticationSchemeName)
                .AddScheme<AuthenticationSchemeOptions, GatewayBearerAuthenticationHandler>(GatewayBearerAuthenticationHandler.AuthenticationSchemeName, _ => { });
            builder.Services.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
            RemoteAccess.Configure(builder, Path.Combine(root, physical ? "gateway/gateway-remote.sock" : "g.sock"));
        }, configureRoutes: web =>
        {
            RemoteAccess.Map(web);
            web.UseRateLimiter();
            web.UseAuthentication();
            web.UseAuthorization();
            web.MapGet("/api/auth/me", (HttpContext ctx, IGatewayAuthGuard guard) =>
                guard.TryAuthorize(ctx, out var user) && user?.Id == "user-1"
                    ? Results.Ok(new { id = user.Id, username = user.Username, role = user.Role }) : Results.Unauthorized());
            web.MapGet("/api/settings/agents", () => Results.Ok(new
            {
                agents = new[] { ("agent-1", "Planner"), ("agent-2", "Research") }.Select(pair => new
                {
                    id = pair.Item1,
                    name = pair.Item2,
                    enabled = true,
                    scope = "user",
                    ownerUserId = "user-1",
                    revision = 1,
                    modelId = "demo",
                    systemPrompt = "Help me organize the week.",
                    persona = new { style = "professional", tone = "friendly", verbosity = "normal", temperature = 0.5 },
                }),
            }));
            web.MapGet("/api/approvals/pending", () => Results.Ok(Array.Empty<string>()));
            web.MapGet("/api/network-access/requests", () => Results.Ok(new { requests = Array.Empty<string>(), revision = 1 }));
            web.MapGet("/api/sessions/{sessionId}/assets", () => Results.Ok(new { assets = Array.Empty<string>() }));
            web.MapGet("/api/connectors", () => Results.Ok(new { connectors = Array.Empty<string>() }));
            web.MapGet("/api/settings/models", () => Results.Ok(new { models = new[] { new { id = "demo", modelName = "Local model", providerId = "fixture" } } }));
            web.MapGet("/api/settings/providers", () => Results.Ok(new { providers = Array.Empty<string>() }));
            web.MapGet("/api/settings/provider-types", () => Results.Ok(new { providerTypes = Array.Empty<string>() }));
        });
        var store = app.Services.GetRequiredService<RemoteDeviceStore>();
        int boundary = 7;
        if (!physical && Environment.GetEnvironmentVariable("KAUTUKA_COMPARE_STREAM") == "1"
            && Environment.GetEnvironmentVariable("KAUTUKA_LONG_HISTORY") == "1")
        {
            var seed = app.Services.GetRequiredService<NaradTestSupport.NaradTestAgentStore>();
            for (int turn = 0; turn < 16; turn++)
            {
                string rootId = $"history-{turn}";
                int ordinal = 0;
                void Add(string kind, JsonObject payload)
                {
                    boundary++;
                    seed.Append(NaradTestSupport.AuthorityEvent($"history-event-{boundary}", kind,
                        "session-1", boundary, rootId, rootId, ++ordinal, payload));
                }
                Add(NaradEventTypes.RunStarted, new() { ["trigger"] = "user" });
                Add(NaradEventTypes.MessageUserRecorded, new() { ["messageId"] = $"q-{turn}", ["content"] = "Question", ["messageScope"] = "run" });
                Add(NaradEventTypes.MessageTextStarted, new() { ["messageId"] = rootId, ["role"] = "assistant", ["messageScope"] = "run" });
                for (int i = 0; i < 460; i++)
                    Add(NaradEventTypes.MessageTextDelta, new() { ["messageId"] = rootId, ["delta"] = "data " });
                Add(NaradEventTypes.MessageTextCompleted, new() { ["messageId"] = rootId });
                Add(NaradEventTypes.RunFinished, new());
            }
        }
        var invitation = store.Invite("user-1", "user-1", physical)!;
        string id = invitation["id"]!.GetValue<string>();
        invitation["peer"] = peer;
        if (physical) invitation["enrollment"] = "owner-browser";
        else invitation["key"] = "tskey-auth-fixture";
        string link = "kautuka://pair#" + Convert.ToBase64String(Encoding.UTF8.GetBytes(invitation.ToJsonString()))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        await File.WriteAllTextAsync(Path.Combine(root, "invitation"), link, ct);
        if (physical)
        {
            // The operator compares the demo registry with the phone before
            // writing confirm. A successful claim never approves itself.
            while (store.List("user-1", false)["devices"]?[0]?["code"] is null)
                await Task.Delay(1000, ct);
            File.Delete(Path.Combine(root, "invitation"));
            var pending = store.List("user-1", false)["devices"]![0]!;
            await File.WriteAllTextAsync(Path.Combine(root, "compare"), pending["code"]!.GetValue<string>(), ct);
        }
        string code = await ReadAsync("confirm");
        Assert.True(store.Approve(id, "user-1", code));
        await File.WriteAllTextAsync(Path.Combine(root, "approved"), "ok", ct);
        if (!physical && Environment.GetEnvironmentVariable("KAUTUKA_COMPARE_STREAM") == "1")
        {
            // A separate disposable TLS identity for the browser test relay.
            var browser = store.Invite("user-1", "user-1", false)!;
            string browserId = browser["id"]!.GetValue<string>();
            string fingerprint = await ReadAsync("fingerprint");
            string compare = store.Claim(browserId, browser["secret"]!.GetValue<string>(), fingerprint, "Browser fixture")!;
            Assert.True(store.Approve(browserId, "user-1", compare));
            await File.WriteAllTextAsync(Path.Combine(root, "ready"), "ok", ct);
            await ReadAsync("start");
            var history = app.Services.GetRequiredService<NaradTestSupport.NaradTestAgentStore>();
            var hub = app.Services.GetRequiredService<IRuntimeEventStreamHub>();
            int sequence = 0;
            void Publish(string type, JsonObject body)
            {
                int index = ++sequence;
                var item = NaradTestSupport.AuthorityEvent($"compare-{index}", type, "session-1", index + boundary, "compare", "compare", index, body);
                history.Append(item);
                hub.Publish(item);
                File.AppendAllText(Path.Combine(root, "timings"), $"{index + boundary} {DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}\n");
            }
            Publish(NaradEventTypes.RunStarted, new() { ["trigger"] = "user" });
            Publish(NaradEventTypes.MessageTextStarted, new() { ["messageId"] = "reply-2", ["role"] = "assistant", ["messageScope"] = "run" });
            var answer = new StringBuilder();
            await using (var writer = new AgentStreamDeltaWriter(delta =>
            {
                answer.Append(delta.Delta);
                Publish(NaradEventTypes.MessageTextDelta, new() { ["messageId"] = "reply-2", ["delta"] = delta.Delta });
                return ValueTask.FromResult<NaradPersistedEvent?>(null);
            }, ct))
            {
                // Feed Ollama's NDJSON stream through a pipe inside the private fixture.
                using var input = new StreamReader(Path.Combine(root, "provider"));
                while (await input.ReadLineAsync(ct) is { } line)
                {
                    var frame = JsonNode.Parse(line)!;
                    if (frame["response"]?.GetValue<string>() is { Length: > 0 } text)
                        await writer.WriteAsync(text, false);
                    if (frame["done"]?.GetValue<bool>() == true) break;
                }
            }
            Assert.NotEmpty(answer.ToString());
            Publish(NaradEventTypes.MessageTextCompleted, new() { ["messageId"] = "reply-2", ["text"] = answer.ToString() });
            Publish(NaradEventTypes.RunFinished, new());
            await ReadAsync("compared");
            Assert.True(store.Remove(browserId, "user-1", false));
        }
        await ReadAsync("revoke");
        Assert.True(store.Remove(id, "user-1", false));
        await File.WriteAllTextAsync(Path.Combine(root, "revoked"), "ok", ct);
        await ReadAsync("finish");
        await app.StopAsync(ct);
    }
}
