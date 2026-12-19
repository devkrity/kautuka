using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Stores;
using Kautuka.Gateway.RuntimePlane.Projection;

using Narad.Contracts;

namespace Kautuka.Gateway.Endpoints.Runtime;

internal static class NaradTranscriptEndpoint
{
    internal static IResult Read(string sessionId, string agentId, int? limit, long? beforeSessionSequence,
        long? revision, long? ifRevision, IGatewayAuthGuard auth, IGatewayCatalogStore catalog,
        IGatewaySessionStore sessions, IAgentDefinitionStore definitionStore, HttpContext context)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        if (!auth.TryAuthorize(context, out GatewayUser? user) || user is null) return Results.Unauthorized();
        GatewayAgent? agent = NaradSessionMappings.ResolveAgent(catalog, user, agentId);
        if (agent is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (NaradSessionMappings.ValidateSessionAccess(sessionId, agent, user, sessions, out _) is { } failure)
            return failure;
        if (limit is < 1 or > 100 || beforeSessionSequence is <= 0 || revision is < 0 || ifRevision is < 0
            || beforeSessionSequence.HasValue != revision.HasValue || (revision.HasValue && ifRevision.HasValue))
            return Results.BadRequest();

        string locator = definitionStore.GetStorageLocatorKey(agent.Id);
        int count = limit ?? 40;
        while (true)
        {
            IResult result = ReadPage(sessionId, locator, count, beforeSessionSequence, revision, ifRevision, definitionStore);
            if (count == 1 || result is not IStatusCodeHttpResult { StatusCode: StatusCodes.Status413PayloadTooLarge })
                return result;
            // Rebuild the entire smaller page, including lookahead, redactions and cursor.
            count = Math.Max(1, count / 4);
        }
    }

