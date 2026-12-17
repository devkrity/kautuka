using System.Globalization;

using Google.Protobuf;

using Kautuka.Protos;

using Microsoft.Data.Sqlite;

namespace Kautuka.ChannelHost.Hosting;

internal sealed partial class ChannelIngressStore
{
    // There is no end marker in a provider album. Defer its first lease until the
    // group goes quiet. The cursor and every accepted part commit together.
    private static readonly TimeSpan mediaGroupQuietPeriod = TimeSpan.FromMilliseconds(1500);
    private const int maxGroupedMedia = 10;

    private static bool IsReplayedPart(SqliteConnection connection, SqliteTransaction transaction,
        ChannelInboundEventMessage message, string? cursor, string? cursorScope)
    {
        if (!long.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out long next)) return false;
        using SqliteCommand read = connection.CreateCommand();
        read.Transaction = transaction;
        read.CommandText = "SELECT cursor_value FROM channel_provider_cursors WHERE provider_key=$provider AND attachment_id=$scope";
        read.Parameters.AddWithValue("$provider", message.ChannelType);
        read.Parameters.AddWithValue("$scope", cursorScope ?? message.RegistrationId);
        return long.TryParse(read.ExecuteScalar() as string, NumberStyles.None, CultureInfo.InvariantCulture, out long current)
            && next <= current;
    }

    private static bool StoreEvent(SqliteConnection connection, SqliteTransaction transaction, ChannelInboundEventMessage message,
        string? cursorScope, string? mediaGroupId, DateTimeOffset now)
    {
        // Length prefixes keep opaque provider identifiers unambiguous. The bot
        // cursor scope follows that bot across polls and credential rotation.
        string? partition = cursorScope is null && mediaGroupId is null ? null : string.Concat(
            new[] { message.ChannelType, cursorScope ?? message.RegistrationId, message.RegistrationId, message.OwnerUserId,
                message.ExternalUserId, message.ConversationId, message.ConversationThreadId }
                .Select(static value => string.Create(CultureInfo.InvariantCulture, $"{value.Length}:{value}")));
        string? readyAt = mediaGroupId is null ? null : now.Add(mediaGroupQuietPeriod).ToString("O");
        if (mediaGroupId is not null && TryAppendPart(connection, transaction, message, partition!, mediaGroupId, readyAt!))
            return true;

        using SqliteCommand insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT OR IGNORE INTO channel_ingress_outbox
              (event_id, provider_key, attachment_id, payload, created_at_utc, delivery_partition, media_group, ready_at_utc)
            VALUES($id,$provider,$attachment,$payload,$now,$partition,$group,$ready)
            """;
        insert.Parameters.AddWithValue("$id", message.EventId);
        insert.Parameters.AddWithValue("$provider", message.ChannelType);
        insert.Parameters.AddWithValue("$attachment", message.RegistrationId);
        insert.Parameters.AddWithValue("$payload", message.ToByteArray());
        insert.Parameters.AddWithValue("$now", now.ToString("O"));
        insert.Parameters.AddWithValue("$partition", (object?)partition ?? DBNull.Value);
        insert.Parameters.AddWithValue("$group", (object?)mediaGroupId ?? DBNull.Value);
        insert.Parameters.AddWithValue("$ready", (object?)readyAt ?? DBNull.Value);
        return insert.ExecuteNonQuery() == 1;
    }

    private static bool TryAppendPart(SqliteConnection connection, SqliteTransaction transaction,
        ChannelInboundEventMessage part, string partition, string group, string readyAt)
    {
        // Once a payload has been seen by Gateway, even an expired lease must
        // replay exactly those bytes. A later part then starts its own event.
        using SqliteCommand read = connection.CreateCommand();
        read.Transaction = transaction;
        read.CommandText = """
            SELECT payload FROM channel_ingress_outbox
            WHERE delivery_partition=$partition AND media_group=$group
              AND ready_at_utc IS NOT NULL AND delivery_lease_id IS NULL
            ORDER BY sequence DESC LIMIT 1
            """;
        read.Parameters.AddWithValue("$partition", partition);
        read.Parameters.AddWithValue("$group", group);
        if (read.ExecuteScalar() is not byte[] bytes) return false;

        ChannelInboundEventMessage album = ChannelInboundEventMessage.Parser.ParseFrom(bytes);
        if (album.InboundMedia.Count + part.InboundMedia.Count > maxGroupedMedia) return false;
        if (album.ReplySourceTransportMessageId.Length == 0)
            album.ReplySourceTransportMessageId = part.ReplySourceTransportMessageId;
        else if (part.ReplySourceTransportMessageId.Length > 0
            && album.ReplySourceTransportMessageId != part.ReplySourceTransportMessageId)
            return false;

        if (!string.IsNullOrWhiteSpace(part.Text)
            && !("\n" + album.Text + "\n").Contains("\n" + part.Text + "\n", StringComparison.Ordinal))
            album.Text = string.IsNullOrWhiteSpace(album.Text) ? part.Text : album.Text + "\n" + part.Text;
        album.InboundMedia.AddRange(part.InboundMedia);

        using SqliteCommand update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = """
            UPDATE channel_ingress_outbox SET payload=$payload, ready_at_utc=$ready
            WHERE event_id=$id AND delivery_lease_id IS NULL
            """;
        update.Parameters.AddWithValue("$payload", album.ToByteArray());
        update.Parameters.AddWithValue("$ready", readyAt);
        update.Parameters.AddWithValue("$id", album.EventId);
        return update.ExecuteNonQuery() == 1;
    }
}
