using Narad.Contracts;

namespace Kautuka.Gateway.Infrastructure.Configuration;

internal sealed record NaradTranscriptWindow(long Revision, long Covered, string? ActiveRootRunId,
    IReadOnlyList<NaradPersistedEvent> Events)
{
    // Oversize turns require normal paged authority replay, never a truncated answer.
    internal const int MaxEvents = 20000;
    internal const int MaxChars = 8 * 1024 * 1024;
}

internal sealed partial class SqliteAgentDefinitionStore
{
    public NaradTranscriptWindow ReadNaradTranscriptWindow(string storageLocatorKey, string sessionId,
        int limit, long? before, long? ifRevision)
    {
        if (!File.Exists(GetDatabasePath(storageLocatorKey))) return new(0, 0, null, []);
        using var connection = OpenNaradConnection(storageLocatorKey);
        using var transaction = connection.BeginTransaction(deferred: true);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$session", sessionId);
        command.CommandText = """
            SELECT COALESCE(MAX(session_sequence), 0) FROM narad_runtime_journal WHERE session_id = $session;
            """;
        long revision = (long)command.ExecuteScalar()!;
        if (revision == 0) return new(0, 0, null, []);

        // A messages.snapshot does not create reducer run/tool state. Resume from
        // BEFORE the oldest still open root (including a paused approval).
        command.CommandText = """
            WITH roots AS (
                SELECT root_run_id, MIN(session_sequence) AS first_seq
                FROM narad_runtime_journal
                WHERE session_id = $session AND run_id = root_run_id
                GROUP BY root_run_id
            )
            SELECT root_run_id, first_seq FROM roots
            WHERE (SELECT event_type FROM narad_runtime_journal j
                   WHERE j.root_run_id = roots.root_run_id AND j.run_id = roots.root_run_id
                   ORDER BY j.sequence DESC, j.event_id DESC LIMIT 1)
                   NOT IN ('run.finished', 'run.error', 'run.cancelled')
            ORDER BY first_seq;
            """;
        long covered = revision;
        string? active = null;
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                active = reader.GetString(0);
                covered = Math.Min(covered, reader.GetInt64(1) - 1);
            }
        }
        if (ifRevision == revision || covered == 0) return new(revision, covered, active, []);
        command.Parameters.AddWithValue("$covered", covered);
        if (active is not null)
        {
            // An interleaved older root cannot be resumed from a partial lifecycle.
            command.CommandText = """
                SELECT 1 FROM narad_runtime_journal tail
                WHERE tail.session_id = $session AND tail.session_sequence > $covered
                    AND EXISTS (SELECT 1 FROM narad_runtime_journal older
                                WHERE older.session_id = $session AND older.root_run_id = tail.root_run_id
                                  AND older.session_sequence <= $covered)
                LIMIT 1;
                """;
            if (command.ExecuteScalar() is not null) return new(revision, 0, active, []);
        }

        // Seek backwards by message starts. Include a lookahead for the older
        // cursor and expand to complete roots so pages cannot split a message,
        // its reasoning, or the final action list between two bubbles.
        command.Parameters.AddWithValue("$before", before ?? long.MaxValue);
        command.Parameters.AddWithValue("$limit", limit + 1);
        command.CommandText = """
            WITH starts AS MATERIALIZED (
                SELECT session_sequence, root_run_id
                FROM narad_runtime_journal
                WHERE session_id = $session AND session_sequence < $before AND session_sequence <= $covered
                  AND event_type IN ('message.user.recorded','message.text.started')
                ORDER BY session_sequence DESC LIMIT $limit
            )
            SELECT MIN(session_sequence), MAX(session_sequence),
                   (SELECT MIN(session_sequence) FROM narad_runtime_journal
                    WHERE session_id = $session AND root_run_id IN (SELECT root_run_id FROM starts)),
                   (SELECT MAX(session_sequence) FROM narad_runtime_journal
                    WHERE session_id = $session AND root_run_id IN (SELECT root_run_id FROM starts))
            FROM starts;
            """;
        long first;
        long last;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read() || reader.IsDBNull(0)) return new(revision, covered, active, []);
            first = reader.GetInt64(0);
            if (!reader.IsDBNull(2)) first = Math.Min(first, reader.GetInt64(2));
            last = Math.Min(covered, (before ?? long.MaxValue) - 1);
            if (!reader.IsDBNull(3)) last = Math.Max(last, Math.Min(covered, reader.GetInt64(3)));
        }
        command.Parameters.AddWithValue("$first", first);
        command.Parameters.AddWithValue("$last", last);
        command.CommandText = """
            SELECT event_id, protocol_version, event_type, session_id, session_sequence, root_run_id,
                   run_id, sequence, workflow_id, workflow_sequence, record_class, event_json, occurred_at
            FROM narad_runtime_journal
            WHERE session_id = $session AND session_sequence >= $first
              AND (event_type = 'message.redacted' OR (session_sequence <= $last AND event_type IN (
                'message.user.recorded','message.text.started','message.text.delta','message.text.completed',
                'reasoning.started','reasoning.delta','reasoning.completed','progress.recorded',
                'tool.call.started','tool.call.finished','interrupt.requested','interrupt.resolved',
                'run.finished','run.error','run.cancelled')))
            ORDER BY session_sequence;
            """;
        var events = new List<NaradPersistedEvent>();
        int chars = 0;
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var item = ReadNaradPersistedEvent(reader);
                chars += item.EventJson.Length;
                if (events.Count >= NaradTranscriptWindow.MaxEvents || chars > NaradTranscriptWindow.MaxChars)
                    throw new InvalidDataException("Transcript exceeds the compact history budget.");
                events.Add(item);
            }
        }
        return new(revision, covered, active, events);
    }
}
