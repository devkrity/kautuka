using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Hitl;
using Kautuka.Gateway.Domain.Runtime;
using Kautuka.Gateway.Domain.Stores;

using Narad.Contracts;

namespace Kautuka.Gateway.Domain.Execution;

/// <summary>
/// Packed-turn approval pairing: FICC needs one response per TARC before it can
/// concurrent-invoke the pack. Human leftovers are never auto-approved by name.
/// </summary>
internal static class PackedToolApproval
{
    public static RunWaitState? FindActiveWait(
        IRunWaitStateStore? store,
        string requestId,
        string? continuationRunId)
    {
        if (store is null)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(continuationRunId))
        {
            RunWaitState? byContinuation = store.GetActiveByContinuationRunId(continuationRunId);
            if (byContinuation is not null && WaitCoversRequest(byContinuation, requestId))
            {
                return byContinuation;
            }
        }

        RunWaitState? byCorrelation = store.GetActiveByCorrelationId(requestId);
        if (byCorrelation is not null && WaitCoversRequest(byCorrelation, requestId))
        {
            return byCorrelation;
        }

        foreach (RunWaitState wait in store.ListRecoverable())
        {
            if (!string.Equals(wait.WaitReason, RunWaitReasons.Approval, StringComparison.Ordinal))
            {
                continue;
            }

            if (WaitCoversRequest(wait, requestId))
            {
                return wait;
            }
        }

