using System.Buffers;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Sessions;

using Microsoft.Data.Sqlite;

namespace Kautuka.Gateway.Infrastructure.Agents;

/// <summary>
/// CRUD service for the maf_sessions SQLite table.
/// Stores serialized AgentSession blobs keyed by (sessionId).
/// </summary>
internal sealed class MafSessionStore(KautukaDatabase db)
{
    // ME.AI JSON type discriminators for approval content items that must be
    // stripped before an approval resume.  FunctionInvokingChatClient strips
    // these from its in-memory message list when processing an approval response,
    // but it does NOT mutate agentSession.History (a separate object owned by
    // ChatClientAgent). As a result, stale approval requests accumulate in the
    // saved session JSON and trigger a validation error on the next resume:
    //   "ToolApprovalRequestContent found with ... that have no matching ToolApprovalResponseContent."
    // Stripping them here, before deserialization, keeps the session clean.
    private static bool IsApprovalContent(JsonElement item)
        => item.ValueKind == JsonValueKind.Object
            && item.TryGetProperty("$type", out JsonElement type)
            && type.ValueKind == JsonValueKind.String
            && type.GetString() is "toolApprovalRequest" or "toolApprovalResponse";

    private static bool IsMessageContentArray(JsonProperty property)
        => property.Name is "contents" or "content" && property.Value.ValueKind == JsonValueKind.Array;

    internal static bool TryGetHistory(JsonElement saved, out JsonElement messages)
    {
        messages = default;
        return saved.ValueKind == JsonValueKind.Object
            && saved.TryGetProperty("stateBag", out JsonElement bag) && bag.ValueKind == JsonValueKind.Object
            && bag.TryGetProperty("InMemoryChatHistoryProvider", out JsonElement provider) && provider.ValueKind == JsonValueKind.Object
            && provider.TryGetProperty("messages", out messages) && messages.ValueKind == JsonValueKind.Array;
    }

