using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Kautuka.IntegrationTests;

public sealed partial class NaradJournalPersistenceTests
{
    private const string TranscriptPath = "/api/narad/v1/sessions/session-1/snapshot?agentId=agent-1";

    [Fact]
    public async Task TranscriptCompactsSixteenTurnsAndAttachesWithoutReplayingTheCoveredPrefix()
    {
        using var temp = NaradJournalTestDatabase.Create();
        temp.EnsureReady();
        temp.InsertAgent("agent-1", "agent-1");
        var store = CreateStore(temp);
        // Initialize the current SQLite schema before bulk inserting the test corpus.
        store.AppendNaradAuthorityEvent("agent-1", "agent-1", Draft("seed", "seed"));
        temp.ExecuteAgentStoreSql("agent-1", """
            WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i < 7440),
            turns AS (SELECT i, (i-1)/465 AS turn, (i-1)%465 + 1 AS seq FROM n),
            rows AS (
                SELECT *, 'run-'||turn AS root,
                    CASE seq WHEN 1 THEN 'run.started' WHEN 2 THEN 'message.user.recorded'
                      WHEN 3 THEN 'message.text.started' WHEN 464 THEN 'message.text.completed'
                      WHEN 465 THEN 'run.finished' ELSE 'message.text.delta' END AS kind
                FROM turns)
            INSERT INTO narad_runtime_journal(event_id, protocol_version, event_type, session_id, session_sequence,
                root_run_id, run_id, sequence, record_class, event_json, occurred_at)
            SELECT 'evt-'||i, 'narad/v1', kind, 'session-1', i, root, root, seq, 'authority',
                json_patch(json_object('eventId','evt-'||i,'type',kind,'protocolVersion','narad/v1',
                  'sessionId','session-1','sessionSequence',i,'runId',root,'rootRunId',root,
                  'sequence',seq,'timestamp','2026-08-05T00:00:00.0000000+00:00'),
                CASE seq WHEN 1 THEN '{}' WHEN 2 THEN json_object('messageId','user-'||turn,'content','Question','messageScope','run')
                  WHEN 3 THEN json_object('messageId','answer-'||turn,'role','assistant','messageScope','run')
                  WHEN 464 THEN json_object('messageId','answer-'||turn) WHEN 465 THEN '{}'
                  ELSE json_object('messageId','answer-'||turn,'delta','word ') END),
                '2026-08-05T00:00:00.0000000+00:00' FROM rows;
            """);
        await using var app = await NaradTestSupport.BuildAppAsync(configureHost: builder =>
        {
            builder.WebHost.UseTestServer();
            builder.Services.AddSingleton<IAgentDefinitionStore>(store);
        });
        using var client = app.GetTestClient();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var ct = deadline.Token;
        var watch = Stopwatch.StartNew();
        var full = await client.GetByteArrayAsync(new Uri(TranscriptPath, UriKind.Relative), ct);
        long initialMs = watch.ElapsedMilliseconds;
        using var document = JsonDocument.Parse(full);
        var snapshot = document.RootElement.GetProperty("snapshot");
        Assert.Equal(7440, snapshot.GetProperty("coversThroughSessionSequence").GetInt64());
        Assert.Equal(32, snapshot.GetProperty("messages").GetArrayLength());
        Assert.Equal(460 * 5, snapshot.GetProperty("messages")[31].GetProperty("content").GetString()!.Length);
        watch.Restart();
        var recent = await client.GetFromJsonAsync<JsonElement>(TranscriptPath + "&limit=4", ct);
        long pageMs = watch.ElapsedMilliseconds;
        Assert.Equal(4, recent.GetProperty("snapshot").GetProperty("messages").GetArrayLength());
        Assert.Equal("user-14", recent.GetProperty("snapshot").GetProperty("messages")[0].GetProperty("messageId").GetString());
        watch.Restart();
        var cached = await client.GetFromJsonAsync<JsonElement>(TranscriptPath + "&ifRevision=7440", ct);
        long cachedMs = watch.ElapsedMilliseconds;
        Assert.True(cached.GetProperty("unchanged").GetBoolean());
        watch.Restart();
        using var stream = await client.GetAsync(new Uri("/api/narad/v1/sessions/session-1/stream?agentId=agent-1&hydrate=false&afterSessionSequence=7440", UriKind.Relative),
            HttpCompletionOption.ResponseHeadersRead, ct);
        stream.EnsureSuccessStatusCode();
        var frames = await NaradTestSupport.ReadSseFramesAsync(await stream.Content.ReadAsStreamAsync(ct), 1, ct);
        long attachMs = watch.ElapsedMilliseconds;
        Assert.Contains("activeProfiles", Assert.Single(frames).Data, StringComparison.Ordinal);
        TestContext.Current.TestOutputHelper!.WriteLine(
            $"7440 events: {full.Length} bytes, first {initialMs} ms, four messages {pageMs} ms, unchanged {cachedMs} ms, attach {attachMs} ms");
        // Synthetic fixture only. The expanded answers exceed the SDK response limit.
        temp.ExecuteAgentStoreSql("agent-1", """
            UPDATE narad_runtime_journal SET event_json = json_set(event_json, '$.delta', printf('%0200d', 1))
            WHERE event_type = 'message.text.delta' AND session_id = 'session-1';
            """);
        var smaller = await client.GetFromJsonAsync<JsonElement>(TranscriptPath, ct);
        var rows = smaller.GetProperty("snapshot").GetProperty("messages");
        Assert.InRange(rows.GetArrayLength(), 1, 31);
        Assert.Equal("answer-15", rows[rows.GetArrayLength() - 1].GetProperty("messageId").GetString());
        Assert.Equal(460 * 200, rows[rows.GetArrayLength() - 1].GetProperty("content").GetString()!.Length);
        Assert.Equal(rows[0].GetProperty("sessionSequence").GetInt64(), smaller.GetProperty("nextBeforeSessionSequence").GetInt64());

    }