        return null;
    }

    public static RunWaitState? FindActiveParentWaitForToolResult(
        IRunWaitStateStore store, string sessionId, ToolApprovalResponseInfo response)
    {
        if (string.IsNullOrWhiteSpace(response.ResultJson)
            || string.IsNullOrWhiteSpace(response.ContinuationRunId))
        {
            return null;
        }

        RunWaitState? wait = store.GetActiveByContinuationRunId(response.ContinuationRunId);
        return wait is not null && wait.WaitReason == RunWaitReasons.Child
            && wait.SessionId == sessionId && wait.RunId == response.RunId && wait.ToolCallId == response.ToolCallId
            ? wait
            : null;
    }

    public static bool WaitCoversRequest(RunWaitState wait, string requestId)
    {
        if (!string.Equals(wait.WaitReason, RunWaitReasons.Approval, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(requestId))
        {
            return false;
        }

        return RunClockEnvelope.TryReadPackedApprovalRequestIds(wait.BehaviorJson, out IReadOnlyList<string> packedIds, out bool declared)
            ? packedIds.Contains(requestId, StringComparer.Ordinal)
            : !declared && string.Equals(wait.ApprovalRequestId ?? wait.CorrelationId, requestId, StringComparison.Ordinal);
    }

    public static bool HasUndecidedHumanSiblings(
        IGatewayApprovalStore store,
        IReadOnlyList<string> packedRequestIds,
        string resolvedRequestId)
    {
        foreach (string requestId in packedRequestIds)
        {
            if (string.Equals(requestId, resolvedRequestId, StringComparison.Ordinal))
            {
                continue;
            }

            GatewayToolApprovalRequest? row = store.GetById(requestId);
            if (string.IsNullOrWhiteSpace(row?.Decision))
            {
                return true;
            }
        }

        return false;
    }

    public static IReadOnlyList<string> ReadPackedRequestIds(RunWaitState? wait, string fallbackRequestId)
    {
        if (wait is not null
            && RunClockEnvelope.TryReadPackedApprovalRequestIds(wait.BehaviorJson, out IReadOnlyList<string> packedIds)
            && packedIds.Count > 0)
        {
            return packedIds;
        }

        return string.IsNullOrWhiteSpace(fallbackRequestId) ? [] : [fallbackRequestId];
    }

    public static string ResolveJournalInterruptId(RunWaitState? wait, string fallbackRequestId)
    {
        if (wait is not null)
        {
            if (!string.IsNullOrWhiteSpace(wait.ApprovalRequestId))
            {
                return wait.ApprovalRequestId;
            }

            if (!string.IsNullOrWhiteSpace(wait.CorrelationId))
            {
                return wait.CorrelationId;
            }
        }

        return fallbackRequestId;
    }

    public static string ResolveJournalWaitId(RunWaitState? wait, string fallbackRequestId)
        => NaradEventBodies.ApprovalWaitId(ResolveJournalInterruptId(wait, fallbackRequestId));

    public static JsonElement ToInterruptRequestedInput(GatewayChatApprovalRequest approval)
    {
        var input = new JsonObject
        {
            ["toolCallId"] = approval.ToolCallId,
            ["toolName"] = approval.ToolName,
            ["args"] = ParseArgsObject(approval.ArgumentsJson),
        };
        if (approval.Members is not { Count: > 1 })
        {
            return SerializeInput(input);
        }

        input["members"] = new JsonArray(
        [
            .. approval.Members.Select(static member => (JsonNode?)new JsonObject
            {
                ["requestId"] = member.RequestId,
                ["toolCallId"] = member.ToolCallId,
                ["toolName"] = member.ToolName,
                ["toolType"] = member.ToolType,
                ["args"] = ParseArgsObject(member.ArgumentsJson),
            }),
        ]);
        return SerializeInput(input);
    }

    private static JsonObject ParseArgsObject(string? argumentsJson)
        => string.IsNullOrWhiteSpace(argumentsJson)
            ? new JsonObject()
            : JsonNode.Parse(argumentsJson) as JsonObject ?? new JsonObject();

    private static JsonElement SerializeInput(JsonObject input)
        => JsonSerializer.SerializeToElement(input, KautukaJsonContext.Default.JsonObject);

    internal const string MalformedArgumentsMessage = "The tool call arguments were malformed. Retry with a valid arguments object.";

    internal static Dictionary<string, object?>? ReadSavedArguments(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return null; // Historical zero-argument requests could omit the object.
        }

        return JsonSerializer.Deserialize(json, KautukaJsonContext.Default.DictionaryStringObject)
            ?? throw new JsonException(MalformedArgumentsMessage);
    }

    public static bool CanExecuteIndependently(string? toolName)
        => !ActionIdentity.IsAgentToolInvoke(toolName);

    public static string CreateOutcomeResultJson(string toolName, string outcome, string? reason = null)
    {
        string message = outcome switch
        {
            "denied" => $"Tool '{toolName}' was denied by the user.",
            "expired" => $"Tool '{toolName}' expired without a decision.",
            "error" => string.IsNullOrWhiteSpace(reason)
                ? $"Tool '{toolName}' failed."
                : reason,
            _ => string.IsNullOrWhiteSpace(reason) ? $"Tool '{toolName}' completed." : reason,
        };
        return new JsonObject
        {
            ["result"] = message,
            ["outcome"] = outcome,
        }.ToJsonString();
    }

    public static ToolApprovalResponseInfo ApplyStoredResult(RunWaitState? wait, ToolApprovalResponseInfo item)
    {
        if (wait is null
            || !RunClockEnvelope.TryReadPackedToolResults(wait.BehaviorJson, out IReadOnlyDictionary<string, PackedToolResult> results)
            || !results.TryGetValue(item.RequestId, out PackedToolResult stored))
        {
            return item;
        }

        return item with
        {
            ResultJson = stored.ResultJson,
            ToolLifecycleAlreadyJournaled = stored.JournaledStart,
        };
    }

    public static ToolApprovalResponseInfo AttachPackResponses(
        IGatewayApprovalStore store,
        RunWaitState? wait,
        ToolApprovalResponseInfo triggering)
    {
        ToolApprovalResponseInfo withStored = ApplyStoredResult(wait, triggering);
        IReadOnlyList<string> packedIds = ReadPackedRequestIds(wait, withStored.RequestId);
        if (wait is null)
        {
            return withStored;
        }

        if (!WaitCoversRequest(wait, withStored.RequestId))
        {
            throw new InvalidOperationException("The saved wait does not cover this approval.");
        }

        IReadOnlyList<ToolApprovalResponseInfo> pack = packedIds.Count > 1
            ? ToPackResponses(store, packedIds, withStored)
            : [withStored];
        List<ToolApprovalResponseInfo> siblings = [];
        foreach (ToolApprovalResponseInfo item in pack)
        {
            ToolApprovalResponseInfo merged = ApplyStoredResult(wait, item);
            if (!string.Equals(merged.RequestId, withStored.RequestId, StringComparison.Ordinal))
            {
                siblings.Add(merged);
            }
            else
            {
                withStored = merged;
            }
        }

        if (RunClockEnvelope.TryReadPackedToolResults(wait.BehaviorJson, out var results))
        {
            foreach ((string id, PackedToolResult result) in results)
            {
                if (result.MalformedCallId is { } callId && result.MalformedToolName is { } toolName)
                {
                    siblings.Add(new ToolApprovalResponseInfo(id, callId, toolName, null, false, null,
                        ResultJson: result.ResultJson, MalformedCall: true));
                }
            }
        }

        return withStored with { PackedSiblingResponses = siblings.Count > 0 ? siblings : null };
    }

    public static IReadOnlyList<ToolApprovalResponseInfo> ToPackResponses(
        IGatewayApprovalStore store,
        IReadOnlyList<string> packedRequestIds,
        ToolApprovalResponseInfo triggering)
    {
        GatewayToolApprovalRequest? head = store.GetById(triggering.RequestId);
        var responses = new List<ToolApprovalResponseInfo>(packedRequestIds.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string requestId in packedRequestIds)
        {
            if (!seen.Add(requestId))
            {
                continue;
            }

            if (string.Equals(requestId, triggering.RequestId, StringComparison.Ordinal))
            {
                responses.Add(triggering);
                continue;
            }

            GatewayToolApprovalRequest? row = store.GetById(requestId);
            if (row is null || string.IsNullOrWhiteSpace(row.Decision)
                || head is null || row.RunId != head.RunId || row.SessionId != head.SessionId || row.AgentId != head.AgentId)
            {
                throw new InvalidOperationException("The saved approval pack has an unresolved or mismatched member.");
            }

            bool approved = string.Equals(row.Decision, "approved", StringComparison.OrdinalIgnoreCase)
                || string.Equals(row.Decision, "auto_approved", StringComparison.OrdinalIgnoreCase);
            responses.Add(new ToolApprovalResponseInfo(
                row.Id,
                row.ToolCallId,
                row.ToolName,
                row.ArgumentsJson,
                approved,
                row.Reason,
                RunId: row.RunId,
                ContinuationRunId: triggering.ContinuationRunId,
                Expired: string.Equals(row.Decision, "expired", StringComparison.OrdinalIgnoreCase)));
        }

        if (!seen.Contains(triggering.RequestId))
        {
            throw new InvalidOperationException("The saved approval pack does not contain this request.");
        }

        return responses;
    }

    /// <summary>
    /// One interrupt.resolved decision for the pack. Any stop wins; else all approve;
    /// else all expired; otherwise deny — mixed leftover is not a protocol fact.
    /// </summary>
    public static string FoldPackedInterruptDecision(IReadOnlyCollection<string> normalized)
    {
        if (normalized.Count == 0)
        {
            return "denied";
        }

        if (normalized.Contains("stopped", StringComparer.OrdinalIgnoreCase))
        {
            return "stopped";
        }

        if (normalized.All(static decision => string.Equals(decision, "approved", StringComparison.OrdinalIgnoreCase)))
        {
            return "approved";
        }

        if (normalized.All(static decision => string.Equals(decision, "expired", StringComparison.OrdinalIgnoreCase)))
        {
            return "expired";
        }

        return "denied";
    }

    /// <summary>
    /// Journal <c>interrupt.resolved.decision</c> uses the request <c>actions</c> vocabulary
    /// (<c>approve|deny|stop_run</c>), plus <c>expired</c>. SQLite rows stay storage-shaped.
    /// </summary>
    public static string ToProtocolDecision(string? storageDecision)
        => NormalizeStorageDecision(storageDecision) switch
        {
            "approved" => ApprovalActionCatalog.Approve,
            "stopped" => ApprovalActionCatalog.StopRun,
            "expired" => ApprovalActionCatalog.Expired,
            _ => ApprovalActionCatalog.Deny,
        };

    internal static void PrepareResolutionWork(
        Func<string, GatewayToolApprovalRequest?> readMember,
        ref ApprovalContinuationWork? continuation,
        ref ApprovalResolutionEventWork? resolutionEvent)
    {
        if (resolutionEvent?.PackedRequestIds is not { Count: > 1 } packedIds)
        {
            return;
        }

        var members = new JsonArray();
        var decisions = new List<string>(packedIds.Count);
        GatewayToolApprovalRequest? head = null;
        bool stopRun = resolutionEvent.StopRun;
        foreach (string requestId in packedIds)
        {
            GatewayToolApprovalRequest? member = readMember(requestId);
            if (member?.Decision is not { Length: > 0 } stored)
            {
                continuation = null;
                resolutionEvent = null;
                return;
            }

            string decision = NormalizeStorageDecision(stored);
            decisions.Add(decision);
            members.Add((JsonNode)new JsonObject
            {
                ["requestId"] = member.Id,
                ["toolCallId"] = member.ToolCallId,
                ["toolName"] = member.ToolName,
                ["toolType"] = member.ToolType,
                ["decision"] = ToProtocolDecision(decision),
            });
            stopRun |= decision == "stopped" || member.Reason == HitlExpiryReasons.Abort;
            if (member.Id == resolutionEvent.RequestId)
            {
                head = member;
            }
        }

        if (head is null)
        {
            throw new InvalidDataException("The approval pack does not contain its published request.");
        }

        string aggregate = FoldPackedInterruptDecision(decisions);
        resolutionEvent = resolutionEvent with
        {
            Payload = NaradEventBodies.InterruptResolved(
                head.Id, NaradEventBodies.ApprovalWaitId(head.Id), ToProtocolDecision(aggregate), members: members),
            ToolCallId = head.ToolCallId,
            CheckpointId = head.CheckpointId,
            StopRun = stopRun,
        };

        if (continuation is not null)
        {
            continuation = continuation with
            {
                RequestId = head.Id,
                UserId = head.UserId ?? continuation.UserId,
                Approved = NormalizeStorageDecision(head.Decision) == "approved",
                Reason = head.Reason,
                StopRun = stopRun,
            };
        }
    }

    public static string NormalizeStorageDecision(string? decision)
    {
        if (string.Equals(decision, "approved", StringComparison.OrdinalIgnoreCase)
            || string.Equals(decision, "auto_approved", StringComparison.OrdinalIgnoreCase)
            || string.Equals(decision, "approve", StringComparison.OrdinalIgnoreCase))
        {
            return "approved";
        }

        if (string.Equals(decision, "expired", StringComparison.OrdinalIgnoreCase))
        {
            return "expired";
        }

        if (string.Equals(decision, "stopped", StringComparison.OrdinalIgnoreCase)
            || string.Equals(decision, "cancelled", StringComparison.OrdinalIgnoreCase)
            || string.Equals(decision, "stop_run", StringComparison.OrdinalIgnoreCase))
        {
            return "stopped";
        }

        return "denied";
    }

    /// <summary>
    /// Packed HITL post-decide invokes. 0 = unlimited overlap, 1 = serial, N = in-flight cap.
    /// Applies even when MAF <c>AllowConcurrentInvocation</c> is off.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Reliability",
        "CA2025:Ensure tasks using IDisposable instances complete before the instances are disposed",
        Justification = "InvokeGatedAsync tasks are started only to be awaited by Task.WhenAll before the semaphore is disposed.")]
    public static async Task<T[]> InvokeThrottledAsync<T>(
        IReadOnlyList<Func<CancellationToken, Task<T>>> workItems,
        int maxParallelTools,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workItems);
        if (workItems.Count == 0)
        {
            return [];
        }

        int cap = RuntimeSettingKeys.ClampMaxParallelTools(maxParallelTools);
        if (cap == 1)
        {
            var serial = new T[workItems.Count];
            for (int index = 0; index < workItems.Count; index++)
            {
                serial[index] = await workItems[index](cancellationToken).ConfigureAwait(false);
            }

            return serial;
        }

        if (cap == 0)
        {
            return await Task.WhenAll(workItems.Select(item => item(cancellationToken))).ConfigureAwait(false);
        }

        using var gate = new SemaphoreSlim(cap, cap);
        var tasks = new Task<T>[workItems.Count];
        for (int index = 0; index < workItems.Count; index++)
        {
            Func<CancellationToken, Task<T>> item = workItems[index];
            tasks[index] = InvokeGatedAsync(gate, item, cancellationToken);
        }

        return await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private static async Task<T> InvokeGatedAsync<T>(
        SemaphoreSlim gate,
        Func<CancellationToken, Task<T>> work,
        CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await work(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }
}
