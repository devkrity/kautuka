using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

using Grpc.Core;

using Kautuka.ChannelContracts.Channels;
using Kautuka.ChannelContracts.Serialization;
using Kautuka.Gateway.Domain.Assets;
using Kautuka.Gateway.Domain.Channels;
using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Infrastructure.Channels;
using Kautuka.Protos;

using Microsoft.Extensions.Logging.Abstractions;

namespace Kautuka.IntegrationTests;

public sealed partial class ChannelIngressServiceHardeningTests
{
    [Theory]
    [InlineData(true, "user-1", true)]
    [InlineData(false, "user-1", false)]
    [InlineData(true, "user-2", false)]
    public async Task UploadedFilesRequireOwnerRequestAndMatchingOwnership(bool ownerRequested, string assetOwner, bool expected)
    {
        using var fixture = new ChannelIngressFixture(useDurableOutbox: true);
        fixture.SeedRegistration(new JsonObject { ["channel_device_id"] = "chat-1" });
        GatewaySession session = fixture.SessionStore.CreateSession("agent", "agent-1", "user-1");
        using var stream = new MemoryStream("file"u8.ToArray());
        var file = await fixture.AssetStore.CreateUploadAsync(session.Id, assetOwner,
            new AssetUploadCommand("Example.xlsx", "application/octet-stream", stream.Length, "userUpload", "download", stream),
            TestContext.Current.CancellationToken);
        var outbox = fixture.ReopenOutbox();
        var registration = fixture.State.ChannelRegistrations[fixture.RegistrationId];
        fixture.ChannelHostGrpc.UploadScenario = "sent";
        bool queued = await ChannelFileDelivery.QueueAsync(outbox, fixture.State, fixture.AssetStore,
            new ChannelOutboundAssetUploadService(fixture.AssetStore, fixture.ChannelHostGrpc), registration,
            session.Id, file.Id, "chat-1", null, null, null, TestContext.Current.CancellationToken, ownerRequested);
        Assert.Equal(expected, queued);
        Assert.Equal(expected ? 1 : 0, fixture.ChannelHostGrpc.Uploads.Count);
    }