    // Only startup upgrade scans old history. Online reads use the saved counters.
    internal static bool TryBackfillContext(SqliteConnection connection, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            return BackfillContext(connection, logger, cancellationToken);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            MafContextBackfillLog.BackfillUnavailable(logger, ex.GetType().Name);
            return false;
        }
    }

    private static bool BackfillContext(SqliteConnection connection, ILogger logger, CancellationToken cancellationToken)
    {
        using var next = connection.CreateCommand();
        next.CommandTimeout = 1;
        next.CommandText = """
            SELECT session_id FROM maf_sessions
            WHERE session_id > $after AND NOT EXISTS (
                SELECT 1 FROM maf_session_context WHERE maf_session_context.session_id = maf_sessions.session_id)
            ORDER BY session_id LIMIT 1
            """;
        var after = next.Parameters.AddWithValue("$after", string.Empty);

        using var read = connection.CreateCommand();
        read.CommandTimeout = 1;
        read.CommandText = "SELECT stateJson FROM maf_sessions WHERE session_id = $sid";
        var readId = read.Parameters.AddWithValue("$sid", string.Empty);

        using var write = connection.CreateCommand();
        write.CommandTimeout = 1;
        write.CommandText = """
            INSERT INTO maf_session_context (session_id, text_tokens, image_count, pdf_pages, prompt_tokens)
            SELECT session_id, $text, $images, $pages, $prompt FROM maf_sessions
            WHERE session_id = $sid AND stateJson = $snapshot
            ON CONFLICT(session_id) DO NOTHING
            """;
        var writeId = write.Parameters.AddWithValue("$sid", string.Empty);
        var original = write.Parameters.AddWithValue("$snapshot", string.Empty);
        var prompt = write.Parameters.AddWithValue("$prompt", DBNull.Value);
        BindSize(write, null);

        bool complete = true;
        while (!cancellationToken.IsCancellationRequested && next.ExecuteScalar() is string sessionId)
        {
            // Advance before touching the history so an unreadable row cannot stall later sessions.
            after.Value = readId.Value = writeId.Value = sessionId;
            try
            {
                object? stored = read.ExecuteScalar();
                if (stored is null) continue;
                if (stored is not string snapshot)
                    throw new InvalidDataException("Expected the saved session to contain JSON text.");

                SessionContextSize? size = null;
                long? promptTokens = null;
                try
                {
                    using var json = JsonDocument.Parse(snapshot);
                    size = MeasureSavedHistory(json.RootElement);
                    promptTokens = ReadPromptTokens(json.RootElement);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    MafContextBackfillLog.HistoryUnreadable(logger, sessionId, ex.GetType().Name);
                }

                original.Value = snapshot;
                prompt.Value = promptTokens is long value ? value : DBNull.Value;
                write.Parameters["$text"].Value = size is { } measured ? measured.TextTokens : DBNull.Value;
                write.Parameters["$images"].Value = size is { } images ? images.ImageCount : DBNull.Value;
                write.Parameters["$pages"].Value = size is { } pages ? pages.PdfPages : DBNull.Value;
                if (write.ExecuteNonQuery() == 0) complete = false;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                MafContextBackfillLog.HistoryUnreadable(logger, sessionId, ex.GetType().Name);
                complete = false;
            }
        }
        return complete && !cancellationToken.IsCancellationRequested;
    }

    private static long? ReadPromptTokens(JsonElement state)
        => state.ValueKind == JsonValueKind.Object && state.TryGetProperty("stateBag", out var bag)
            && bag.ValueKind == JsonValueKind.Object && bag.TryGetProperty(PromptTokensKey, out var value)
            && value.ValueKind == JsonValueKind.String
            && long.TryParse(value.GetString(), System.Globalization.CultureInfo.InvariantCulture, out long tokens) ? tokens : null;

    private static SessionContextSize? MeasureSavedHistory(JsonElement state)
        => TryGetHistory(state, out var history)
            ? SessionContextEstimator.Measure(history.Deserialize(KautukaJsonContext.Default.ChatMessageArray) ?? [])
            : null;

    internal const string PromptTokensKey = "KautukaPromptTokens";

    internal int? EstimateContextTokens(GatewaySession session, MemorySettings settings)
        => ReadContext(session, settings).EstimatedTokens;

    internal (int? EstimatedTokens, bool AutoSuspended) ReadContext(GatewaySession session, MemorySettings settings)
    {
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT context.text_tokens, context.image_count, context.pdf_pages, context.prompt_tokens, context.auto_suspended
            FROM maf_sessions AS session LEFT JOIN maf_session_context AS context USING (session_id)
            WHERE session.session_id = $sid
            """;
        cmd.Parameters.AddWithValue("$sid", session.Id);
        using var reader = cmd.ExecuteReader();
        int fallbackPrompt = SessionContextEstimator.EstimateTokens([], settings.InjectionTokenBudget);
        if (!reader.Read())
            return (fallbackPrompt + SessionContextEstimator.EstimateTextTokens(session.CompactSummary), false);
        bool suspended = !reader.IsDBNull(4) && reader.GetBoolean(4);
        if (reader.IsDBNull(0)) return (null, suspended);
        long prompt = reader.IsDBNull(3) ? fallbackPrompt : reader.GetInt64(3);
        return (new SessionContextSize(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2)).Estimate(settings, prompt), suspended);
    }

    internal async Task<bool> SuspendAutomaticCompactionAsync(string sessionId, CancellationToken ct)
    {
        using var connection = new SqliteConnection(db.ConnectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        using var cmd = connection.CreateCommand();
        cmd.CommandTimeout = 1;
        cmd.CommandText = """
            INSERT INTO maf_session_context (session_id, auto_suspended)
            SELECT session_id, 1 FROM maf_sessions WHERE session_id = $sid
            ON CONFLICT(session_id) DO UPDATE SET auto_suspended = 1
            """;
        cmd.Parameters.AddWithValue("$sid", sessionId);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    public async Task<JsonElement?> LoadAsync(string sessionId, CancellationToken ct)
    {
        using var connection = new SqliteConnection(db.ConnectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT stateJson FROM maf_sessions WHERE session_id = $sid";
        cmd.Parameters.AddWithValue("$sid", sessionId);
        object? result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        if (result is string json)
        {
            using var document = JsonDocument.Parse(json);
            return MafSessionJson.PrepareHistoryForReplay(document.RootElement).Clone();
        }

        return null;
    }

    /// <summary>
    /// Loads the saved session and strips any <c>toolApprovalRequest</c> /
    /// <c>toolApprovalResponse</c> content items before returning the JSON element.
    /// Call this instead of <see cref="LoadAsync"/> when resuming an approval
    /// response so that stale pending-approval entries from previous approval
    /// cycles do not trigger FunctionInvokingChatClient's validation error.
    /// </summary>
    public async Task<JsonElement?> LoadCleanedForApprovalResumeAsync(string sessionId, CancellationToken ct)
    {
        JsonElement? stored = await LoadAsync(sessionId, ct).ConfigureAwait(false);
        if (!stored.HasValue)
            return null;

        return StripApprovalContentItems(stored.Value);
    }

    /// <summary>
    /// Removes approval content items from chat history messages only
    /// (<c>stateBag.InMemoryChatHistoryProvider.messages</c>). MAF bypass/binding
    /// state-bag entries that serialize as <c>toolApprovalRequest</c> must survive
    /// save/resume so packed non-HITL siblings can execute on the next FICC turn.
    /// </summary>
    internal static JsonElement StripApprovalContentItems(JsonElement element)
    {
        if (!TryGetHistory(element, out JsonElement messages) || !messages.EnumerateArray().Any(HasApprovalContent))
        {
            return element;
        }

        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer);
        WriteSessionPreservingNonHistoryApprovals(writer, element);
        writer.Flush();
        using JsonDocument cleaned = JsonDocument.Parse(buffer.WrittenMemory);
        return cleaned.RootElement.Clone();
    }

    private static void WriteSessionPreservingNonHistoryApprovals(Utf8JsonWriter writer, JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            element.WriteTo(writer);
            return;
        }

        writer.WriteStartObject();
        foreach (JsonProperty property in element.EnumerateObject())
        {
            writer.WritePropertyName(property.Name);
            if (string.Equals(property.Name, "stateBag", StringComparison.Ordinal))
            {
                WriteStateBag(writer, property.Value);
            }
            else
            {
                property.Value.WriteTo(writer);
            }
        }

        writer.WriteEndObject();
    }

    private static void WriteStateBag(Utf8JsonWriter writer, JsonElement stateBag)
    {
        if (stateBag.ValueKind != JsonValueKind.Object)
        {
            stateBag.WriteTo(writer);
            return;
        }

        writer.WriteStartObject();
        foreach (JsonProperty property in stateBag.EnumerateObject())
        {
            writer.WritePropertyName(property.Name);
            if (string.Equals(property.Name, "InMemoryChatHistoryProvider", StringComparison.Ordinal))
            {
                WriteHistoryProvider(writer, property.Value);
            }
            else
            {
                property.Value.WriteTo(writer);
            }
        }

        writer.WriteEndObject();
    }

    private static void WriteHistoryProvider(Utf8JsonWriter writer, JsonElement historyProvider)
    {
        if (historyProvider.ValueKind != JsonValueKind.Object)
        {
            historyProvider.WriteTo(writer);
            return;
        }

        writer.WriteStartObject();
        foreach (JsonProperty property in historyProvider.EnumerateObject())
        {
            writer.WritePropertyName(property.Name);
            if (string.Equals(property.Name, "messages", StringComparison.Ordinal)
                && property.Value.ValueKind == JsonValueKind.Array)
            {
                writer.WriteStartArray();
                foreach (JsonElement message in property.Value.EnumerateArray())
                {
                    WriteHistoryMessage(writer, message);
                }

                writer.WriteEndArray();
            }
            else
            {
                property.Value.WriteTo(writer);
            }
        }

        writer.WriteEndObject();
    }

    private static bool HasApprovalContent(JsonElement message)
        => message.ValueKind == JsonValueKind.Object &&
            message.EnumerateObject().Any(static property =>
                IsMessageContentArray(property) && property.Value.EnumerateArray().Any(IsApprovalContent));

    private static void WriteHistoryMessage(Utf8JsonWriter writer, JsonElement message)
    {
        if (!HasApprovalContent(message))
        {
            message.WriteTo(writer);
            return;
        }

        // Once the typed approval items are removed, a pure approval message has no payload.
        if (!message.EnumerateObject().Where(IsMessageContentArray)
            .Any(static property => property.Value.EnumerateArray().Any(static item => !IsApprovalContent(item))))
        {
            return;
        }

        writer.WriteStartObject();
        foreach (JsonProperty property in message.EnumerateObject())
        {
            writer.WritePropertyName(property.Name);
            if (IsMessageContentArray(property))
            {
                WriteStrippedContentArray(writer, property.Value);
            }
            else
            {
                property.Value.WriteTo(writer);
            }
        }

        writer.WriteEndObject();
    }

    private static void WriteStrippedContentArray(Utf8JsonWriter writer, JsonElement contents)
    {
        writer.WriteStartArray();
        foreach (JsonElement item in contents.EnumerateArray())
        {
            if (IsApprovalContent(item))
            {
                continue;
            }

            item.WriteTo(writer);
        }

        writer.WriteEndArray();
    }

    public async Task SaveAsync(
        string sessionId,
        string entityId,
        string entityType,
        JsonElement state,
        CancellationToken ct,
        SessionContextSize? measured = null)
    {
        JsonElement approvalsCleaned = StripApprovalContentItems(state);
        JsonElement cleaned = MafSessionJson.PrepareHistoryForReplay(approvalsCleaned);
        if (!cleaned.Equals(approvalsCleaned)) measured = null;
        long? prompt = ReadPromptTokens(cleaned);
        if (measured is null)
        {
            try
            {
                measured = MeasureSavedHistory(cleaned);
            }
            catch (JsonException)
            {
                // Keep the estimate unknown for unreadable legacy history.
            }
        }

        using var connection = new SqliteConnection(db.ConnectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
#pragma warning disable CA2007 // Async transaction disposal needs no synchronization context.
        await using System.Data.Common.DbTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
#pragma warning restore CA2007
        using var cmd = connection.CreateCommand();
        cmd.Transaction = (SqliteTransaction)transaction;
        cmd.CommandText = """
            INSERT INTO maf_sessions (session_id, entityId, entityType, stateJson, updated_at)
            VALUES ($sid, $eid, $etype, $state, $now)
            ON CONFLICT(session_id) DO UPDATE SET
                entityId = excluded.entityId, entityType = excluded.entityType,
                stateJson = excluded.stateJson, updated_at = excluded.updated_at;
            INSERT INTO maf_session_context (session_id, text_tokens, image_count, pdf_pages, prompt_tokens)
            VALUES ($sid, $text, $images, $pages, $prompt)
            ON CONFLICT(session_id) DO UPDATE SET text_tokens = excluded.text_tokens, image_count = excluded.image_count,
                pdf_pages = excluded.pdf_pages, prompt_tokens = excluded.prompt_tokens;
            """;
        cmd.Parameters.AddWithValue("$sid", sessionId);
        cmd.Parameters.AddWithValue("$eid", entityId);
        cmd.Parameters.AddWithValue("$etype", entityType);
        cmd.Parameters.AddWithValue("$state", cleaned.GetRawText());
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$prompt", prompt is long value ? value : DBNull.Value);
        BindSize(cmd, measured);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task<bool> ReplaceHistoryAsync(string sessionId, JsonArray messages, SessionContextSize measured, CancellationToken ct)
    {
        using var connection = new SqliteConnection(db.ConnectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
#pragma warning disable CA2007 // Async transaction disposal needs no synchronization context.
        await using System.Data.Common.DbTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
#pragma warning restore CA2007
        using var cmd = connection.CreateCommand();
        cmd.Transaction = (SqliteTransaction)transaction;
        cmd.CommandText = """
            UPDATE maf_sessions SET stateJson = json_set(stateJson, '$.stateBag.InMemoryChatHistoryProvider.messages', json($messages)),
                                    updated_at = $now
            WHERE session_id = $sid;
            """;
        cmd.Parameters.AddWithValue("$messages", messages.ToJsonString());
        cmd.Parameters.AddWithValue("$sid", sessionId);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        if (await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) != 1) return false;
        cmd.CommandText = """
            INSERT INTO maf_session_context (session_id, text_tokens, image_count, pdf_pages)
            VALUES ($sid, $text, $images, $pages)
            ON CONFLICT(session_id) DO UPDATE SET text_tokens = excluded.text_tokens, image_count = excluded.image_count,
                pdf_pages = excluded.pdf_pages, auto_suspended = 0;
            """;
        BindSize(cmd, measured);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return true;
    }

    private static void BindSize(SqliteCommand command, SessionContextSize? measured)
    {
        command.Parameters.AddWithValue("$text", measured.HasValue ? measured.Value.TextTokens : DBNull.Value);
        command.Parameters.AddWithValue("$images", measured.HasValue ? measured.Value.ImageCount : DBNull.Value);
        command.Parameters.AddWithValue("$pages", measured.HasValue ? measured.Value.PdfPages : DBNull.Value);
    }

    public async Task DeleteAsync(string sessionId, CancellationToken ct)
    {
        using var connection = new SqliteConnection(db.ConnectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM maf_session_context WHERE session_id = $sid; DELETE FROM maf_sessions WHERE session_id = $sid";
        cmd.Parameters.AddWithValue("$sid", sessionId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteManyAsync(IReadOnlyCollection<string> sessionIds, CancellationToken ct)
    {
        if (sessionIds.Count == 0)
        {
            return;
        }

        using var connection = new SqliteConnection(db.ConnectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
#pragma warning disable CA2007 // await using DbTransaction — no SynchronizationContext in ASP.NET Core
        await using System.Data.Common.DbTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
#pragma warning restore CA2007

        foreach (string sessionId in sessionIds)
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = (SqliteTransaction)transaction;
            cmd.CommandText = "DELETE FROM maf_session_context WHERE session_id = $sid; DELETE FROM maf_sessions WHERE session_id = $sid";
            cmd.Parameters.AddWithValue("$sid", sessionId);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }
}

internal static partial class MafContextBackfillLog
{
    [LoggerMessage(EventId = 7016, Level = LogLevel.Warning, Message = "Context estimate unavailable for saved session {SessionId} during startup ({ErrorType}).")]
    internal static partial void HistoryUnreadable(ILogger logger, string sessionId, string errorType);

    [LoggerMessage(EventId = 7017, Level = LogLevel.Warning, Message = "Saved session context backfill could not finish during startup ({ErrorType}).")]
    internal static partial void BackfillUnavailable(ILogger logger, string errorType);
}