    [Fact]
    public async Task TranscriptPagesResumeBeforeActiveRootAndInvalidateCachedContentOnRedaction()
    {
        using var temp = NaradJournalTestDatabase.Create();
        temp.EnsureReady();
        temp.InsertAgent("agent-1", "agent-1");
        var store = CreateStore(temp);
        var ct = TestContext.Current.CancellationToken;
        await using var app = await NaradTestSupport.BuildAppAsync(configureHost: builder =>
        {
            builder.WebHost.UseTestServer();
            builder.Services.AddSingleton<IAgentDefinitionStore>(store);
        });
        using var client = app.GetTestClient();
        var empty = await client.GetFromJsonAsync<JsonElement>(TranscriptPath, ct);
        Assert.Equal(0, empty.GetProperty("revision").GetInt64());
        Assert.Empty(empty.GetProperty("snapshot").GetProperty("messages").EnumerateArray());
        int number = 0;
        void Add(string type, string body, string? root = "root")
        {
            using var data = JsonDocument.Parse(body);
            store.AppendNaradAuthorityEvent("agent-1", "agent-1", Draft(
                "event-" + (++number).ToString(System.Globalization.CultureInfo.InvariantCulture), "session-1",
                rootRunId: root, runId: root, eventType: type, body: data.RootElement));
        }
        Add("run.started", "{}");
        Add("message.user.recorded", """{"messageId":"question","content":"Hello","messageScope":"run"}""");
        Add("reasoning.started", """{"reasoningId":"r","messageId":"answer"}""");
        Add("reasoning.delta", """{"reasoningId":"r","delta":"Public thought"}""");
        Add("reasoning.completed", """{"reasoningId":"r"}""");
        Add("progress.recorded", """{"progressId":"p","privacy":"internal","label":"secret progress"}""");
        Add("progress.recorded", """{"progressId":"visible","privacy":"public","label":"Reading","status":"completed"}""");
        Add("tool.call.started", """{"toolCallId":"call","toolName":"search","args":{"secret":"secret input"}}""");
        Add("tool.call.finished", """{"toolCallId":"call","outcome":"success","response":"secret output"}""");
        Add("message.text.started", """{"messageId":"answer","role":"assistant","messageScope":"run"}""");
        Add("message.text.delta", """{"messageId":"answer","delta":"Visible answer"}""");
        Add("message.text.completed", """{"messageId":"answer"}""");
        Add("run.finished", """{"usage":{"totalTokens":31,"private":"secret usage"}}""");
        int covered = number;
        Add("run.started", "{}", "active");
        Add("message.user.recorded", """{"messageId":"pending","content":"Active turn"}""", "active");
        Add("run.paused", "{}", "active");
        int revision = number;
        var current = await client.GetFromJsonAsync<JsonElement>(TranscriptPath + "&limit=1", ct);
        Assert.Equal(revision, current.GetProperty("revision").GetInt64());
        Assert.Equal("active", current.GetProperty("activeRootRunId").GetString());
        var snapshot = current.GetProperty("snapshot");
        Assert.Equal("messages.snapshot", snapshot.GetProperty("type").GetString());
        Assert.Equal(covered, snapshot.GetProperty("coversThroughSessionSequence").GetInt64());
        var row = Assert.Single(snapshot.GetProperty("messages").EnumerateArray());
        Assert.Equal("Visible answer", row.GetProperty("content").GetString());
        Assert.Equal("root", row.GetProperty("rootRunId").GetString());
        Assert.True(row.GetProperty("timestamp").TryGetDateTimeOffset(out _));
        Assert.DoesNotContain("secret", current.GetRawText(), StringComparison.Ordinal);
        var detail = Assert.Single(current.GetProperty("details").EnumerateArray());
        Assert.Equal("answer", detail.GetProperty("messageId").GetString());
        Assert.Equal("Public thought", detail.GetProperty("reasoning").GetString());
        Assert.Equal(2, detail.GetProperty("actions").GetArrayLength());
        Assert.Equal(31, detail.GetProperty("usage").GetProperty("totalTokens").GetInt32());
        var cursor = current.GetProperty("nextBeforeSessionSequence").GetInt64();
        string olderPath = FormattableString.Invariant($"{TranscriptPath}&revision={revision}&beforeSessionSequence={cursor}&limit=1");
        var older = await client.GetFromJsonAsync<JsonElement>(olderPath, ct);
        Assert.Equal("Hello", Assert.Single(older.GetProperty("snapshot").GetProperty("messages").EnumerateArray()).GetProperty("content").GetString());
        Assert.Equal(JsonValueKind.Null, older.GetProperty("nextBeforeSessionSequence").ValueKind);
        Assert.Empty(older.GetProperty("details").EnumerateArray());
        string check = FormattableString.Invariant($"{TranscriptPath}&ifRevision={revision}");
        var cached = await client.GetFromJsonAsync<JsonElement>(check, ct);
        Assert.True(cached.GetProperty("unchanged").GetBoolean());
        Assert.False(cached.TryGetProperty("snapshot", out _));
        Add("message.redacted", """{"messageId":"answer","displayReplacement":"Hidden"}""", null);
        using var stale = await client.GetAsync(new Uri(olderPath, UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var updated = await client.GetFromJsonAsync<JsonElement>(check, ct);
        Assert.Contains("Hidden", updated.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("Visible answer", updated.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("Public thought", updated.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("Active turn", updated.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TranscriptKeepsPublicFailureOnPromptWhenNoAnswerWasProduced()
    {
        using var temp = NaradJournalTestDatabase.Create();
        temp.EnsureReady();
        temp.InsertAgent("agent-1", "agent-1");
        var store = CreateStore(temp);
        var ct = TestContext.Current.CancellationToken;
        await using var app = await NaradTestSupport.BuildAppAsync(configureHost: builder =>
        {
            builder.WebHost.UseTestServer();
            builder.Services.AddSingleton<IAgentDefinitionStore>(store);
        });
        using var client = app.GetTestClient();
        void Add(string type, string body)
        {
            using var data = JsonDocument.Parse(body);
            store.AppendNaradAuthorityEvent("agent-1", "agent-1", Draft(
                "event-" + type, "session-1", rootRunId: "root", runId: "root", eventType: type, body: data.RootElement));
        }
        Add("run.started", "{}");
        Add("message.user.recorded", """{"messageId":"question","content":"Hello","messageScope":"run"}""");
        Add("run.error", """{"message":"Run failed.","code":"invalid_tool_arguments","private":"secret payload"}""");
        var current = await client.GetFromJsonAsync<JsonElement>(TranscriptPath, ct);
        var detail = Assert.Single(current.GetProperty("details").EnumerateArray());
        Assert.Equal("question", detail.GetProperty("messageId").GetString());
        Assert.Contains("tool arguments", detail.GetProperty("failure").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("secret payload", current.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TranscriptChecksAccessAndBoundsBeforeCacheValidation()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var app = await NaradTestSupport.BuildAppAsync();
        using var client = app.GetTestClient();
        foreach (var suffix in new[] { "&limit=0", "&limit=101", "&revision=1", "&beforeSessionSequence=9", "&ifRevision=-1" })
        {
            using var bad = await client.GetAsync(new Uri(TranscriptPath + suffix, UriKind.Relative), ct);
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        }
        using var forbidden = await client.GetAsync(new Uri("/api/narad/v1/sessions/session-1/snapshot?agentId=other&ifRevision=0", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var missing = await client.GetAsync(new Uri("/api/narad/v1/sessions/missing/snapshot?agentId=agent-1&ifRevision=0", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }
}
