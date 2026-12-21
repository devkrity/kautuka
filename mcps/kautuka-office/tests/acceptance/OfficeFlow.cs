using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Kautuka.Gateway.Domain.Connectors;
using Kautuka.Gateway.Domain.Stores;
using Kautuka.Gateway.Infrastructure.Database;
using Kautuka.Manager.Protos;
using Kautuka.Manager.RuntimeContainer.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Data.Sqlite;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Kautuka.ApiFlowTests;

public sealed partial class GatewayApiFlowTests
{
    private const string Connector = "kautuka-office";
    private static string Setting(string key) => Environment.GetEnvironmentVariable(key) ?? throw new InvalidOperationException(key);
    private static string Office => Setting("OFFICE_PATH");
    private static string Output => Setting("OFFICE_OUT");
    private static string Fixtures => Path.Combine(Output, "..", "fixtures");
    private static string Workspace(string agent, string? user)
        => Directory.CreateDirectory(Path.Combine(Output, "workspace", agent, user ?? "unowned")).FullName;
    private static bool RequireApproval => Case is "denied" or "approved" or "approvedSingle" or "approvedResume";
    private static bool Broken;
    private static int Calls;
    private static volatile bool HoldingResult;
    private static volatile bool CancellationObserved;
    private static bool UnconfirmedStop;
    private static string Theme = "";
    private static string Case = "startup";

    private static void Record(object entry)
    {
        lock (jsonOptions)
        {
            File.AppendAllText(Path.Combine(Output, "evidence.jsonl"),
                JsonSerializer.Serialize(new { time = DateTimeOffset.UtcNow, test = Case, entry }, jsonOptions) + "\n");
        }
    }

