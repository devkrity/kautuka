using Kautuka.ChannelHost.Hosting;
using Kautuka.Protos;

using Microsoft.Extensions.Configuration;

namespace Kautuka.ChannelHost.Tests;

public sealed class SlackPairingTests
{
    private const string attachmentId = "slack:owner:default";

    [Fact]
    public void PairingIsDurableAndOnlyFirstOwnerCanClaimTheCode()
    {
        WithStore((store, database) =>
        {
            string code = store.ManageSlackPairing(attachmentId, true).Code;
            Assert.Matches("^[0-9]{6}$", code);
            Assert.True(store.CompleteSlackPairing(attachmentId, "owner", "U1", "D1", code, "event-1"));
            Assert.False(store.CompleteSlackPairing(attachmentId, "owner", "U2", "D2", code, "event-2"));
            Assert.True(new ChannelAttachmentStore(database).ManageSlackPairing(attachmentId, false).Paired);
            Assert.True(store.IsConversationBound(attachmentId, "D1"));
            Assert.Equal("U1", Setting(store, "slack_owner_user_id"));
            Assert.Null(Setting(store, "slack_pairing_code_hash"));
            store.ManageSlackPairing(attachmentId, true);
            Assert.False(store.IsConversationBound(attachmentId, "D1"));
        });
    }

    [Fact]
    public void InvalidInputsDoNotSpendBudgetAndRetriesAreDeduplicated()
    {
        WithStore((store, _) =>
        {
            string code = store.ManageSlackPairing(attachmentId, true).Code;
            Assert.False(store.CompleteSlackPairing(attachmentId, "owner", "U1", "D1", "hello", "invalid-1"));
            Assert.False(store.CompleteSlackPairing(attachmentId, "owner", "U1", "C1", code, "invalid-2"));
            Assert.False(store.CompleteSlackPairing(attachmentId, "other-owner", "U1", "D1", code, "invalid-3"));
            Assert.Equal("0", Setting(store, "slack_pairing_failed_attempts"));
            string wrongCode = code == "000000" ? "000001" : "000000";
            for (int i = 0; i < 5; i++)
                Assert.False(store.CompleteSlackPairing(attachmentId, "owner", "U1", "D1", wrongCode, "same-event"));
            Assert.Equal("1", Setting(store, "slack_pairing_failed_attempts"));
            Assert.True(store.CompleteSlackPairing(attachmentId, "owner", "U1", "D1", code, "correct-event"));
        });
    }

    [Fact]
    public void FiveFailuresInvalidateCodeAndRestartResetsFailure()
    {
        WithStore((store, _) =>
        {
            string code = store.ManageSlackPairing(attachmentId, true).Code;
            string wrongCode = code == "000000" ? "000001" : "000000";
            for (int i = 0; i < 5; i++)
                Assert.False(store.CompleteSlackPairing(attachmentId, "owner", "U1", "D1", wrongCode, "event-" + i));
            Assert.False(store.CompleteSlackPairing(attachmentId, "owner", "U1", "D1", code, "correct-event"));
            Assert.Contains("Too many incorrect codes", store.ManageSlackPairing(attachmentId, false).FailureReason, StringComparison.Ordinal);
            string newCode = store.ManageSlackPairing(attachmentId, true).Code;
            Assert.Empty(store.ManageSlackPairing(attachmentId, false).FailureReason);
            Assert.True(store.CompleteSlackPairing(attachmentId, "owner", "U1", "D1", newCode, "new-event"));
        });
    }

    [Fact]
    public void ExpiredCodesAndInactiveAttachmentsCannotPair()
    {
        WithStore((store, _) =>
        {
            string code = store.ManageSlackPairing(attachmentId, true).Code;
            store.ApplySettingsPatch(attachmentId, new System.Text.Json.Nodes.JsonObject { ["slack_pairing_expires_at"] = DateTimeOffset.UtcNow.AddMinutes(-1).ToString("O") });
            Assert.False(store.CompleteSlackPairing(attachmentId, "owner", "U1", "D1", code, "expired"));
            store.DeactivateAttachment(attachmentId);
            Assert.False(store.ManageSlackPairing(attachmentId, true).Accepted);
            Assert.False(store.CompleteSlackPairing(attachmentId, "owner", "U1", "D1", code, "inactive"));
        });
    }

    [Fact]
    public void SettingsSavesCannotForgeOrOverwritePairing()
    {
        WithStore((store, _) =>
        {
            string code = store.ManageSlackPairing(attachmentId, true).Code;
            UpsertAttachmentRequest save = Request();
            save.Settings.Add(new AttachmentSettingValue { FieldKey = "slack_owner_user_id", StringValue = "attacker" });
            save.Settings.Add(new AttachmentSettingValue { FieldKey = "channel_device_id", StringValue = "wrong" });
            save.Settings.Add(new AttachmentSettingValue { FieldKey = "workspace_id", StringValue = "wrong" });
            store.UpsertAttachment(save);
            Assert.False(store.ManageSlackPairing(attachmentId, false).Paired);
            Assert.True(store.CompleteSlackPairing(attachmentId, "owner", "U1", "D1", code, "event"));
            store.UpsertAttachment(save);
            Assert.Equal("U1", Setting(store, "slack_owner_user_id"));
            Assert.Null(Setting(store, "channel_device_id"));
            Assert.Null(Setting(store, "workspace_id"));
        });
    }

    [Fact]
    public async Task ConcurrentClaimsHaveExactlyOneWinner()
    {
        string root = Path.Combine(Path.GetTempPath(), "kautuka-slack-pairing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var database = new ChannelHostDatabase(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Kautuka:ContainerStateRoot"] = root }).Build());
            database.EnsureReady();
            var store = new ChannelAttachmentStore(database);
            store.UpsertAttachment(Request());
            string code = store.ManageSlackPairing(attachmentId, true).Code;
            bool[] claims = await Task.WhenAll(Enumerable.Range(0, 20).Select(index => Task.Run(() => store.CompleteSlackPairing(attachmentId, "owner", "U" + index, "D" + index, code, "event-" + index), TestContext.Current.CancellationToken)));
            Assert.Single(claims, static claim => claim);
        }
        finally { ChannelHostSqliteTestCleanup.ReleaseAndDelete(root); }
    }

    private static void WithStore(Action<ChannelAttachmentStore, ChannelHostDatabase> test)
    {
        string root = Path.Combine(Path.GetTempPath(), "kautuka-slack-pairing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var database = new ChannelHostDatabase(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Kautuka:ContainerStateRoot"] = root }).Build());
            database.EnsureReady();
            var store = new ChannelAttachmentStore(database);
            store.UpsertAttachment(Request());
            test(store, database);
        }
        finally { ChannelHostSqliteTestCleanup.ReleaseAndDelete(root); }
    }

    private static string? Setting(ChannelAttachmentStore store, string key)
        => store.GetAttachment(attachmentId)!.Settings.FirstOrDefault(item => item.FieldKey == key) is { } setting ? string.IsNullOrEmpty(setting.StringValue) ? setting.NumberValue.ToString(System.Globalization.CultureInfo.InvariantCulture) : setting.StringValue : null;

    private static UpsertAttachmentRequest Request() => new()
    {
        AttachmentId = attachmentId,
        ProviderKey = "slack",
        ExpectedSchemaVersion = "slack/v1",
        Settings = { new AttachmentSettingValue { FieldKey = "owner_user_id", StringValue = "owner" } },
    };
}
