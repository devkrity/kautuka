using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

using Kautuka.ChannelContracts.Channels;
using Kautuka.ChannelContracts.Serialization;
using Kautuka.ChannelHost.Hosting;
using Kautuka.ChannelHost.Providers.Slack;
using Kautuka.ChannelHost.Providers.Telegram;
using Kautuka.Protos;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kautuka.ChannelHost.Tests;

public sealed partial class ChannelSemanticRenderingTests
{
    [Theory]
    [InlineData("telegram", "retry")]
    [InlineData("slack", "retry")]
    [InlineData("slack", "upload_failed")]
    [InlineData("telegram", "missing_receipt")]
    [InlineData("slack", "missing_receipt")]
    [InlineData("telegram", "ambiguous")]
    [InlineData("slack", "ambiguous")]
    public async Task NativeFileDeliveryRequiresPositiveReceiptAndRetriesOnlyKnownFailures(string provider, string scenario)
    {
        string root = Directory.CreateTempSubdirectory("channel-files-").FullName;
        try
        {
            IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Kautuka:ContainerStateRoot"] = root }).Build();
            ChannelHostDatabase database = new(configuration);
            database.EnsureReady();
            ChannelRuntimeCredentialStore credentials = new();
            ChannelAttachmentStore attachments = new(database, credentials);
            string conversation = provider == "slack" ? "D1" : "1234";
            _ = attachments.UpsertAttachment(new UpsertAttachmentRequest
            {
                AttachmentId = "attachment-1",
                ProviderKey = provider,
                ExpectedSchemaVersion = provider + "/v1",
                Settings =
                {
                    new AttachmentSettingValue { FieldKey = "owner_user_id", StringValue = "owner-1" },
                    new AttachmentSettingValue { FieldKey = "channel_device_id", StringValue = conversation },
                    new AttachmentSettingValue { FieldKey = "bot_user_id", StringValue = "U_BOT" },
                },
            });
            credentials.Replace("attachment-1", [new RuntimeCredentialValue { FieldKey = "bot_token", SecretValue = "bot-token" }]);
            if (provider == "slack") PairSlack(attachments, "attachment-1");
            else attachments.MarkProvisioned("attachment-1", "provisioned", "test");
            ChannelOutboundAssetStore outbound = new(database, configuration);
            byte[] bytes = "verified file"u8.ToArray();
            var metadata = new UploadOutboundAssetMetadata
            {
                Context = new ScopedRequestContext { ActorUserId = "owner-1", TenantId = "tenant-1" },
                AssetId = "asset-1",
                AttachmentId = "attachment-1",
                ConversationId = conversation,
                ConversationThreadId = "42",
                SafeFileName = "Monthly report-f89bdc6da376.docx",
                ContentType = "application/octet-stream",
                DeclaredSizeBytes = bytes.Length,
                Sha256Hex = Convert.ToHexString(SHA256.HashData(bytes)),
                IdempotencyKey = "file-1",
            };
            ChannelOutboundAssetUploadResult upload = await outbound.ReceiveAsync(metadata, SingleChunk(bytes), TestContext.Current.CancellationToken);
            Assert.Null(outbound.OpenAvailable(upload.UploadId, metadata.AttachmentId, conversation, "99"));
            using var handler = new FileProviderHandler(provider, scenario);
            using var factory = new SingleClientFactory(handler);
            using var ingress = new ChannelIngressStore(database);
            IChannelAdapter worker = provider == "telegram"
                ? new TelegramLongPollingWorker(attachments, ingress, outbound, factory, NullLogger<TelegramLongPollingWorker>.Instance)
                : new SlackSocketModeWorker(attachments, credentials, ingress, outbound, factory, NullLogger<SlackSocketModeWorker>.Instance);
            ChannelOutboundFileAction action = new(upload.UploadId, conversation, "42", metadata.SafeFileName,
                metadata.ContentType, bytes.Length, null, null, "f89bdc6da376");
            Assert.Equal(metadata.SafeFileName, (action with { ViewId = "111111111111" }).RecipientFileName());
            SendOutboundMessageRequest request = new()
            {
                ConversationId = conversation,
                ConversationThreadId = "42",
                Content = new OutboundContentEnvelope
                {
                    ActionType = "send_file",
                    PayloadJson = JsonSerializer.Serialize(action, ChannelContractsJsonContext.Default.ChannelOutboundFileAction),
                },
            };

            SendOutboundMessageResponse first = await worker.SendOutboundMessageAsync("attachment-1", request, TestContext.Current.CancellationToken);
            Assert.False(first.Accepted);
            if (scenario is "retry" or "upload_failed")
            {
                Assert.Equal(DeliveryStatus.RetryableFailure, first.DeliveryStatus);
                Assert.Equal(FileDeliveryFailure.NotSent, first.FileFailure);
                SendOutboundMessageResponse sent = await worker.SendOutboundMessageAsync("attachment-1", request, TestContext.Current.CancellationToken);
                Assert.True(sent.Accepted, sent.Detail);
                Assert.Equal(provider == "telegram" ? "778" : "F1", sent.TransportMessageId);
            }
            else
            {
                Assert.Equal(DeliveryStatus.Rejected, first.DeliveryStatus);
                Assert.Equal(FileDeliveryFailure.Unspecified, first.FileFailure);
            }
            Assert.True(handler.Transferred);
            Assert.Null(outbound.OpenAvailable(upload.UploadId, metadata.AttachmentId, conversation, "42"));
        }
        finally
        {
            ChannelHostSqliteTestCleanup.ReleaseAndDelete(root);
        }
    }

    private sealed class FileProviderHandler(string provider, string scenario) : HttpMessageHandler
    {
        public bool Transferred { get; private set; }
        private int publications;
        private int uploads;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("files.getUploadURLExternal", StringComparison.Ordinal))
            {
                Assert.Contains("Monthly%20report.docx", request.RequestUri.Query, StringComparison.Ordinal);
                return Ok("""{"ok":true,"upload_url":"https://files.slack.com/upload","file_id":"F1"}""");
            }
            string body = await request.Content!.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            Assert.Contains("Monthly report.docx", body, StringComparison.Ordinal);
            Assert.DoesNotContain("f89bdc6da376", body, StringComparison.Ordinal);
            if (provider == "telegram" || path == "/upload")
            {
                Assert.Contains("verified file", body, StringComparison.Ordinal);
                Transferred = true;
            }
            if (path == "/upload")
            {
                Assert.Null(request.Headers.Authorization);
                if (++uploads == 1 && scenario == "upload_failed") return new HttpResponseMessage(HttpStatusCode.BadGateway);
                return Ok("uploaded");
            }
            Assert.Contains(provider == "telegram" ? "message_thread_id" : "thread_ts", body, StringComparison.Ordinal);
            Assert.Contains("42", body, StringComparison.Ordinal);
            if (++publications == 1)
            {
                if (scenario == "retry") return Ok("""{"ok":false,"error_code":429,"error":"ratelimited"}""");
                if (scenario == "missing_receipt") return Ok("""{"ok":true,"result":{},"files":[{"id":"wrong"}]}""");
                if (scenario == "ambiguous") throw new HttpRequestException("Connection closed after provider dispatch.");
            }
            return Ok(provider == "telegram"
                ? """{"ok":true,"result":{"message_id":778}}"""
                : """{"ok":true,"files":[{"id":"F1"}]}""");
        }

        private static HttpResponseMessage Ok(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json) };
    }
}
