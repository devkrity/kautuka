using System.Net;
using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.ChannelHost;
using Kautuka.ChannelHost.Grpc;
using Kautuka.ChannelHost.Hosting;
using Kautuka.ChannelHost.Providers.Slack;
using Kautuka.ChannelContracts.Channels;
using Kautuka.NetworkAccess.Client;
using Kautuka.Protos;

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kautuka.IntegrationTests;

public sealed class SlackSocketModeDispatchTests
{
    [Theory]
    [InlineData(5, 1, null)]
    [InlineData(1, 5, null)]
    [InlineData(5, 1, "file_share")]
    [InlineData(1, 5, "file_share")]
    public async Task FileSharesRetainEveryDescriptorAndMessageBoundaryAfterRedelivery(int filesPerMessage, int messages, string? subtype)
    {
        using DispatchFixture fixture = new(paired: true);
        for (int number = 0; number < filesPerMessage * messages; number++)
            fixture.Http.Files.Add($"F{number}", Enumerable.Repeat((byte)number, 100 + number).ToArray());
        for (int index = 0; index < messages; index++)
        {
            JsonObject payload = JsonSerializer.SerializeToNode(new
            {
                event_id = $"share-{index}",
                @event = new
                {
                    type = "message",
                    channel_type = "im",
                    user = "U_OWNER",
                    channel = "D_OWNER",
                    text = index == 0 ? "" : "More files",
                    thread_ts = messages == 1 ? "1234.000001" : null,
                    files = Enumerable.Range(index * filesPerMessage, filesPerMessage)
                        .Select(number => new { id = $"F{number}", name = $"report-{number}.pdf", mimetype = "application/pdf", size = 100 + number }),
                },
            })!.AsObject();
            if (subtype is not null) payload["event"]!["subtype"] = subtype;
            await fixture.SendAsync("events_api", payload.ToJsonString());
            await fixture.SendAsync("events_api", payload.ToJsonString());
        }

        Assert.Equal(messages * 2, fixture.Socket.Messages.Count);
        Assert.Equal(messages, fixture.IngressCount);
        IReadOnlyList<ChannelInboundEventMessage> queued = await fixture.ReadReopenedIngressAsync(messages);
        for (int index = 0; index < messages; index++)
        {
            ChannelInboundEventMessage message = queued[index];
            Assert.Equal($"share-{index}", message.EventId);
            Assert.Equal(messages == 1 ? "1234.000001" : "", message.ConversationThreadId);
            Assert.Equal(index == 0 ? "" : "More files", message.Text);
            Assert.Equal(filesPerMessage, message.InboundMedia.Count);
            for (int offset = 0; offset < filesPerMessage; offset++)
            {
                int number = index * filesPerMessage + offset;
                InboundMediaDescriptorMessage file = message.InboundMedia[offset];
                Assert.Equal($"F{number}", file.MediaId);
                Assert.Equal(file.MediaId, file.ProviderUniqueId);
                Assert.Equal($"report-{number}.pdf", file.FileName);
                Assert.Equal("application/pdf", file.ContentType);
                Assert.Equal(100L + number, file.SizeBytes);
                Assert.True(fixture.Ingress.ContainsAdmittedMedia(fixture.AttachmentId, message.EventId, file.MediaId));

                var chunks = new List<ReadInboundMediaChunk>();
                await foreach (ReadInboundMediaChunk chunk in fixture.Worker.ReadInboundMediaAsync(
                    fixture.AttachmentId, new ReadInboundMediaRequest { MediaId = file.MediaId }, TestContext.Current.CancellationToken))
                    chunks.Add(chunk);
                Assert.Equal(file.FileName, chunks[0].FileName);
                Assert.Equal(file.ContentType, chunks[0].ContentType);
                Assert.True(chunks[^1].IsFinal);
                Assert.Equal(fixture.Http.Files[file.MediaId], chunks.SelectMany(chunk => chunk.Content).ToArray());
            }
        }
    }