    [Theory]
    [InlineData("linked")]
    [InlineData("sent")]
    [InlineData("transient")]
    [InlineData("denied")]
    [InlineData("wrong-owner")]
    [InlineData("missing")]
    public async Task ProjectedViewDeliversOneCanonicalFilePerMirrorOrReportsFailure(string scenario)
    {
        using var fixture = new ChannelIngressFixture(useDurableOutbox: true);
        fixture.SeedRegistration(new JsonObject { ["channel_device_id"] = "chat-1" });
        fixture.State.ChannelRegistrations["telegram:user-1:default"] = fixture.State.ChannelRegistrations[fixture.RegistrationId]
            with
        { Id = "telegram:user-1:default" };
        fixture.State.ChannelIdentityLinks["telegram:user-1:default:user:tg-user-1"] = new GatewayChannelIdentityLink(
            "telegram:user-1:default:user:tg-user-1", "telegram:user-1:default", "user-1", "tg-user-1", "created");
        fixture.State.ChannelRegistrations["slack:user-1:default"] = new GatewayChannelRegistration(
            "slack:user-1:default", "slack", "user-1", "bot", true,
            new JsonObject { ["slack_dm_channel_id"] = "D1", ["slack_owner_user_id"] = "U1" }, "created", "updated");
        GatewaySession session = fixture.SessionStore.CreateSession("agent", "agent-1", "user-1");
        const string name = "Workshop update-6a3038178589.docx";
        byte[] bytes = "same canonical bytes"u8.ToArray();
        using var stream = new MemoryStream(bytes);
        string assetOwner = scenario == "wrong-owner" ? "user-2" : "user-1";
        fixture.State.Agents["agent-1"] = new GatewayAgent("agent-1", "Main", "model-1", "system", "disabled", [], [], [], [], "user-1", "1");
        var path = Path.Combine(Path.GetDirectoryName(fixture.SqlitePath)!, name);
        if (scenario == "linked") await File.WriteAllBytesAsync(path, bytes, TestContext.Current.CancellationToken);
        GatewayConversationAsset file = scenario == "linked"
            ? await fixture.AssetStore.SendWorkingFileAsync(session.Id, "agent-1", assetOwner, name, TestContext.Current.CancellationToken)
            : await fixture.AssetStore.CreateUploadAsync(session.Id, assetOwner,
            new AssetUploadCommand(name, "application/octet-stream", bytes.Length, "agentOutput", "download", stream),
            TestContext.Current.CancellationToken);
        if (scenario == "missing")
        {
            StoredConversationAsset stored = Assert.Single(fixture.AssetStore.GetAssetsByIds(session.Id, [file.Id], assetOwner));
            File.Delete(Path.Combine(Path.GetDirectoryName(fixture.SqlitePath)!, stored.StoragePath));
        }

        var block = new { type = "file", role = "primary", name, path = scenario == "linked" ? null : "view-files/f89bdc6da376/" + name, assetId = file.Id };
        var body = JsonSerializer.SerializeToElement(new
        {
            userId = "user-1",
            agentId = "agent-1",
            model = new { viewId = "6a3038178589", title = "Workshop update.docx", blocks = new[] { block, block } },
        });
        NaradPersistedEvent opened = NaradStreamObservation.CreateSynthetic("evt", NaradEventTypes.ViewOpened, session.Id, "run", "run", body);
        SqliteChannelOutboxStore outbox = fixture.ReopenOutbox();
        fixture.ChannelHostGrpc.UploadScenario = scenario;
        ChannelRuntimeEventProjector OpenProjector() => new(fixture.ReopenOutbox(), fixture.AttachmentRegistry,
            fixture.ConversationMapStore, fixture.State, fixture.SessionStore, fixture.AssetStore,
            new ChannelOutboundAssetUploadService(fixture.AssetStore, fixture.ChannelHostGrpc));
        var projector = OpenProjector();
        await projector.ProjectAsync(opened, TestContext.Current.CancellationToken);
        await projector.ProjectAsync(opened, TestContext.Current.CancellationToken);
        Assert.Equal(file.Id, Assert.Single(fixture.AssetStore.ListSessionAssets(session.Id, assetOwner)).Id);
        var queued = outbox.LeasePending("test", 10, TimeSpan.FromMinutes(1), DateTimeOffset.UtcNow.AddSeconds(1));
        Assert.Equal(2, queued.Count);
        Assert.Equal(2, queued.Select(item => item.RegistrationId).Distinct().Count());
        if (scenario == "linked")
        {
            Assert.Empty(fixture.ChannelHostGrpc.Uploads);
            byte[] changed = "updated after projection"u8.ToArray();
            await File.WriteAllBytesAsync(path, changed, TestContext.Current.CancellationToken);
            using var worker = new ChannelHostOutboxWorker(fixture.ChannelHostGrpc, outbox, fixture.AttachmentRegistry,
                fixture.State, NullLogger<ChannelHostOutboxWorker>.Instance,
                fileTransfer: new ChannelOutboundAssetUploadService(fixture.AssetStore, fixture.ChannelHostGrpc));
            foreach (var entry in queued)
            {
                var registration = fixture.State.ChannelRegistrations[entry.RegistrationId];
                var request = new SendOutboundMessageRequest
                {
                    AttachmentId = entry.RegistrationId,
                    Context = new ScopedRequestContext { ActorUserId = assetOwner },
                    ConversationId = entry.ChannelType == "telegram" ? "chat-1" : "D1",
                    Content = new OutboundContentEnvelope { ActionType = entry.ActionType, PayloadJson = entry.PayloadJson },
                };
                Assert.True(Kautuka.ChannelHost.Grpc.ChannelHostGrpcService.RequestsSessionFile(request));
                var reply = await worker.DeliverRuntimeEventAsync(entry, registration, request, TestContext.Current.CancellationToken);
                Assert.True(reply.Accepted);
                Assert.False(Kautuka.ChannelHost.Grpc.ChannelHostGrpcService.RequestsSessionFile(request));
                Assert.Equal(changed.Length, JsonSerializer.Deserialize(request.Content.PayloadJson,
                    ChannelContractsJsonContext.Default.ChannelOutboundFileAction)!.DeclaredSizeBytes);
            }
            Assert.Equal(2, fixture.ChannelHostGrpc.Uploads.Count);
            Assert.All(fixture.ChannelHostGrpc.Uploads, upload =>
                Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(changed)), upload.Sha256Hex));
            return;
        }
        if (scenario is "sent" or "transient")
        {
            Assert.Equal(scenario == "transient" ? 3 : 2, fixture.ChannelHostGrpc.Uploads.Count);
            Assert.All(queued, entry =>
            {
                Assert.Equal("send_file", entry.ActionType);
                var action = JsonSerializer.Deserialize(entry.PayloadJson, ChannelContractsJsonContext.Default.ChannelOutboundFileAction)!;
                Assert.Equal("Workshop update.docx", action.RecipientFileName());
                Assert.Equal(file.FileName, action.SafeFileName);
                Assert.Equal(entry.ChannelType == "telegram" ? "chat-1" : "D1", action.ConversationId);
                Assert.Equal(file.ContentType, action.ContentType);
                Assert.Equal(file.SizeBytes, action.DeclaredSizeBytes);
                Assert.Contains(fixture.ChannelHostGrpc.Uploads, staged => staged.AssetId == file.Id &&
                    staged.AttachmentId == entry.RegistrationId && staged.Context.ActorUserId == assetOwner &&
                    staged.ConversationId == action.ConversationId && staged.SafeFileName == action.SafeFileName);
            });
            if (scenario == "sent")
            {
                // The provider consumed its lease. A restarted projector must not
                // request a new one or issue a misleading retry for this receipt.
                foreach (var entry in queued)
                    outbox.Acknowledge(entry.Id, "test", entry.LeaseId!, true, null, DateTimeOffset.UtcNow);
                fixture.ChannelHostGrpc.UploadScenario = "consumed";
                await OpenProjector().ProjectAsync(opened, TestContext.Current.CancellationToken);
                Assert.Empty(outbox.LeasePending("restart", 10, TimeSpan.FromMinutes(1), DateTimeOffset.UtcNow.AddSeconds(1)));
                Assert.Equal(2, fixture.ChannelHostGrpc.Uploads.Count);
            }
        }
        else
        {
            Assert.Equal(scenario == "denied" ? 2 : 0, fixture.ChannelHostGrpc.Uploads.Count);
            if (scenario is "denied" or "missing")
            {
                Assert.All(queued, entry => Assert.Equal("send_semantic_message", entry.ActionType));
                if (scenario == "denied")
                {
                    var failed = Assert.Single(queued, item => item.ChannelType == "telegram");
                    var keyboard = JsonSerializer.Deserialize(failed.PayloadJson, ChannelContractsJsonContext.Default.ChannelSemanticMessageAction)!;
                    var button = Assert.Single(keyboard.Document.Blocks[1].Actions!);
                    Assert.Equal("Retry delivery", button.Label);
                    Assert.DoesNotContain(file.Id, button.CallbackToken, StringComparison.Ordinal);
                    fixture.ChannelHostGrpc.UploadScenario = "sent";
                    ChannelInboundEvent Click(string id, string chat) => new(id, "telegram", failed.RegistrationId, "user-1",
                        "tg-user-1", chat, null, "callback", null, button.CallbackToken, "ack", null, JsonSerializer.SerializeToElement(new { }));
                    _ = await fixture.Ingress.ProcessInboundEventAsync(Click("foreign", "other"), TestContext.Current.CancellationToken);
                    Assert.Equal(2, fixture.ChannelHostGrpc.Uploads.Count);
                    ChannelIngressResult result = await fixture.Ingress.ProcessInboundEventAsync(Click("once", "chat-1"), TestContext.Current.CancellationToken);
                    Assert.Equal("file_retry_queued", result.Status);
                    _ = await fixture.Ingress.ProcessInboundEventAsync(Click("twice", "chat-1"), TestContext.Current.CancellationToken);
                    Assert.Equal(3, fixture.ChannelHostGrpc.Uploads.Count);
                    Assert.Equal(file.Id, fixture.ChannelHostGrpc.Uploads[2].AssetId);
                    Assert.NotEqual(fixture.ChannelHostGrpc.Uploads[0].IdempotencyKey, fixture.ChannelHostGrpc.Uploads[2].IdempotencyKey);
                    var retries = outbox.LeasePending("retry", 12, TimeSpan.FromMinutes(1), DateTimeOffset.UtcNow.AddSeconds(1));
                    Assert.Equal(failed.RegistrationId, Assert.Single(retries, item => item.ActionType == "send_file").RegistrationId);
                }
                return;
            }

            Assert.All(queued, entry =>
            {
                Assert.Equal("send_text", entry.ActionType);
                Assert.Equal(ChannelFileDelivery.FailureNotice, JsonSerializer.Deserialize(entry.PayloadJson,
                    ChannelContractsJsonContext.Default.ChannelTextMessageAction)!.Text);
                Assert.DoesNotContain(name, entry.PayloadJson, StringComparison.Ordinal);
            });
        }
    }

    [Theory]
    [InlineData(FileDeliveryFailure.Unspecified, DeliveryStatus.Rejected, 0, "send_text")]
    [InlineData(FileDeliveryFailure.Unsupported, DeliveryStatus.Rejected, 0, "send_text")]
    [InlineData(FileDeliveryFailure.NotSent, DeliveryStatus.Rejected, 0, "send_semantic_message")]
    [InlineData(FileDeliveryFailure.NotSent, DeliveryStatus.RetryableFailure, 0, null)]
    [InlineData(FileDeliveryFailure.NotSent, DeliveryStatus.RetryableFailure, 9, "send_semantic_message")]
    public async Task FileDeliveryFailuresOnlyOfferAButtonForDefiniteTerminalNonPublication(
        FileDeliveryFailure failure, DeliveryStatus status, int attempts, string? notification)
    {
        using var fixture = new ChannelIngressFixture();
        fixture.SeedRegistration(new JsonObject { ["channel_device_id"] = "chat-1" });
        fixture.ChannelHostGrpc.FileReply = new SendOutboundMessageResponse
        {
            Accepted = false,
            DeliveryStatus = status,
            FileFailure = failure,
            Detail = "private-provider-error",
        };
        var action = new ChannelOutboundFileAction("upload", "chat-1", null, "report.pdf", "application/pdf",
            42, null, null, SessionId: "session", AssetId: "asset");
        var entry = fixture.OutboxStore.Enqueue("telegram", fixture.RegistrationId, "send_file",
            JsonSerializer.Serialize(action, ChannelContractsJsonContext.Default.ChannelOutboundFileAction), ownerUserId: "user-1");
        var outbox = new SingleEntryChannelOutboxStore(entry with { AttemptCount = attempts });
        using var worker = new ChannelHostOutboxWorker(fixture.ChannelHostGrpc, outbox, fixture.AttachmentRegistry,
            fixture.State, NullLogger<ChannelHostOutboxWorker>.Instance);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await worker.StartAsync(cancellationToken);
        try
        {
            var ack = await outbox.Acknowledged.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
            Assert.Equal("private-provider-error", ack.Error);
            if (notification is null)
            {
                Assert.NotNull(ack.RetryAtUtc);
                Assert.Empty(outbox.Notifications);
            }
            else
            {
                var notice = Assert.Single(outbox.Notifications);
                Assert.Equal(notification, notice.Action);
                Assert.DoesNotContain("private-provider-error", notice.Payload, StringComparison.Ordinal);
                Assert.Equal(failure == FileDeliveryFailure.NotSent, notice.Payload.Contains("Retry delivery", StringComparison.Ordinal));
                Assert.Equal(failure == FileDeliveryFailure.Unsupported, notice.Payload.Contains("cannot deliver files", StringComparison.Ordinal));
            }
        }
        finally { await worker.StopAsync(cancellationToken); }
    }

    private sealed partial class FakeChannelHostGrpcService
    {
        public SendOutboundMessageResponse? FileReply { get; set; }
        public string? UploadScenario { get; set; }
        public List<UploadOutboundAssetMetadata> Uploads { get; } = [];

        public async ValueTask<UploadOutboundAssetResponse> UploadOutboundAssetAsync(
            UploadOutboundAssetMetadata metadata, Stream content, CancellationToken cancellationToken = default)
        {
            Assert.Equal(metadata.Sha256Hex, Convert.ToHexStringLower(await SHA256.HashDataAsync(content, cancellationToken)));
            Uploads.Add(metadata);
            if (UploadScenario == "consumed")
                throw new RpcException(new Status(StatusCode.InvalidArgument, "outbound_asset_upload_in_progress"));
            if (Uploads.Count == 1 && UploadScenario == "transient")
                throw new RpcException(new Status(StatusCode.Unavailable, "transient"));
            return new UploadOutboundAssetResponse { Accepted = UploadScenario != "denied", UploadId = metadata.IdempotencyKey, ReceivedSizeBytes = metadata.DeclaredSizeBytes };
        }
    }
}
