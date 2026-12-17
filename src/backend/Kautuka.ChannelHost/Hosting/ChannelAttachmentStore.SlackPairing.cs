using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

using Kautuka.Protos;

using Microsoft.Data.Sqlite;

namespace Kautuka.ChannelHost.Hosting;

internal sealed partial class ChannelAttachmentStore
{
    public ManageAttachmentPairingResponse ManageSlackPairing(string attachmentId, bool start)
    {
        lock (sync)
        {
            EnsureLoadedLocked();
            if (!attachments.TryGetValue(attachmentId, out ChannelAttachmentState? state)
                || state.ProviderKey != "slack" || state.Status != AttachmentStatus.Active)
                return new ManageAttachmentPairingResponse();
            if (!start)
                return new ManageAttachmentPairingResponse
                {
                    Accepted = true,
                    Paired = !string.IsNullOrWhiteSpace(ReadString(state.Settings, "slack_owner_user_id"))
                        && ReadString(state.Settings, "slack_dm_channel_id").StartsWith('D'),
                    FailureReason = ReadString(state.Settings, "slack_pairing_failure_reason"),
                };
            string code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
            JsonObject settings = CloneJsonObject(state.Settings);
            settings["slack_pairing_code_hash"] = HashSlackPairingCode(attachmentId, state.OwnerUserId, code);
            settings["slack_pairing_expires_at"] = DateTimeOffset.UtcNow.AddMinutes(5).ToString("O", CultureInfo.InvariantCulture);
            settings["slack_pairing_failed_attempts"] = 0;
            foreach (string key in new[] { "slack_pairing_failure_reason", "slack_owner_user_id", "slack_dm_channel_id", "channel_device_id", "slack_pairing_seen_events" })
                settings.Remove(key);
            SaveSlackPairingLocked(state, settings, replaceConversationGrant: true);
            return new ManageAttachmentPairingResponse { Accepted = true, Code = code };
        }
    }

    public bool IsCompletedSlackPairingEvent(string attachmentId, string eventId)
    {
        if (string.IsNullOrEmpty(eventId)) return false;
        lock (sync)
        {
            EnsureLoadedLocked();
            return attachments.TryGetValue(attachmentId, out ChannelAttachmentState? state)
                && state.Settings["slack_pairing_completed_events"] is JsonArray events
                && events.Any(item => item?.GetValue<string>() == eventId);
        }
    }

    // Called only after Slack's authenticated Socket Mode payload has passed its provider filters.
    // Keep validation and persistence under one lock: retries and competing owners cannot race.
    public bool CompleteSlackPairing(string attachmentId, string ownerUserId, string externalUserId, string conversationId, string code, string eventId)
    {
        if (string.IsNullOrWhiteSpace(externalUserId) || code.Length != 6
            || !code.All(char.IsAsciiDigit) || !conversationId.StartsWith('D')) return false;
        lock (sync)
        {
            EnsureLoadedLocked();
            if (!attachments.TryGetValue(attachmentId, out ChannelAttachmentState? state)
                || state.ProviderKey != "slack" || state.Status != AttachmentStatus.Active
                || !string.Equals(state.OwnerUserId, ownerUserId, StringComparison.Ordinal)
                || !string.IsNullOrWhiteSpace(ReadString(state.Settings, "slack_owner_user_id"))) return false;
            string savedHash = ReadString(state.Settings, "slack_pairing_code_hash");
            if (string.IsNullOrWhiteSpace(savedHash)
                || !DateTimeOffset.TryParse(ReadString(state.Settings, "slack_pairing_expires_at"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset expiry)
                || expiry <= DateTimeOffset.UtcNow) return false;
            JsonObject settings = CloneJsonObject(state.Settings);
            JsonArray seen = settings["slack_pairing_seen_events"] as JsonArray ?? [];
            if (!string.IsNullOrEmpty(eventId) && seen.Any(item => item?.GetValue<string>() == eventId)) return false;
            if (!string.IsNullOrEmpty(eventId)) seen.Add((JsonNode?)JsonValue.Create(eventId));
            settings["slack_pairing_seen_events"] = seen;
            bool matches = CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(savedHash),
                Encoding.UTF8.GetBytes(HashSlackPairingCode(attachmentId, ownerUserId, code)));
            if (!matches)
            {
                int failures = int.TryParse(settings["slack_pairing_failed_attempts"]?.ToString(), out int count) ? count + 1 : 1;
                settings["slack_pairing_failed_attempts"] = failures;
                if (failures >= 5)
                {
                    settings.Remove("slack_pairing_code_hash");
                    settings["slack_pairing_failure_reason"] = "Too many incorrect codes. Generate a new pairing code to try again.";
                }
                SaveSlackPairingLocked(state, settings);
                return false;
            }
            JsonArray completedEvents = settings["slack_pairing_completed_events"] as JsonArray ?? [];
            if (!string.IsNullOrEmpty(eventId)) completedEvents.Add((JsonNode?)JsonValue.Create(eventId));
            while (completedEvents.Count > 20) completedEvents.RemoveAt(0);
            settings["slack_pairing_completed_events"] = completedEvents;
            settings["slack_owner_user_id"] = externalUserId;
            settings["slack_dm_channel_id"] = conversationId;
            foreach (string key in new[] { "channel_device_id", "slack_pairing_code_hash", "slack_pairing_expires_at", "slack_pairing_failed_attempts", "slack_pairing_seen_events", "slack_pairing_failure_reason" })
                settings.Remove(key);
            SaveSlackPairingLocked(state, settings, replaceConversationGrant: true);
            return true;
        }
    }

    private void SaveSlackPairingLocked(ChannelAttachmentState state, JsonObject settings, bool replaceConversationGrant = false)
    {
        ChannelAttachmentState updated = state with { Settings = settings, UpdatedAtUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture) };
        EnsureSchema();
        using SqliteConnection connection = database.OpenConnection();
        using SqliteTransaction transaction = connection.BeginTransaction();
        PersistAttachmentLocked(updated, connection, transaction);
        if (replaceConversationGrant)
        {
            using SqliteCommand revoke = connection.CreateCommand();
            revoke.Transaction = transaction;
            revoke.CommandText = "DELETE FROM channel_attachment_conversations WHERE attachment_id=$attachment";
            revoke.Parameters.AddWithValue("$attachment", state.AttachmentId);
            revoke.ExecuteNonQuery();
            string conversation = ReadString(settings, "slack_dm_channel_id");
            if (!string.IsNullOrEmpty(conversation))
            {
                ValidateConfiguredConversationValue(conversation);
                using SqliteCommand bind = connection.CreateCommand();
                bind.Transaction = transaction;
                bind.CommandText = "INSERT INTO channel_attachment_conversations(attachment_id,conversation_id,binding_source,observed_at_utc) VALUES($attachment,$conversation,'verified_pairing',$now)";
                bind.Parameters.AddWithValue("$attachment", state.AttachmentId);
                bind.Parameters.AddWithValue("$conversation", conversation);
                bind.Parameters.AddWithValue("$now", updated.UpdatedAtUtc);
                bind.ExecuteNonQuery();
            }
        }
        transaction.Commit();
        attachments[state.AttachmentId] = updated;
    }

    private static string HashSlackPairingCode(string attachmentId, string ownerUserId, string code)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{attachmentId}\0{ownerUserId}\0{code}")));
}