    [Fact]
    public async Task FileShareCaptionCannotClaimUnpairedConnection()
    {
        using DispatchFixture fixture = new(paired: false);
        string payload = JsonSerializer.Serialize(new
        {
            event_id = "share-code",
            @event = new
            {
                type = "message",
                subtype = "file_share",
                channel_type = "im",
                user = "U_OWNER",
                channel = "D_OWNER",
                text = fixture.PairingCode,
                files = new[] { new { id = "F1" } },
            },
        });
        await fixture.SendAsync("events_api", payload);
        await fixture.SendAsync("events_api", """{"event_id":"after-file","event":{"type":"message","channel_type":"im","user":"U_OWNER","channel":"D_OWNER","text":"hello"}}""");
        Assert.Equal(2, fixture.Socket.Messages.Count);
        Assert.Equal(0, fixture.IngressCount);
    }

    [Fact]
    public async Task SlackAcknowledgesDurableOwnerFailureAndRecoversTheNoticeAfterReopen()
    {
        using DispatchFixture fixture = new(paired: true);
        const string payload = """{"event_id":"owner-message","event":{"type":"message","channel_type":"im","user":"U_OWNER","channel":"D_OWNER","text":"private sample"}}""";
        await fixture.SendAsync("events_api", payload.Replace("owner-message", "warmup", StringComparison.Ordinal));
        fixture.FailIngressWrites(includeNotice: false);
        await fixture.SendAsync("events_api", payload);
        Assert.Equal(2, fixture.Socket.Messages.Count);
        fixture.RestoreIngressWrites();
        await fixture.SendAsync("events_api", payload);

        IReadOnlyList<ChannelInboundEventMessage> queued = await fixture.ReadReopenedIngressAsync(2);
        ChannelInboundEventMessage notice = Assert.Single(queued, evt => evt.EventType == ChannelInboundEventTypes.IntakeFailed);
        Assert.EndsWith("owner-message", notice.EventId, StringComparison.Ordinal);
        Assert.Equal("D_OWNER", notice.ConversationId);
        Assert.Empty(notice.Text);
        Assert.Empty(notice.PayloadJson);
        Assert.Equal(2, fixture.IngressCount);
    }

    [Fact]
    public async Task FailedEnqueueLeavesEnvelopeUnacknowledgedAndRedeliveryIsSavedOnce()
    {
        using DispatchFixture fixture = new(paired: true);
        const string payload = """{"event_id":"owner-message","event":{"type":"message","channel_type":"im","user":"U_OWNER","channel":"D_OWNER","text":"hello"}}""";
        await fixture.SendAsync("events_api", payload.Replace("owner-message", "warmup", StringComparison.Ordinal));
        fixture.FailIngressWrites(includeNotice: true);

        await fixture.SendAsync("events_api", payload);
        Assert.Equal(1, fixture.IngressCount);
        Assert.Single(fixture.Socket.Messages);

        fixture.RestoreIngressWrites();
        await fixture.SendAsync("events_api", payload);
        await fixture.SendAsync("events_api", payload);
        Assert.Equal(2, fixture.IngressCount);
        Assert.Equal(3, fixture.Socket.Messages.Count);
    }

    [Fact]
    public async Task BotEchoInOwnerDmIsAcknowledgedWithoutNoticeOrIngress()
    {
        using DispatchFixture fixture = new(paired: true);
        await fixture.SendAsync("events_api", """{"event_id":"bot-echo","event":{"type":"message","channel_type":"im","user":"U_BOT","bot_id":"B_BOT","channel":"D_OWNER","text":"echo"}}""");

        Assert.Equal(0, fixture.IngressCount);
        Assert.DoesNotContain(fixture.Http.Requests, request => request.Uri?.AbsolutePath == "/api/chat.postMessage");
        Assert.Equal("env-1", fixture.Socket.Messages.Single().RootElement.GetProperty("envelope_id").GetString());
    }