    private static Task<McpClient> Open(string root, CancellationToken ct)
    {
        List<string> arguments = ["-m", "kautuka_office.server", "--workspace", root];
        if (Theme is "default" or "user" or "enforced")
            arguments.AddRange(["--theme", "#01665B,#FFFFFF,#1B2729,Arial"]);
        if (Theme == "enforced")
            arguments.Add("--enforce-theme");
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Command = Path.Combine(Office, ".venv", OperatingSystem.IsWindows() ? "Scripts/python.exe" : "bin/python"),
            Arguments = arguments,
            WorkingDirectory = Path.Combine(Output, "bundle", "src"),
            Name = Connector,
        });
        return McpClient.CreateAsync(transport, cancellationToken: ct);
    }

    // The isolated fixture substitutes the Manager transport. Keep its production codec and view-file materializer.
    private static async Task<WorkspaceMcpContainerCallResponse> OfficeCall(WorkspaceMcpContainerCallRequest request, CancellationToken ct)
    {
        if (!request.ConnectorId.Contains(Connector, StringComparison.Ordinal))
            return new() { Ok = false, Message = "No additional connector is installed in the test workspace." };
        var workspace = request.WorkspaceContext;
        Assert.Equal(WorkspaceMcpExecutionContext.IsolatedWithAgentFiles, request.ExecutionContext);
        Assert.False(string.IsNullOrEmpty(workspace.UserId));
        Assert.Equal(Workspace(workspace.ScopeId, workspace.UserId), workspace.HostWorkspacePath);
        Interlocked.Increment(ref Calls);
        Record(new { request.ToolName, arguments = request.ToolInputJson });
        if (Case == "failed") return new() { Ok = false, Message = "Test connector failure" };
        await using var client = await Open(workspace.HostWorkspacePath, ct);
        CallToolResult result = await client.CallToolAsync(request.ToolName, McpToolContractCodec.ParseInput(request.ToolInputJson), cancellationToken: ct);
        if (Case == "midcancel" && request.ToolName == "write_docx" && result.IsError != true)
        {
            Record(new { heldBeforePublication = true });
            HoldingResult = true;
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                Record(new { cancellationObserved = true });
                CancellationObserved = true;
                throw;
            }
            finally
            {
                HoldingResult = false;
            }
        }
        string payload = ViewFileMaterializer.Materialize(McpToolContractCodec.SerializeResult(result), workspace.HostWorkspacePath);
        Record(new { request.ToolName, result.IsError, text = result.Content.OfType<TextContentBlock>().Select(b => b.Text[..Math.Min(1800, b.Text.Length)]) });
        return new() { Ok = true, ResultJson = payload };
    }

    [Fact]
    public async Task OfficeFlow()
    {
        var token = TestContext.Current.CancellationToken;
        using var inputs = JsonDocument.Parse(File.ReadAllText(Path.Combine(Output, "prompts.json")));
        var prompts = inputs.RootElement;
        foreach (var format in Setting("OFFICE_CASES").Split(','))
        {
            Case = format;
            var control = RequireApproval || format is "cancelled" or "midcancel" or "disabled" or "failed";
            var spec = format is "probe" or "parallel" || control ? prompts.GetProperty("docx") : prompts.GetProperty(format);
            Theme = format == "pdfActions" ? "creative" : spec.GetProperty("theme").GetString()!;
            await using var api = await ApiFlowFixture.CreateAsync();
            var owner = await api.LoginAsBootstrapAdminAsync();
            await api.SavePersonaDefinitionsAsync(owner);
            await api.SaveProviderAsync(owner);
            await api.SaveModelAsync(owner);
            var other = await api.Install(owner, token);
            if (Environment.GetEnvironmentVariable("OFFICE_MAJOR_SOURCE") is { Length: > 0 } previous)
            {
                Case = $"{format}-replay-major";
                Record(new { inputSha256 = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(previous, token))) });
                await api.Turn(owner, other, spec.GetProperty("major").GetString()!, [previous]);
                continue;
            }
            if (format == "probe") continue;
            if (format == "continuity")
            {
                Case = "continuity-create";
                var prior = await api.Turn(owner, other, spec.GetProperty("create").GetString()!, []);
                Case = "continuity-edit";
                if (prior == null) Record(new { blocked = "Missing previous download" });
                else await api.Turn(owner, other, spec.GetProperty("small").GetString()!, [], prior);
                continue;
            }
            if (format == "parallel")
            {
                await api.SaveAgentAsync(other, agentBravoId, "Helper", "You are a helpful assistant.", [Connector]);
                string[] names = await Task.WhenAll(
                    api.ConcurrentEdit(owner, other, agentAlphaId, "Alder", token),
                    api.ConcurrentEdit(other, owner, agentBravoId, "Cedar", token));
                Assert.NotEqual(names[0], names[1]);
                continue;
            }
            if (control)
            {
                if (format == "disabled") await api.Disable(owner);
                await api.Turn(owner, other, spec.GetProperty("create").GetString()!, []);
                continue;
            }
            if (format is "pptxBrand" or "coverPdf" or "coverPptx")
            {
                foreach (var round in Setting("OFFICE_ROUNDS").Split(','))
                {
                    Case = $"{format}-{round}";
                    await api.Turn(owner, other, spec.GetProperty("create").GetString()!, [format == "pptxBrand" ? Path.Combine(Output, "Brand.json") : Path.Combine(Fixtures, "River.jpg")]);
                }
                continue;
            }
            if (format == "pdfActions")
            {
                Theme = "creative";
                foreach (var action in spec.EnumerateObject())
                {
                    Case = "pdf-" + action.Name;
                    string[] attachments = action.Name switch
                    {
                        "image" => ["Guide.pdf", "New.png"],
                        "merge" => ["Guide.pdf", "Map.pdf"],
                        _ => ["Guide.pdf"],
                    };
                    await api.Turn(owner, other, action.Value.GetString()!, attachments.Select(n => Path.Combine(Fixtures, n)).ToArray());
                }
                continue;
            }
            foreach (var round in Setting("OFFICE_ROUNDS").Split(','))
            {
                string? input = null;
                string[] steps = Setting("OFFICE_CREATE_ONLY") == "1" ? ["create"] : ["create", "small", "major"];
                foreach (var step in steps)
                {
                    Case = $"{format}-{round}-{step}";
                    if (round == "2" && step == "small") input = Path.Combine(Fixtures, "Guide." + format);
                    if (input == null && step != "create")
                    {
                        Record(new { blocked = "Missing previous download" });
                        continue;
                    }
                    input = await api.Turn(owner, other, spec.GetProperty(step).GetString()!, input == null ? [] : [input]);
                }
            }
        }
        Assert.False(Broken, "One or more turns failed delivery checks. Inspect evidence.jsonl.");
    }

    private sealed partial class ApiFlowFixture
    {
        public async Task<string> Install(string owner, CancellationToken ct)
        {
            var catalog = app.Services.GetRequiredService<IGatewayCatalogStore>();
            var package = app.Services.GetRequiredService<IMcpbPackageService>();
            string archive = Path.Combine(Output, "kautuka-office-4.0.0.mcpb");
            await using var stream = File.OpenRead(archive);
            var inspection = await package.InspectAsync(stream, Path.GetFileName(archive), ct);
            Assert.Equal(Connector, inspection.ServerId);
            var launch = AgentSandboxInstallContract.RewriteLaunch(inspection.ServerType, inspection.Connector.ContainerCommand!,
                inspection.Connector.ContainerArgs!, "/bundle");
            Assert.Equal("/bundle/.venv/bin/python", launch.Command);
            Assert.Equal(["-m", "kautuka_office.server"], launch.Args);
            var definition = await catalog.SaveSystemMcpServerAsync(Connector, inspection.Connector, ct);
            Record(new { inspection.ManifestVersion, inspection.ServerType, definition.RuntimeArtifactSourceDigest });
            await using var client = await Open(Workspace("discovery", null), ct);
            var tools = await client.ListToolsAsync(cancellationToken: ct);
            var definitions = tools.Select(t => new ConnectorToolDefinition(t.Name, t.Description ?? "", t.JsonSchema.GetRawText())).ToArray();
            await catalog.SaveVerifiedLocalToolsAsync(Connector, definition.UpdatedAt, definitions, definition.RuntimeArtifactSourceDigest, "sha256:" + new string('a', 64), ct);
            await SaveAgentAsync(owner, agentAlphaId, "Helper", "You are a helpful assistant.", [Connector]);
            string password = Guid.NewGuid().ToString("N") + "Ab1";
            using var invitation = await SendJsonAsync(HttpMethod.Post, "/api/settings/users/invite", new { username = "reader", password }, owner);
            using var login = await SendJsonAsync(HttpMethod.Post, "/api/auth/login", new { username = "reader", password }, authenticated: false);
            return login.RootElement.GetProperty("accessToken").GetString()!;
        }

        // A separate non-model contract test. Two owners upload the same name and
        // request different revisions concurrently. Neither owner can fetch the other's file.
        public async Task<string> ConcurrentEdit(string owner, string other, string agentId, string label, CancellationToken ct)
        {
            var sessions = app.Services.GetRequiredService<IGatewayTokenStore>();
            Assert.True(sessions.TryResolveAccessToken(owner, out var userId));
            var session = await CreateSessionAsync(owner, agentTargetType, agentId);
            var source = await File.ReadAllBytesAsync(Path.Combine(Fixtures, "Guide.docx"), ct);
            using var body = new MultipartFormDataContent();
            var file = new ByteArrayContent(source);
            file.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.wordprocessingml.document");
            body.Add(file, "file", "Guide.docx");
            using var upload = await Request($"/api/sessions/{session}/assets", owner, body);
            upload.EnsureSuccessStatusCode();
            using var receipt = JsonDocument.Parse(await upload.Content.ReadAsStringAsync(ct));
            var root = Workspace(agentId, userId);
            await using var client = await Open(root, ct);
            var arguments = new Dictionary<string, object?>
            {
                ["filename"] = "Revised.docx",
                ["source"] = receipt.RootElement.GetProperty("fileName").GetString(),
                ["operations"] = new[] { new { op = "replace_text", old = "North Pier", @new = label } },
            };
            var output = await client.CallToolAsync("write_docx", arguments, cancellationToken: ct);
            var payload = ViewFileMaterializer.Materialize(McpToolContractCodec.SerializeResult(output), root);
            using var response = JsonDocument.Parse(payload);
            var block = response.RootElement.GetProperty("structured_content").GetProperty("view").GetProperty("blocks")[0];
            string path = block.GetProperty("path").GetString()!;
            string name = block.GetProperty("name").GetString()!;
            var url = $"/api/agents/{agentId}/files/content?path=" + Uri.EscapeDataString(path);
            using var owned = await Request(url, owner);
            using var foreign = await Request(url, other);
            Assert.Equal(HttpStatusCode.OK, owned.StatusCode);
            Assert.True(foreign.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound);
            byte[] bytes = await owned.Content.ReadAsByteArrayAsync(ct);
            using var package = new ZipArchive(new MemoryStream(bytes));
            using var document = new StreamReader(package.GetEntry("word/document.xml")!.Open());
            var xml = await document.ReadToEndAsync(ct);
            Assert.Contains(label, xml);
            Assert.DoesNotContain("North Pier", xml);
            using var original = await Request(receipt.RootElement.GetProperty("downloadUrl").GetString()!, owner);
            Assert.Equal(source, await original.Content.ReadAsByteArrayAsync(ct));
            Record(new { name, label, foreign = (int)foreign.StatusCode, digest = Convert.ToHexString(SHA256.HashData(bytes)) });
            return name;
        }

        public async Task Disable(string owner)
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/connectors/{Connector}/enabled");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner);
            request.Content = new StringContent("""{"enabled":false}""", System.Text.Encoding.UTF8, "application/json");
            using var response = await Client.SendAsync(request);
            response.EnsureSuccessStatusCode();
        }

        private async Task<HttpResponseMessage> Request(string path, string? token, HttpContent? body = null)
        {
            using var req = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, path) { Content = body };
            if (token != null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return await Client.SendAsync(req);
        }

        private string? priorSession;
        private long priorSequence;

        private void ApprovalDiagnostics()
        {
            var workers = app.Services.GetServices<IHostedService>().OfType<BackgroundService>()
                .Where(w => w.GetType().Name.StartsWith("Approval", StringComparison.Ordinal))
                .Select(w => new { name = w.GetType().Name, state = w.ExecuteTask?.Status.ToString() }).ToArray();
            using var db = new SqliteConnection(app.Services.GetRequiredService<KautukaDatabase>().ConnectionString);
            db.Open();
            using var query = db.CreateCommand();
            query.CommandText = """
                SELECT status, attempt_count FROM approval_continuation_jobs
                UNION ALL SELECT 'wait-' || status, 0 FROM run_wait_states
                UNION ALL SELECT 'unpublished', count(*) FROM approval_resolution_events WHERE published_at IS NULL
                """;
            var queue = new List<string>();
            using var reader = query.ExecuteReader();
            while (reader.Read()) queue.Add($"{reader.GetString(0)} {reader.GetInt64(1)}");
            Record(new { workers, queue });
        }

        public async Task<string?> Turn(string owner, string other, string prompt, string[] inputs, string? prior = null)
        {
            Assert.False(UnconfirmedStop, "Previous timed-out turn has no confirmed terminal event. Aborting batch.");
            var watch = Stopwatch.StartNew();
            Record(new { prompt, Theme, inputs = inputs.Select(Path.GetFileName) });
            try
            {
                Calls = 0;
                HoldingResult = CancellationObserved = false;
                int decisions = 0;
                var session = prior == null ? await CreateSessionAsync(owner, agentTargetType, agentAlphaId) : priorSession!;
                string assets = $"/api/sessions/{session}/assets";
                string agent = $"/api/narad/v1/agents/{agentAlphaId}/sessions/{session}";
                var uploads = new Dictionary<string, byte[]>();
                foreach (var input in inputs)
                {
                    var bytes = await File.ReadAllBytesAsync(input);
                    using var body = new MultipartFormDataContent();
                    var file = new ByteArrayContent(bytes);
                    string mime = Path.GetExtension(input) switch
                    {
                        ".jpg" => "image/jpeg", ".json" => "application/json",
                        ".pdf" => "application/pdf", ".png" => "image/png",
                        ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
                        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                        _ => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                    };
                    file.Headers.ContentType = new MediaTypeHeaderValue(mime);
                    body.Add(file, "file", Path.GetFileName(input));
                    using var res = await Request(assets, owner, body);
                    string raw = await res.Content.ReadAsStringAsync();
                    if (!res.IsSuccessStatusCode) throw new InvalidDataException(raw);
                    using var uploaded = JsonDocument.Parse(raw);
                    uploads.Add(uploaded.RootElement.GetProperty("id").GetString()!, bytes);
                }
                watch.Restart();
                object bodyMessage = prior == null
                    ? new { message = prompt, expectedRevision = 0, assetIds = uploads.Keys.ToArray() }
                    : new { message = prompt };
                using var accepted = await SendJsonAsync(HttpMethod.Post, agent + "/messages", bodyMessage, owner);
                Assert.Equal("accepted", accepted.RootElement.GetProperty("status").GetString());
                string? answer = null;
                var liveFiles = new Dictionary<string, byte[]>();
                var replayFiles = new Dictionary<string, byte[]>();
                async Task ReadView(JsonElement evt, Dictionary<string, byte[]> files)
                {
                    foreach (var block in evt.GetProperty("model").GetProperty("blocks").EnumerateArray())
                    {
                        if (!block.TryGetProperty("path", out var path)) continue;
                        var url = $"/api/agents/{agentAlphaId}/files/content?path=" + Uri.EscapeDataString(path.GetString()!);
                        var name = block.GetProperty("name").GetString()!;
                        using var owned = await Request(url, owner);
                        using var anonymous = await Request(url, null);
                        using var foreign = await Request(url, other);
                        files[name] = await owned.Content.ReadAsByteArrayAsync();
                        Record(new { view = name, replay = files == replayFiles, owner = (int)owned.StatusCode,
                            anonymous = (int)anonymous.StatusCode, foreign = (int)foreign.StatusCode,
                            digest = Convert.ToHexString(SHA256.HashData(files[name])) });
                        if (!owned.IsSuccessStatusCode || anonymous.StatusCode != HttpStatusCode.Unauthorized ||
                            foreign.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.NotFound)) Broken = true;
                    }
                }
                var cursor = prior == null ? 0L : priorSequence;
                string? terminal = null;
                var history = $"/api/narad/v1/sessions/{session}/events?agentId={agentAlphaId}&limit=500";
                bool timedOut = false;
                bool midStopSent = false;
                var diagnosticsAt = TimeSpan.Zero;
                while (terminal == null && watch.Elapsed < TimeSpan.FromSeconds(390))
                {
                    await Task.Delay(350);
                    if (RequireApproval && watch.Elapsed >= diagnosticsAt)
                    {
                        ApprovalDiagnostics();
                        diagnosticsAt = watch.Elapsed + TimeSpan.FromSeconds(20);
                    }
                    if (HoldingResult && !midStopSent)
                    {
                        midStopSent = true;
                        using var stop = await SendJsonAsync(HttpMethod.Post, agent + "/commands/stop-active-root", new { }, owner);
                        Record(new { command = "cancel-after-write", outcome = stop.RootElement });
                    }
                    if (!timedOut && watch.Elapsed >= TimeSpan.FromMinutes(6))
                    {
                        timedOut = Broken = UnconfirmedStop = true;
                        using var stop = await SendJsonAsync(HttpMethod.Post, agent + "/commands/stop-active-root", new { }, owner);
                        Record(new { command = "timeout", outcome = stop.RootElement });
                    }
                    using var events = await SendJsonAsync(HttpMethod.Get, history + "&afterSessionSequence=" + cursor, null, owner);
                    foreach (var evt in events.RootElement.GetProperty("events").EnumerateArray())
                    {
                        cursor = evt.GetProperty("sessionSequence").GetInt64();
                        string kind = evt.GetProperty("type").GetString()!;
                        if (Case == "approvedSingle" && !kind.Contains("delta")) Record(new { eventType = kind, sequence = cursor });
                        if (kind == "run.started" && Case == "cancelled")
                        {
                            using var stop = await SendJsonAsync(HttpMethod.Post, agent + "/commands/stop-active-root", new { }, owner);
                            Record(new { command = "cancel", outcome = stop.RootElement });
                        }
                        if (kind == "run.paused" && RequireApproval)
                        {
                            decisions++;
                            using var resolution = Case == "approvedSingle"
                                ? await SendJsonAsync(HttpMethod.Post, "/api/narad/v1/commands/resolve-interrupt",
                                    new { interruptId = evt.GetProperty("interruptId").GetString(), decision = "approve" }, owner)
                                : await SendJsonAsync(HttpMethod.Post, agent + "/commands/resolve-all-interrupts",
                                    new { approved = Case != "denied", stopRun = Case == "denied" }, owner);
                            Record(new { command = Case, outcome = resolution.RootElement });
                            if (Case == "approvedResume")
                            {
                                // The bulk endpoint can already have resumed the run. Keep observing
                                // the active turn even if the redundant command finds no waiting root.
                                using var body = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");
                                using var responseMessage = await Request(agent + "/commands/resume-waiting-root", owner, body);
                                using var resume = JsonDocument.Parse(await responseMessage.Content.ReadAsStringAsync());
                                Record(new { command = "resume", httpStatus = (int)responseMessage.StatusCode, outcome = resume.RootElement });
                                if (!responseMessage.IsSuccessStatusCode &&
                                    responseMessage.StatusCode is not (HttpStatusCode.Conflict or HttpStatusCode.NotFound))
                                    Broken = true;
                            }
                        }
                        if (kind == "view.opened") await ReadView(evt, liveFiles);
                        if (kind == "run.finished" && evt.TryGetProperty("response", out var response)) answer = response.GetString();
                        if (kind is "run.finished" or "run.cancelled" or "run.error") terminal = kind;
                        if (kind == "run.error") Record(new { kind, error = evt.TryGetProperty("message", out var message) ? message.GetString() : null });
                        if (kind == "run.cancelled" || kind.Contains("interrupt")) Record(new { kind });
                    }
                }
                if (terminal != null) UnconfirmedStop = false;
                if (RequireApproval) ApprovalDiagnostics();
                priorSession = session;
                priorSequence = cursor;
                while (HoldingResult && watch.Elapsed < TimeSpan.FromSeconds(390)) await Task.Delay(100);
                Record(new { terminal, answer, Calls, decisions, timedOut, midStopSent, CancellationObserved, watch.ElapsedMilliseconds });
                var replayCursor = 0L;
                while (true)
                {
                    using var fresh = await SendJsonAsync(HttpMethod.Get, history + "&afterSessionSequence=" + replayCursor, null, owner);
                    foreach (var evt in fresh.RootElement.GetProperty("events").EnumerateArray())
                    {
                        if (evt.GetProperty("type").GetString() == "view.opened") await ReadView(evt, replayFiles);
                    }
                    if (!fresh.RootElement.GetProperty("hasMore").GetBoolean()) break;
                    replayCursor = fresh.RootElement.GetProperty("nextSessionSequence").GetInt64();
                }
                using var listed = await SendJsonAsync(HttpMethod.Get, assets, null, owner);
                bool originalChecked = prior == null;
                var downloads = new List<string>();
                foreach (var item in listed.RootElement.GetProperty("assets").EnumerateArray())
                {
                    var url = item.GetProperty("downloadUrl").GetString()!;
                    var id = item.GetProperty("id").GetString()!;
                    using var live = await Request(url, owner);
                    live.EnsureSuccessStatusCode();
                    byte[] content = await live.Content.ReadAsByteArrayAsync();
                    if (uploads.TryGetValue(id, out var before))
                    {
                        Assert.True(before.SequenceEqual(content));
                        uploads.Remove(id);
                        continue;
                    }
                    var name = Path.GetFileName(item.GetProperty("fileName").GetString()!);
                    if (prior != null && name == Path.GetFileName(prior))
                    {
                        Assert.Equal(await File.ReadAllBytesAsync(prior), content);
                        Assert.True(replayFiles.Remove(name, out var oldView));
                        Assert.Equal(oldView, content);
                        originalChecked = true;
                        Record(new { previousSha256 = Convert.ToHexString(SHA256.HashData(content)) });
                        continue;
                    }
                    var folder = Directory.CreateDirectory(Path.Combine(Output, Case));
                    var saved = Path.Combine(folder.FullName, name);
                    File.WriteAllBytes(saved, content);
                    using var unauth = await Request(url, null);
                    using var foreign = await Request(url, other);
                    using var reload = await SendJsonAsync(HttpMethod.Get, assets, null, owner);
                    using var again = await Request(url, owner);
                    var repeat = await again.Content.ReadAsByteArrayAsync();
                    Record(new { name, size = content.Length, sha256 = Convert.ToHexString(SHA256.HashData(content)),
                        persisted = replayFiles.TryGetValue(name, out var replayed) && replayed.SequenceEqual(content),
                        liveView = liveFiles.TryGetValue(name, out var opened) && opened.SequenceEqual(content), sameBytes = repeat.SequenceEqual(content),
                        listedAfterReload = reload.RootElement.GetRawText().Contains(id, StringComparison.Ordinal),
                        anonymous = (int)unauth.StatusCode, foreign = (int)foreign.StatusCode, watch.ElapsedMilliseconds });
                    Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);
                    Assert.True(foreign.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound);
                    Assert.True(content.SequenceEqual(repeat));
                    if (opened == null || replayed == null || !opened.SequenceEqual(content) || !replayed.SequenceEqual(content))
                        Broken = true;
                    downloads.Add(saved);
                }
                Assert.Empty(uploads);
                Assert.True(originalChecked);
                int expected = Case switch
                {
                    "pdf-split" => 3,
                    "disabled" or "failed" or "denied" or "cancelled" or "midcancel" => 0,
                    _ => 1,
                };
                bool delivery = !timedOut && terminal != null &&
                    (Case is not ("cancelled" or "denied") || terminal == "run.cancelled") &&
                    (Case != "midcancel" || (midStopSent && CancellationObserved && terminal == "run.cancelled")) &&
                    downloads.Count == expected && liveFiles.Count == expected && replayFiles.Count == expected &&
                    (expected == 0 || terminal == "run.finished") && (!RequireApproval || decisions > 0) &&
                    (Case is not ("disabled" or "denied" or "cancelled") || Calls == 0) && (Case != "failed" || Calls > 0);
                Record(new { downloaded = downloads.Count, delivery, watch.ElapsedMilliseconds });
                if (!delivery) Broken = true;
                return downloads.Count == 1 ? downloads[0] : null;
            }
            catch (Exception exc)
            {
                Broken = true;
                Record(new { failure = exc.ToString(), watch.ElapsedMilliseconds });
                return null;
            }
        }
    }
}