    private static IResult ReadPage(string sessionId, string locator, int count, long? beforeSessionSequence,
        long? revision, long? ifRevision, IAgentDefinitionStore definitionStore)
    {
        try
        {
            var window = definitionStore.ReadNaradTranscriptWindow(locator, sessionId, count, beforeSessionSequence, ifRevision);
            if (revision.HasValue && revision.Value != window.Revision) return Results.Conflict();
            if (beforeSessionSequence > window.Covered) return Results.BadRequest();
            var body = new JsonObject
            {
                ["revision"] = window.Revision,
                ["activeRootRunId"] = window.ActiveRootRunId,
            };
            if (ifRevision == window.Revision)
            {
                body["unchanged"] = true;
            }
            else
            {
                var snapshot = NaradMessagesSnapshotBuilder.Build(sessionId, window.Events, DateTimeOffset.UtcNow);
                var all = snapshot["messages"]!.AsArray();
                var page = all.Where(row => row!["sessionSequence"]!.GetValue<long>() < (beforeSessionSequence ?? long.MaxValue))
                    .TakeLast(count + 1).ToList();
                bool more = page.Count > count;
                if (more) page.RemoveAt(0);
                if (page.Any(row => !row!["completed"]!.GetValue<bool>()))
                    return Results.UnprocessableEntity();
                long? next = more ? page[0]!["sessionSequence"]!.GetValue<long>() : null;
                body["details"] = BuildDetails(window.Events, all, page);
                snapshot["messages"] = new JsonArray([.. page.Select(static row => row!.DeepClone())]);
                snapshot["coversThroughSessionSequence"] = window.Covered;
                snapshot["snapshotId"] = $"messages:{sessionId}:{window.Revision}:{beforeSessionSequence}:{count}";
                body["snapshot"] = snapshot;
                body["nextBeforeSessionSequence"] = next;
            }

            // Never deliver a page made stale by a concurrent privacy change.
            if (definitionStore.ReadNaradSessionProjectionRevision(locator, sessionId) != window.Revision)
                return Results.Conflict();
            // A desktop-size response can exceed the SDK frame limit on a phone.
            // Refuse explicitly rather than truncating an answer or its cursor.
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(body, KautukaJsonContext.Default.JsonObject);
            return json.Length > 1024 * 1024
                ? Results.StatusCode(StatusCodes.Status413PayloadTooLarge)
                : Results.Bytes(json, "application/json");
        }
        catch (InvalidDataException)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }
        catch (Exception error) when (error is NaradProjectionException or JsonException or NotSupportedException)
        {
            return Results.UnprocessableEntity();
        }
    }

    private static JsonArray BuildDetails(IReadOnlyList<NaradPersistedEvent> events, JsonArray all, List<JsonNode?> page)
    {
        var last = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in all)
            if (row!["rootRunId"]?.GetValue<string>() is string root) last[root] = row["messageId"]!.GetValue<string>();
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        var thoughts = new Dictionary<string, (string Message, System.Text.StringBuilder Text)>(StringComparer.Ordinal);
        var actions = new Dictionary<string, Dictionary<string, JsonObject>>(StringComparer.Ordinal);
        var usage = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var failures = new Dictionary<string, string>(StringComparer.Ordinal);
        var stages = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in events)
        {
            if (item.EventType is NaradEventTypes.MessageUserRecorded or NaradEventTypes.MessageTextStarted
                or NaradEventTypes.MessageTextDelta or NaradEventTypes.MessageTextCompleted) continue;
            if (!NaradPublicAuthorityFilter.TryBuildPublicPayload(item, out var payload)) continue;
            string? Field(string key) => payload[key]?.GetValue<string>();
            if (item.EventType == "message.redacted" && Field("messageId") is { } hiddenId) hidden.Add(hiddenId);
            if (Field("reasoningId") is { } reasoningId)
            {
                if (item.EventType == NaradEventTypes.ReasoningStarted && Field("messageId") is { } messageId)
                    thoughts[reasoningId] = (messageId, new());
                if (item.EventType == NaradEventTypes.ReasoningDelta && thoughts.TryGetValue(reasoningId, out var thought))
                    thought.Text.Append(Field("delta"));
            }

            string? root = item.RootRunId ?? Field("rootRunId");
            if (root is null || !last.ContainsKey(root)) continue;
            if (item.RunId == root && NaradEventTypes.IsRootRunTerminalEventType(item.EventType))
            {
                if (item.EventType == NaradEventTypes.RunError)
                {
                    stages[root] = "Run failed";
                    failures[root] = Field("message") is { Length: > 0 } message && message != "Run failed."
                        ? message : RunFailureNotice.For(Field("code"));
                }
                if (item.EventType == NaradEventTypes.RunCancelled) stages[root] = "Stopped";
                if (payload["usage"] is JsonObject raw)
                {
                    var totals = new JsonObject();
                    foreach (var pair in raw)
                        if (pair.Key is "promptTokens" or "completionTokens" or "totalTokens" or "elapsedMs"
                            && pair.Value?.GetValueKind() == JsonValueKind.Number)
                            totals[pair.Key] = pair.Value.DeepClone();
                    if (totals.Count != 0) usage[root] = totals;
                }
            }
            if (!actions.TryGetValue(root, out var steps)) actions[root] = steps = new(StringComparer.Ordinal);
            void Update(string id, string? label, string? status)
            {
                if (!steps.TryGetValue(id, out var step))
                {
                    if (label is null) return;
                    steps[id] = step = new JsonObject { ["id"] = id, ["time"] = item.OccurredAt };
                }
                if (label is not null) step["label"] = label;
                step["status"] = status ?? "completed";
            }
            switch (item.EventType)
            {
                case NaradEventTypes.ProgressRecorded when Field("privacy") == "public":
                    Update($"progress:{Field("runId")}:{Field("progressId")}", Field("label"), Field("status"));
                    break;
                case NaradEventTypes.ToolCallStarted:
                    Update("tool:" + Field("toolCallId"), Field("toolName"), "active");
                    break;
                case NaradEventTypes.ToolCallFinished:
                    Update("tool:" + Field("toolCallId"), null, Field("outcome"));
                    break;
                case NaradEventTypes.InterruptRequested:
                    Update("request:" + Field("interruptId"), "Waiting for approval", "active");
                    break;
                case NaradEventTypes.InterruptResolved:
                    Update("request:" + Field("interruptId"), "Approval resolved", "completed");
                    break;
            }
        }
        var result = new JsonArray();
        var reasoning = thoughts.Values.ToLookup(static part => part.Message, StringComparer.Ordinal);
        foreach (var row in page)
        {
            string id = row!["messageId"]!.GetValue<string>();
            if (hidden.Contains(id)) continue;
            var detail = new JsonObject { ["messageId"] = id };
            if (row["role"]!.GetValue<string>() == "assistant" && reasoning.Contains(id))
                detail["reasoning"] = string.Concat(reasoning[id].Select(static part => part.Text.ToString()));
            if (row["rootRunId"]?.GetValue<string>() is string root && last[root] == id)
            {
                if (actions.TryGetValue(root, out var steps) && steps.Count > 0)
                    detail["actions"] = new JsonArray([.. steps.Values]);
                if (usage.TryGetValue(root, out var totals)) detail["usage"] = totals;
                if (failures.TryGetValue(root, out var failure)) detail["failure"] = failure;
                if (stages.TryGetValue(root, out var stage)) detail["stage"] = stage;
            }
            if (detail.Count > 1) result.Add((JsonNode)detail);
        }
        return result;
    }
}