    [Fact]
    public async Task NonOwnerDmGetsOnlyOneNoticeAndNoIngress()
    {
        using DispatchFixture fixture = new(paired: true, attachmentId: "slack-notice-" + Guid.NewGuid().ToString("N"));
        const string payload = """{"event_id":"non-owner","event":{"type":"message","channel_type":"im","user":"U_OTHER","channel":"D_OTHER","text":"hello"}}""";

        await fixture.SendAsync("events_api", payload);
        await fixture.SendAsync("events_api", payload.Replace("non-owner", "non-owner-2", StringComparison.Ordinal));

        Assert.Equal(0, fixture.IngressCount);
        Assert.Equal(1, fixture.Http.Requests.Count(request => request.Uri?.AbsolutePath == "/api/chat.postMessage"));
    }

    [Fact]
    public async Task PairingCodeIsConsumedByChannelHostAndOnlyLaterMessagesReachGateway()
    {
        using DispatchFixture fixture = new(paired: false);
        await fixture.SendAsync("events_api", """{"event_id":"hello","event":{"type":"message","channel_type":"im","user":"U_OWNER","channel":"D_OWNER","text":"hello"}}""");
        Assert.Equal(0, fixture.IngressCount);

        await fixture.SendAsync("events_api", """{"event_id":"pair-code","event":{"type":"message","channel_type":"im","user":"U_OWNER","channel":"D_OWNER","text":" CODE "}}""".Replace("CODE", fixture.PairingCode, StringComparison.Ordinal));
        Assert.Equal(0, fixture.IngressCount);
        await fixture.SendAsync("events_api", """{"event_id":"pair-code","event":{"type":"message","channel_type":"im","user":"U_OWNER","channel":"D_OWNER","text":" CODE "}}""".Replace("CODE", fixture.PairingCode, StringComparison.Ordinal));
        Assert.Equal(0, fixture.IngressCount);
        Assert.Contains(fixture.Http.Requests, request => request.Uri?.AbsolutePath == "/api/chat.postMessage");
        await fixture.SendAsync("events_api", """{"event_id":"after-pairing","event":{"type":"message","channel_type":"im","user":"U_OWNER","channel":"D_OWNER","text":"hello"}}""");
        Assert.Equal(1, fixture.IngressCount);
    }

    [Fact]
    public async Task NonDmSlashRefusalIsIncludedInSocketAckAndNotPostedByBot()
    {
        using DispatchFixture fixture = new(paired: true);
        await fixture.SendAsync("slash_commands", """{"user_id":"U_OWNER","channel_id":"C123","command":"/kautuka-sessions","text":""}""");

        JsonElement ack = fixture.Socket.Messages.Single().RootElement;
        Assert.Equal("env-1", ack.GetProperty("envelope_id").GetString());
        Assert.Equal("ephemeral", ack.GetProperty("payload").GetProperty("response_type").GetString());
        Assert.Contains("direct message", ack.GetProperty("payload").GetProperty("text").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(fixture.Http.Requests);
        Assert.Equal(0, fixture.IngressCount);
    }

    [Fact]
    public async Task NonOwnerBlockActionPostsEphemeralRefusalToResponseUrl()
    {
        using DispatchFixture fixture = new(paired: true);
        await fixture.SendAsync("interactive", """{"type":"block_actions","user":{"id":"U_OTHER"},"channel":{"id":"D_OTHER"},"response_url":"https://hooks.slack.com/response","actions":[{"action_id":"approve","value":"hitl:abc:approve"}]}""");

        CapturedHttpRequest request = Assert.Single(fixture.Http.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("hooks.slack.com", request.Uri?.Host);
        Assert.Equal("ephemeral", request.Body.RootElement.GetProperty("response_type").GetString());
        Assert.Equal("env-1", fixture.Socket.Messages.Single().RootElement.GetProperty("envelope_id").GetString());
        Assert.True(fixture.Sequence.IndexOf("ack") < fixture.Sequence.IndexOf("http"));
        Assert.Equal(0, fixture.IngressCount);
    }

    [Fact]
    public async Task SocketFailureBackoffResetsAfterConnectionAndCleanServerDisconnect()
    {
        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(10));
        List<int> backoffAttempts = [];
        AdvancingTimeProvider clock = new();
        using DispatchFixture fixture = new(paired: true,
            socketConnector: (_, _) => Task.FromResult<WebSocket>(new RecordingWebSocket(
                ["{\"type\":\"hello\"}", "{\"type\":\"disconnect\"}"],
                onReceive: _ => clock.Advance(TimeSpan.FromSeconds(11)))),
            retryDelay: attempt =>
            {
                backoffAttempts.Add(attempt);
                if (backoffAttempts.Count == 2)
                {
                    cancellation.Cancel();
                }

                return TimeSpan.Zero;
            },
            connectionTimeProvider: clock);
        fixture.Http.ConnectionOpenResponses.Enqueue("{\"ok\":false,\"error\":\"temporarily_unavailable\"}");
        fixture.Http.ConnectionOpenResponses.Enqueue("{\"ok\":true,\"url\":\"wss://wss-primary.slack.com/link/?ticket=1\"}");
        fixture.Http.ConnectionOpenResponses.Enqueue("{\"ok\":false,\"error\":\"temporarily_unavailable\"}");

        await fixture.WorkerRunConnectionLoopAsync(cancellation.Token);

        Assert.True(backoffAttempts.Count >= 2);
        Assert.Equal(1, backoffAttempts[0]);
        Assert.Equal(1, backoffAttempts[1]);
        Assert.True(fixture.Http.Requests.Count(request => request.Uri?.AbsolutePath == "/api/apps.connections.open") >= 3);
    }

    [Fact]
    public async Task HelloThenImmediateDisconnectBacksOffBeforeReconnect()
    {
        using CancellationTokenSource cancellation = new();
        List<int> backoffAttempts = [];
        using DispatchFixture fixture = new(paired: true,
            socketConnector: static (_, _) => Task.FromResult<WebSocket>(new RecordingWebSocket(
                ["{\"type\":\"hello\"}", "{\"type\":\"disconnect\"}"])),
            retryDelay: attempt =>
            {
                backoffAttempts.Add(attempt);
                cancellation.Cancel();
                return TimeSpan.FromSeconds(1);
            });
        fixture.Http.ConnectionOpenResponses.Enqueue("{\"ok\":true,\"url\":\"wss://wss-primary.slack.com/link/?ticket=1\"}");

        await fixture.WorkerRunConnectionLoopAsync(cancellation.Token);

        Assert.Equal([1], backoffAttempts);
        Assert.Equal(1, fixture.Http.Requests.Count(request => request.Uri?.AbsolutePath == "/api/apps.connections.open"));
    }

    [Fact]
    public void TransientIdentitySyncFailureRetriesWithExponentialBackoff()
    {
        using DispatchFixture fixture = new(paired: true);
        DateTimeOffset now = DateTimeOffset.Parse("2026-10-23T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        fixture.Worker.RecordIdentitySyncFailureForTest(fixture.AttachmentId, "xoxb-test", "ratelimited", now);
        DateTimeOffset firstRetry = Assert.IsType<DateTimeOffset>(fixture.Worker.GetIdentitySyncRetryAfterForTest(fixture.AttachmentId));

        Assert.True(fixture.Worker.ShouldDeferIdentitySyncForTest(fixture.AttachmentId, "xoxb-test", firstRetry.AddTicks(-1)));
        Assert.False(fixture.Worker.ShouldDeferIdentitySyncForTest(fixture.AttachmentId, "xoxb-test", firstRetry));

        fixture.Worker.RecordIdentitySyncFailureForTest(fixture.AttachmentId, "xoxb-test", null, firstRetry);
        DateTimeOffset secondRetry = Assert.IsType<DateTimeOffset>(fixture.Worker.GetIdentitySyncRetryAfterForTest(fixture.AttachmentId));
        Assert.Equal(TimeSpan.FromSeconds(10), secondRetry - firstRetry);
        Assert.False(fixture.Worker.ShouldDeferIdentitySyncForTest(fixture.AttachmentId, "xoxb-replaced", firstRetry));
    }

    [Fact]
    public async Task SupervisorRestartsACompletedConnectionTask()
    {
        using CancellationTokenSource cancellation = new();
        TaskCompletionSource secondStart = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int starts = 0;
        using DispatchFixture fixture = new(paired: true,
            connectionLoopRunner: (_, _, _, _) =>
            {
                if (Interlocked.Increment(ref starts) >= 2) secondStart.TrySetResult();
                return Task.CompletedTask;
            },
            supervisorPollDelay: TimeSpan.FromMilliseconds(10));

        Task supervisor = fixture.Worker.RunAsync(cancellation.Token);
        await secondStart.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => supervisor);
        Assert.True(starts >= 2);
    }

    [Fact]
    public async Task IngressRateLimitIsAcknowledgedAfterSavingOwnerFailureNotices()
    {
        using DispatchFixture fixture = new(paired: true, withIngressGovernor: true);
        for (int index = 0; index < 302; index++)
        {
            string eventId = $"limited-{index}";
            string payload = JsonSerializer.Serialize(new { event_id = eventId, @event = new { type = "message", channel_type = "im", user = "U_OWNER", channel = "D_OWNER", text = "hello" } });
            await fixture.SendAsync("events_api", payload);
        }

        Assert.Equal(302, fixture.Socket.Messages.Count);
        Assert.Equal("env-1", fixture.Socket.Messages[^1].RootElement.GetProperty("envelope_id").GetString());
        Assert.Equal(302, fixture.IngressCount);
        IReadOnlyList<ChannelInboundEventMessage> queued = await fixture.ReadReopenedIngressAsync(302);
        Assert.Equal(2, queued.Count(evt => evt.EventType == ChannelInboundEventTypes.IntakeFailed));
    }

    [Fact]
    public async Task FailedSocketOpenIsRetriedWithBoundedBackoff()
    {
        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(15));
        List<int> backoffAttempts = [];
        using DispatchFixture fixture = new(paired: true, retryDelay: attempt =>
        {
            backoffAttempts.Add(attempt);
            if (backoffAttempts.Count == 2)
                cancellation.Cancel();
            return TimeSpan.FromMilliseconds(10);
        });
        fixture.Http.FailFirstConnectionOpen = true;
        await fixture.WorkerRunConnectionLoopAsync(cancellation.Token);

        Assert.InRange(fixture.Http.Requests.Count(request => request.Uri?.AbsolutePath == "/api/apps.connections.open"), 2, int.MaxValue);
        Assert.Equal([1, 2], backoffAttempts);
        Assert.True(SlackSocketModeWorker.GetConnectionBackoffDelay(100) <= TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task RevokingNetworkPermissionClosesAnEstablishedSocketAndBlocksReconnect()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var permission = new PausableSocketPermission();
        var checker = new NetworkAccessWebSocketChecker(permission);
        var socket = new RecordingWebSocket(stayOpen: true);
        var deniedReconnect = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var fixture = new DispatchFixture(paired: true, supervisorPollDelay: TimeSpan.FromMilliseconds(20), webSocketChecker: checker,
            socketConnector: async (uri, token) =>
            {
                try { await checker.CheckAsync(uri, token); }
                catch (NetworkAccessDeniedException)
                {
                    deniedReconnect.TrySetResult();
                    throw;
                }
                return socket;
            });
        const string openResponse = """{"ok":true,"url":"wss://wss-primary.slack.com/fixture"}""";
        fixture.Http.ConnectionOpenResponses.Enqueue(openResponse);
        fixture.Http.ConnectionOpenResponses.Enqueue(openResponse);
        Task run = fixture.Worker.RunAsync(timeout.Token);
        try
        {
            await socket.Receiving.Task.WaitAsync(timeout.Token);
            Assert.False(socket.Disposed.Task.IsCompleted);
            permission.Pause();
            await socket.Disposed.Task.WaitAsync(timeout.Token);
            await deniedReconnect.Task.WaitAsync(timeout.Token);
        }
        finally
        {
            await timeout.CancelAsync();
            try { await run; }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
        }
    }

    private sealed class PausableSocketPermission : INetworkAccessChecker
    {
        private volatile bool paused;
        public void Pause() => paused = true;
        public Task<NetworkAccessCheckResult> CheckAsync(OutboundTarget target, CancellationToken cancellationToken = default)
            => Task.FromResult(paused ? NetworkAccessCheckResult.CreatePaused("blocked") : NetworkAccessCheckResult.CreateAllowed("rule_system"));
    }

    [Fact]
    public async Task ReplacingAppTokenClosesPreviousConnectionAndStartsWithNewToken()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstStopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var replacementStarted = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var fixture = new DispatchFixture(paired: true, supervisorPollDelay: TimeSpan.FromMilliseconds(20),
            connectionLoopRunner: async (_, _, token, cancellationToken) =>
            {
                if (token == "xapp-test")
                {
                    firstStarted.TrySetResult();
                    try { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); }
                    finally { firstStopped.TrySetResult(); }
                }
                else
                {
                    replacementStarted.TrySetResult(token);
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }
            });
        Task run = fixture.Worker.RunAsync(timeout.Token);
        try
        {
            await firstStarted.Task.WaitAsync(timeout.Token);
            fixture.ReplaceAppToken("xapp-replacement");
            Assert.Equal("xapp-replacement", await replacementStarted.Task.WaitAsync(timeout.Token));
            Assert.True(firstStopped.Task.IsCompletedSuccessfully);
        }
        finally
        {
            await timeout.CancelAsync();
            try { await run; }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
        }
    }

    private sealed class DispatchFixture : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "kautuka-slack-dispatch-" + Guid.NewGuid().ToString("N"));
        private readonly ChannelHostDatabase database;
        private readonly SlackSocketModeWorker worker;
        private readonly ChannelRuntimeCredentialStore credentials = new();
        private readonly string attachmentId;
        private readonly string ownerId = "user-1";

        public DispatchFixture(bool paired, string? attachmentId = null, bool withIngressGovernor = false,
            Func<Uri, CancellationToken, Task<WebSocket>>? socketConnector = null,
            Func<int, TimeSpan>? retryDelay = null,
            Func<string, string, string, CancellationToken, Task>? connectionLoopRunner = null,
            TimeSpan? supervisorPollDelay = null,
            TimeProvider? connectionTimeProvider = null,
            NetworkAccessWebSocketChecker? webSocketChecker = null)
        {
            this.attachmentId = attachmentId ?? "slack-dispatch-" + Guid.NewGuid().ToString("N");
            IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Kautuka:ContainerStateRoot"] = root,
            }).Build();
            database = new ChannelHostDatabase(configuration);
            database.EnsureReady();
            ChannelAttachmentStore attachments = new(database, credentials);
            JsonObject settings = new()
            {
                ["owner_user_id"] = ownerId,
                ["slack_dm_channel_id"] = "D_OWNER",
                ["bot_user_id"] = "U_BOT",
                ["bot_id"] = "B_BOT",
            };
            if (paired) settings["slack_owner_user_id"] = "U_OWNER";
            UpsertAttachmentRequest upsert = new() { AttachmentId = this.attachmentId, ProviderKey = "slack", ExpectedSchemaVersion = "slack/v1" };
            upsert.Settings.AddRange(ChannelAttachmentStore.ToSettingValues(settings));
            _ = attachments.UpsertAttachment(upsert);
            if (paired) attachments.ApplySettingsPatch(this.attachmentId, settings);
            else PairingCode = attachments.ManageSlackPairing(this.attachmentId, true).Code;
            ReplaceAppToken("xapp-test");
            Ingress = new ChannelIngressStore(database);
            Sequence = [];
            Http = new RecordingHttpFactory(Sequence);
            Socket = new RecordingWebSocket(sequence: Sequence);
            worker = new SlackSocketModeWorker(attachments, credentials, Ingress, new ChannelOutboundAssetStore(database, configuration), Http,
                NullLogger<SlackSocketModeWorker>.Instance,
                withIngressGovernor ? new ChannelResourceGovernor(TimeProvider.System) : null,
                socketConnector: socketConnector,
                connectionBackoffDelay: retryDelay,
                connectionLoopRunner: connectionLoopRunner,
                supervisorPollInterval: supervisorPollDelay,
                connectionTimeProvider: connectionTimeProvider,
                webSocketChecker: webSocketChecker);
        }

        public string PairingCode { get; } = string.Empty;
        public string AttachmentId => attachmentId;
        public void ReplaceAppToken(string token)
            => credentials.Replace(attachmentId, [new RuntimeCredentialValue { FieldKey = "bot_token", SecretValue = "xoxb-test" }, new RuntimeCredentialValue { FieldKey = "app_token", SecretValue = token }]);

        public Task WorkerRunConnectionLoopAsync(CancellationToken cancellationToken)
            => worker.RunConnectionLoopSafeAsync(attachmentId, ownerId, "xapp-test", cancellationToken);

        public SlackSocketModeWorker Worker => worker;
        public ChannelIngressStore Ingress { get; }
        public RecordingHttpFactory Http { get; }
        public RecordingWebSocket Socket { get; }
        public List<string> Sequence { get; }
        public int IngressCount
        {
            get
            {
                using SqliteConnection connection = database.OpenConnection();
                using SqliteCommand command = connection.CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='channel_ingress_outbox'";
                if ((long)(command.ExecuteScalar() ?? 0L) == 0) return 0;
                command.CommandText = "SELECT COUNT(*) FROM channel_ingress_outbox";
                return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        public void FailIngressWrites(bool includeNotice)
        {
            using SqliteConnection connection = database.OpenConnection();
            using SqliteCommand command = connection.CreateCommand();
            if (includeNotice)
                command.CommandText = "CREATE TRIGGER fail_intake BEFORE INSERT ON channel_ingress_outbox BEGIN SELECT RAISE(ABORT, 'save unavailable'); END";
            else
                command.CommandText = "CREATE TRIGGER fail_intake BEFORE INSERT ON channel_provider_cursors BEGIN SELECT RAISE(ABORT, 'save unavailable'); END";
            command.ExecuteNonQuery();
        }

        public void RestoreIngressWrites()
        {
            using SqliteConnection connection = database.OpenConnection();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "DROP TRIGGER fail_intake";
            command.ExecuteNonQuery();
        }

        public async Task<IReadOnlyList<ChannelInboundEventMessage>> ReadReopenedIngressAsync(int count)
        {
            using var reopened = new ChannelIngressStore(database);
            var events = new List<ChannelInboundEventMessage>();
            await foreach (ChannelInboundEventMessage evt in reopened.StreamAsync("gateway-ingress", TestContext.Current.CancellationToken))
            {
                events.Add(evt);
                if (events.Count == count) break;
            }
            return events;
        }

        public async Task SendAsync(string type, string payload)
        {
            MethodInfo? method = typeof(SlackSocketModeWorker).GetMethod("HandleWebSocketMessageAsync", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(method);
            Assert.True(method!.GetParameters()[3].ParameterType.IsAssignableFrom(Socket.GetType()), "Socket Mode handler must accept a fake WebSocket for protocol-level tests.");
            using JsonDocument payloadDocument = JsonDocument.Parse(payload);
            string envelope = JsonSerializer.Serialize(new { type, envelope_id = "env-1", payload = payloadDocument.RootElement });
            using MemoryStream stream = new(Encoding.UTF8.GetBytes(envelope));
            Task task = (Task)method.Invoke(worker, [attachmentId, ownerId, stream, Socket, CancellationToken.None])!;
            await task;
        }

        public void Dispose()
        {
            Ingress.Dispose();
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private sealed class RecordingWebSocket : WebSocket
    {
        private readonly Queue<string> incoming;
        private readonly List<string>? sequence;
        private readonly Action<string>? onReceive;
        private readonly bool stayOpen;
        private WebSocketState state = WebSocketState.Open;

        public RecordingWebSocket(IEnumerable<string>? incoming = null, List<string>? sequence = null, Action<string>? onReceive = null, bool stayOpen = false)
        {
            this.incoming = new Queue<string>(incoming ?? []);
            this.sequence = sequence;
            this.onReceive = onReceive;
            this.stayOpen = stayOpen;
        }

        public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Receiving { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<JsonDocument> Messages { get; } = [];
        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => state;
        public override string? SubProtocol => null;
        public override void Abort() { }
        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) { state = WebSocketState.Closed; return Task.CompletedTask; }
        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) { state = WebSocketState.CloseSent; return Task.CompletedTask; }
        public override void Dispose() => Disposed.TrySetResult();
        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            if (stayOpen)
            {
                Receiving.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            if (incoming.Count == 0) return new WebSocketReceiveResult(0, WebSocketMessageType.Close, true);
            byte[] bytes = Encoding.UTF8.GetBytes(incoming.Dequeue());
            onReceive?.Invoke(Encoding.UTF8.GetString(bytes));
            bytes.AsSpan().CopyTo(buffer.AsSpan());
            return new WebSocketReceiveResult(bytes.Length, WebSocketMessageType.Text, true);
        }
        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            Messages.Add(JsonDocument.Parse(buffer));
            sequence?.Add("ack");
            return Task.CompletedTask;
        }
    }

    private sealed class AdvancingTimeProvider : TimeProvider
    {
        private long timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref timestamp);
        public void Advance(TimeSpan elapsed) => Interlocked.Add(ref timestamp, elapsed.Ticks);
    }

    private sealed class RecordingHttpFactory(List<string> sequence) : IHttpClientFactory
    {
        private readonly List<string> sequence = sequence;
        public List<CapturedHttpRequest> Requests { get; } = [];
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);
        public Queue<string> ConnectionOpenResponses { get; } = new();
        private int failFirstConnectionOpen;
        public bool FailFirstConnectionOpen { get => Volatile.Read(ref failFirstConnectionOpen) != 0; set => Volatile.Write(ref failFirstConnectionOpen, value ? 1 : 0); }
        public HttpClient CreateClient(string name) => new(new Handler(this), disposeHandler: true);
        private sealed class Handler(RecordingHttpFactory owner) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string bodyText = request.Content is null ? "{}" : await request.Content.ReadAsStringAsync(cancellationToken);
                owner.Requests.Add(new CapturedHttpRequest(request.Method, request.RequestUri, JsonDocument.Parse(bodyText)));
                owner.sequence.Add("http");
                if (request.RequestUri?.AbsolutePath == "/api/files.info")
                {
                    string id = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query)["file"]!;
                    Assert.Contains(id, owner.Files.Keys);
                    string info = JsonSerializer.Serialize(new { ok = true, file = new { name = $"report-{id[1..]}.pdf", mimetype = "application/pdf", url_private_download = $"https://files.slack.com/{id}" } });
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(info, Encoding.UTF8, "application/json") };
                }
                if (request.RequestUri?.Host == "files.slack.com")
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(owner.Files[request.RequestUri.AbsolutePath[1..]]) };
                if (request.RequestUri?.AbsolutePath == "/api/apps.connections.open" && owner.ConnectionOpenResponses.TryDequeue(out string? openResponse))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(openResponse, Encoding.UTF8, "application/json") };
                if (request.RequestUri?.AbsolutePath == "/api/apps.connections.open"
                    && Interlocked.Exchange(ref owner.failFirstConnectionOpen, 0) != 0)
                    throw new HttpRequestException("simulated Slack connection-open failure");
                string response = request.RequestUri?.AbsolutePath == "/api/apps.connections.open"
                    ? "{\"ok\":false,\"error\":\"temporarily_unavailable\"}"
                    : request.RequestUri?.AbsolutePath == "/api/users.info"
                    ? "{\"ok\":true,\"user\":{\"profile\":{\"display_name\":\"Owner\"}}}"
                    : "{\"ok\":true,\"ts\":\"123.4\"}";
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response, Encoding.UTF8, "application/json") };
            }
        }
    }

    private sealed record CapturedHttpRequest(HttpMethod Method, Uri? Uri, JsonDocument Body);
}
