using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;

using Kautuka.Gateway.Domain.AgentFiles;
using Kautuka.Gateway.Domain.Hitl;
using Kautuka.Gateway.Domain.Runtime;
using Kautuka.Gateway.Domain.Stores;
using Kautuka.Gateway.Infrastructure.Observability;

using Microsoft.Extensions.AI;

using Narad.Contracts;

namespace Kautuka.Gateway.Domain.Execution;

internal sealed partial class AgentChatService
{
    private sealed class PackedStreamIo
    {
        public required AgentExecutionEventWriter EventWriter { get; init; }
        public required ChannelWriter<NaradPersistedEvent> Writer { get; init; }
        public required NaradEventContext RuntimeEventContext { get; init; }
        public required AssistantMessageLifecycle MessageLifecycle { get; init; }
        public required List<GatewayToolCall> CompletedToolCalls { get; init; }
        public required List<GatewayConversationAsset> GeneratedAssets { get; init; }
        public required List<GatewayConversationAsset> CheckpointGeneratedAssets { get; init; }
        public required AgentRuntime Runtime { get; init; }
        public required string AgentId { get; init; }
        public required string SessionId { get; init; }
        public required string? UserId { get; init; }
        public required string RunId { get; init; }
        public required Func<string, string, string, CancellationToken, ValueTask> EmitToolCallStart { get; init; }
        public required Func<string, string, CancellationToken, ValueTask> PushAgentToolCallerScope { get; init; }
        public required CancellationToken CancellationToken { get; init; }
        public required CancellationTokenSource StopSignal { get; init; }
        public bool SuppressToolFailureAssistantOutput { get; set; }
        public bool HasDeliveredToolFile { get; set; }
        public bool HasDeliveredToolView { get; set; }
        public bool ApprovalPauseCommitted { get; set; }
    }

    private readonly record struct PackedApprovalFinalizeOutcome(
        AgentRunExecutionSummary? AutoContinuation,
        int HitlRequestCount,
        bool PauseForHitl);

    private async Task<ToolApprovalResponseInfo> JournalPackedToolLifecycleAsync(
        PackedStreamIo io,
        ToolApprovalResponseInfo head,
        HashSet<string> openToolCalls)
    {
        List<ToolApprovalResponseInfo> pack = [.. head.EnumeratePack()];
        IRunWaitStateStore waitStore = GetRunWaitStateStore();
        RunWaitState? wait = PackedToolApproval.FindActiveWait(
            waitStore,
            head.RequestId,
            head.ContinuationRunId);
        if (wait is not null)
        {
            wait = waitStore.GetByWaitId(wait.WaitId) ?? wait;
        }

        for (int index = 0; index < pack.Count; index++)
        {
            pack[index] = PackedToolApproval.ApplyStoredResult(wait, pack[index]);
        }

        // Packed starts first (approved and denied), then finishes. Deny is a terminal
        // outcome — never emit tool.call.finished without a matching started for that call id.
        for (int index = 0; index < pack.Count; index++)
        {
            ToolApprovalResponseInfo current = pack[index];
            if (current.MalformedCall || string.IsNullOrWhiteSpace(current.ToolCallId))
            {
                continue;
            }

            bool alreadyStarted = current.ToolLifecycleAlreadyJournaled
                || openToolCalls.Contains(current.ToolCallId);
            if (alreadyStarted)
            {
                continue;
            }

            // Spawn AAAT only for approved invokes; denied agent tools still get start→finish.
            if (current.Approved && ActionIdentity.IsAgentToolInvoke(current.ToolName))
            {
                await io.PushAgentToolCallerScope(current.ToolCallId, current.ToolName, io.CancellationToken)
                    .ConfigureAwait(false);
            }

            await io.EmitToolCallStart(
                current.ToolCallId,
                current.ToolName,
                current.ArgumentsJson ?? "{}",
                io.CancellationToken).ConfigureAwait(false);
        }

        var leftoverInvokes = new List<(int Index, Func<CancellationToken, Task<string>> Invoke)>();
        Func<CancellationToken, Task<string>> CreateIndependentInvoke(ToolApprovalResponseInfo item)
            => ct => ApprovedToolExecution.RunAsync(approvalStore, item.RequestId, io.AgentId, io.SessionId, approvalStore.GetById(item.RequestId)?.UserId, item.ToolCallId, item.ToolName, item.ArgumentsJson, () => packedApprovedToolInvoker!.InvokePinnedAsync(
                io.AgentId,
                io.SessionId,
                approvalStore.GetById(item.RequestId)?.UserId,
                item.ToolName,
                item.ArgumentsJson,
                io.Runtime.EffectiveBehavior.Tooling,
                ct, approvalStore.GetById(item.RequestId)?.McpServerId).AsTask(), ct);
        for (int index = 0; index < pack.Count; index++)
        {
            ToolApprovalResponseInfo current = pack[index];
            if (current.MalformedCall)
            {
                continue;
            }
            if (!current.Approved)
            {
                if (current.ToolLifecycleAlreadyJournaled)
                {
                    if (!string.IsNullOrWhiteSpace(current.ResultJson))
                    {
                        ChatExecutionHelpers.RecordToolCallResult(
                            io.CompletedToolCalls,
                            current.ToolCallId,
                            current.ResultJson);
                        io.SuppressToolFailureAssistantOutput =
                            !ChatExecutionHelpers.CanEmitAssistantOutput(io.CompletedToolCalls);
                    }

                    continue;
                }

                ToolApprovalResponseInfo denied = await JournalDeniedPackedToolAsync(io, current)
                    .ConfigureAwait(false);
                wait ??= PackedToolApproval.FindActiveWait(
                    waitStore,
                    denied.RequestId,
                    denied.ContinuationRunId);
                if (wait is not null && !string.IsNullOrWhiteSpace(denied.ResultJson))
                {
                    waitStore.PutPackedToolResult(
                        wait.WaitId,
                        denied.RequestId,
                        denied.ResultJson,
                        journaledStart: true);
                    wait = waitStore.GetByWaitId(wait.WaitId) ?? wait;
                }

                pack[index] = denied;
                continue;
            }

            if (current.ToolLifecycleAlreadyJournaled || !string.IsNullOrWhiteSpace(current.ResultJson)
                || packedApprovedToolInvoker is null
                || string.IsNullOrWhiteSpace(current.ToolCallId)
                || !PackedToolApproval.CanExecuteIndependently(current.ToolName))
            {
                continue;
            }

            leftoverInvokes.Add((index, CreateIndependentInvoke(current)));
        }

        if (leftoverInvokes.Count > 0)
        {
            int maxParallel = toolInvocationSettingsResolver?.ResolveForAgent(io.AgentId).MaxParallelTools ?? 0;
            string[] executed = await PackedToolApproval.InvokeThrottledAsync(
                leftoverInvokes.Select(static item => item.Invoke).ToList(),
                maxParallel,
                io.CancellationToken).ConfigureAwait(false);
            for (int leftoverIndex = 0; leftoverIndex < leftoverInvokes.Count; leftoverIndex++)
            {
                int packIndex = leftoverInvokes[leftoverIndex].Index;
                string resultJson = executed[leftoverIndex];
                ToolApprovalResponseInfo current = pack[packIndex];
                wait ??= PackedToolApproval.FindActiveWait(
                    waitStore,
                    current.RequestId,
                    current.ContinuationRunId);
                if (wait is not null)
                {
                    waitStore.PutPackedToolResult(wait.WaitId, current.RequestId, resultJson, journaledStart: true);
                    wait = waitStore.GetByWaitId(wait.WaitId) ?? wait;
                }

                pack[packIndex] = current with { ResultJson = resultJson };
            }
        }

        for (int index = 0; index < pack.Count; index++)
        {
            ToolApprovalResponseInfo current = pack[index];
            if (!current.Approved)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(current.ResultJson))
            {
                continue;
            }

            if (!io.CompletedToolCalls.Any(call => call.ToolCallId == current.ToolCallId))
            {
                ChatExecutionHelpers.RecordToolCallStart(io.CompletedToolCalls, current.ToolCallId, current.ToolName,
                    io.AgentId, current.ArgumentsJson);
            }
            string? modelResultOverride = await PublishToolOutputAsync(io, current.ToolCallId, current.ToolName,
                ToolResultInspection.ReadSavedResult(current.ResultJson), current.RequestId,
                current.ToolLifecycleAlreadyJournaled).ConfigureAwait(false);
            pack[index] = current with { ResultJson = modelResultOverride ?? current.ResultJson, ToolLifecycleAlreadyJournaled = true };
        }

        ToolApprovalResponseInfo nextHead = pack[0];
        return pack.Count == 1
            ? nextHead
            : nextHead with { PackedSiblingResponses = pack.Skip(1).ToList() };
    }

    private static async Task<ToolApprovalResponseInfo> JournalDeniedPackedToolAsync(
        PackedStreamIo io,
        ToolApprovalResponseInfo current)
    {
        if (string.IsNullOrWhiteSpace(current.ResultJson))
        {
            current = current with
            {
                ResultJson = PackedToolApproval.CreateOutcomeResultJson(
                    current.ToolName,
                    current.Expired ? "expired" : "denied",
                    current.Reason),
            };
        }

        ChatExecutionHelpers.RecordToolCallResult(io.CompletedToolCalls, current.ToolCallId, current.ResultJson);
        io.SuppressToolFailureAssistantOutput = !ChatExecutionHelpers.CanEmitAssistantOutput(io.CompletedToolCalls);
        // Start was emitted in the packed start pass (or already present for non-defer tools).
        // Always close the open call — deny/expired is finished(denied), never a lone finish.
        string denyMessage = TryReadDeniedToolMessage(current.ResultJson)
            ?? $"Tool '{current.ToolName}' was denied by the user.";
        await io.EventWriter.WriteAsync(
            io.Writer,
            new GatewayChatToolFailure(current.ToolCallId, current.ToolName, "denied", denyMessage),
            io.RuntimeEventContext,
            io.MessageLifecycle,
            io.CancellationToken).ConfigureAwait(false);

        return current with { ToolLifecycleAlreadyJournaled = true };
    }

    private void CheckRepeatedFailure(PackedStreamIo io, FunctionCallContent call,
        ref IReadOnlyList<NaradPersistedEvent>? priorAttempts)
    {
        if (io.CompletedToolCalls.FindLast(attempt => attempt.ToolName == call.Name && attempt.Status != "calling")?.Status != "failed")
            return;

        var context = io.RuntimeEventContext;
        priorAttempts ??= GetRuntimeEventHistoryReader().ReadToolHistory(context.RootRunId, context.RunId);
        JsonElement args = JsonSerializer.SerializeToElement(call.Arguments ?? new Dictionary<string, object?>(),
            KautukaJsonContext.Default.Object);
        if (AgentToolCallReplayGuard.RepeatedFailure(priorAttempts, context.RunId, call.Name, args))
            throw new ModelToolCallException("repeated_tool_failure",
                "The same tool call failed three times with unchanged inputs. Review the inputs before trying again.");
    }

    private async Task<PackedApprovalFinalizeOutcome> FinalizePackedApprovalRequestsAsync(
        PackedStreamIo io,
        List<ToolApprovalRequestContent> packedRequests,
        string? continuationRunId,
        AgentContinuationRequest? continuationRequest,
        ResolvedRunLimits limits,
        ActiveRunBudget runBudget,
        Activity? runActivity,
        IReadOnlyList<GatewayConversationAsset> inputAssets,
        IReadOnlyList<AgentWorkspaceFileReference> workspaceFiles,
        List<GatewayConversationAsset> checkpointGeneratedAssets,
        long runStartTicks,
        DateTimeOffset runStartedAt,
        int malformedRetries)
    {
        string? approvalUserId = io.UserId;
        if (string.IsNullOrWhiteSpace(approvalUserId)
            && GetSessionStore().TryGetSession(io.SessionId, out GatewaySession? approvalSession)
            && approvalSession is not null)
        {
            approvalUserId = approvalSession.OwnerUserId;
        }

        bool hasMalformedCall = packedRequests.Any(static request => request.ToolCall is FunctionCallContent { Exception: not null });
        if (hasMalformedCall && malformedRetries >= limits.MalformedToolCallRetries)
        {
            throw new ModelToolCallException("malformed_tool_call_retry_limit",
                "The model sent unreadable tool arguments and has no retries left. Retry the message.");
        }

        // Check the entire batch before creating any approvals or executing policy-approved siblings.
        IReadOnlyList<NaradPersistedEvent>? priorAttempts = null;
        foreach (var request in packedRequests)
        {
            if (request.ToolCall is FunctionCallContent { Exception: null } call)
                CheckRepeatedFailure(io, call, ref priorAttempts);
        }

        int retriesUsed = malformedRetries + (hasMalformedCall ? 1 : 0);
        PlatformConfiguration platformConfiguration = platformConfigurationProvider.GetCurrent();
        AgentToolInvocationContextState? agentToolInvocationContext = AgentToolInvocationContext.Current;
        var autoResponses = new List<ToolApprovalResponseInfo>();
        var malformedResponses = new List<ToolApprovalResponseInfo>();
        var packedRequestIds = new List<string>(packedRequests.Count);
        var hitlMembers = new List<PackedApprovalInterruptMember>();
        var humanRequests = new List<GatewayToolApprovalRequest>();
        int hitlRequestCount = 0;

        foreach (ToolApprovalRequestContent tarc in packedRequests)
        {
            if (tarc.ToolCall is FunctionCallContent { Exception: not null } malformed)
            {
                malformedResponses.Add(new ToolApprovalResponseInfo(
                    tarc.RequestId, malformed.CallId, malformed.Name, null, false, null,
                    ResultJson: PackedToolApproval.CreateOutcomeResultJson(malformed.Name, "malformed",
                        PackedToolApproval.MalformedArgumentsMessage),
                    MalformedCall: true));
                continue;
            }

            string callId = tarc.ToolCall is FunctionCallContent fcc
                ? (fcc.CallId ?? tarc.RequestId)
                : tarc.RequestId;
            string toolName = tarc.ToolCall is FunctionCallContent fcc2 ? fcc2.Name : "unknown";
            string? argsJson = tarc.ToolCall is FunctionCallContent fcc3 && fcc3.Arguments is not null
                ? JsonSerializer.Serialize(fcc3.Arguments, KautukaJsonContext.Default.Object)
                : null;
            packedRequestIds.Add(tarc.RequestId);

            AgentToolSurfaceEntry[] matchingMcp = io.Runtime.EffectiveBehavior.Tooling?.Definitions?.Entries
                .Where(entry => entry.Source == AgentToolSurfaceSources.Mcp && entry.Name == toolName).ToArray() ?? [];
            string? mcpServerId = matchingMcp.Length == 1 ? matchingMcp[0].SourceId : null;
            long? agentDefinitionRevision = TryResolveAgentDefinitionRevision(io.AgentId);
            if (!io.Runtime.RequireApprovalForAllTools && !ToolApprovalPolicyEvaluator.RequiresHumanApproval(
                toolExecutionPolicyService,
                platformConfiguration,
                io.AgentId,
                toolName,
                argsJson))
            {
                AgentChatServiceLog.AutoApprovingToolByPolicy(logger, tarc.RequestId, toolName, io.AgentId, io.RunId);
                approvalStore.CreateRequest(new GatewayToolApprovalRequest(
                    Id: tarc.RequestId,
                    SessionId: io.SessionId,
                    RunId: io.RunId,
                    CheckpointId: null,
                    AgentId: io.AgentId,
                    UserId: approvalUserId,
                    ToolCallId: callId,
                    ToolName: toolName,
                    ToolType: ActionIdentity.ResolveKind(toolName),
                    McpServerId: mcpServerId,
                    ArgumentsJson: argsJson,
                    RequestedAt: DateTimeOffset.UtcNow.ToString("O"),
                    Decision: "auto_approved",
                    DecidedBy: "policy:auto",
                    DecidedAt: DateTimeOffset.UtcNow.ToString("O"),
                    Reason: "Approved automatically because tool is not configured for human approval",
                    ExpiresAt: null,
                    AgentDefinitionRevision: agentDefinitionRevision));
                autoResponses.Add(new ToolApprovalResponseInfo(
                    tarc.RequestId,
                    callId,
                    toolName,
                    argsJson,
                    true,
                    "policy:auto",
                    io.RunId));
                continue;
            }

            hitlRequestCount++;
            string toolType = ActionIdentity.ResolveKind(toolName);
            hitlMembers.Add(new PackedApprovalInterruptMember(
                tarc.RequestId,
                callId,
                toolName,
                argsJson,
                toolType));
            humanRequests.Add(new GatewayToolApprovalRequest(
                Id: tarc.RequestId,
                SessionId: io.SessionId,
                RunId: io.RunId,
                CheckpointId: null,
                AgentId: io.AgentId,
                UserId: approvalUserId,
                ToolCallId: callId,
                ToolName: toolName,
                ToolType: toolType,
                McpServerId: mcpServerId,
                ArgumentsJson: argsJson,
                RequestedAt: DateTimeOffset.UtcNow.ToString("O"),
                Decision: null,
                DecidedBy: null,
                DecidedAt: null,
                Reason: null,
                ExpiresAt: FormatHitlExpiresAt(limits.HitlExpiry),
                OuterSessionId: agentToolInvocationContext?.CallerSessionId,
                OuterAgentId: agentToolInvocationContext?.CallerAgentId,
                AgentDefinitionRevision: agentDefinitionRevision));

        }

        if (hitlMembers.Count > 0)
        {
            Dictionary<string, PackedToolResult> packedResults = new(StringComparer.Ordinal);
            foreach (ToolApprovalResponseInfo malformed in malformedResponses)
            {
                packedResults.Add(malformed.RequestId, new PackedToolResult(malformed.ResultJson!, false, malformed.ToolCallId, malformed.ToolName));
            }
            PackedApprovalInterruptMember hitlPackHead = hitlMembers[0];
            GatewayChatApprovalRequest packJournal = new(
                hitlPackHead.RequestId,
                hitlPackHead.ToolCallId,
                hitlPackHead.ToolName,
                hitlPackHead.ArgumentsJson,
                io.RunId,
                CheckpointId: null,
                ToolType: hitlPackHead.ToolType,
                ContinuationRunId: continuationRunId,
                OuterSessionId: agentToolInvocationContext?.CallerSessionId,
                OuterAgentId: agentToolInvocationContext?.CallerAgentId,
                TraceId: runActivity?.TraceId.ToString(),
                AgentId: io.AgentId,
                SessionId: io.SessionId,
                PauseRun: false,
                Members: hitlMembers.Count > 1 ? hitlMembers : null);
            // Stop must see either no interrupt or a fully actionable wait. Release
            // the decision before notifying channels or running any other tool.
            RunWaitState? wait = null;
            using (await RunStopCommandService.EnterDecisionAsync(
                io.RuntimeEventContext.RootRunId, io.CancellationToken).ConfigureAwait(false))
            {
                io.CancellationToken.ThrowIfCancellationRequested();
                // The interrupt supplies the canonical event ID. The wait and all its requests
                // must be saved before the pause and channel cards make the interrupt actionable.
                NaradPersistedEvent? firstHitlEvent = await io.EventWriter.WriteAsync(
                    io.Writer,
                    packJournal,
                    io.RuntimeEventContext,
                    io.MessageLifecycle,
                    io.CancellationToken).ConfigureAwait(false);

                if (!string.IsNullOrWhiteSpace(continuationRunId))
                {
                    TimeSpan activeElapsed = runBudget.CaptureElapsed(continuationRequest?.ActiveElapsed ?? TimeSpan.Zero);
                    string sessionStateJson = await SerializeSessionStateJsonAsync(io.Runtime, io.CancellationToken)
                        .ConfigureAwait(false);
                    string behaviorJson = RunClockEnvelope.Wrap(
                        JsonSerializer.Serialize(io.Runtime.EffectiveBehavior, KautukaJsonContext.Default.EffectiveRunBehavior),
                        activeElapsed,
                        packedRequestIds,
                        packedResults.Count > 0 ? packedResults : null,
                        malformedRetriesUsed: retriesUsed);
                    wait = GetRunWaitStateStore().PauseRunForApproval(new RunWaitStateCreateRequest(
                        continuationRunId,
                        io.RunId,
                        "agent",
                        io.AgentId,
                        io.SessionId,
                        io.AgentId,
                        approvalUserId,
                        hitlPackHead.RequestId,
                        sessionStateJson,
                        behaviorJson,
                        BuildArtifactManifestJson(checkpointGeneratedAssets),
                        ToolCallId: hitlPackHead.ToolCallId,
                        ToolName: hitlPackHead.ToolName,
                        ApprovalRequestId: hitlPackHead.RequestId,
                        RootRunId: io.RuntimeEventContext.RootRunId,
                        CanonicalEventId: firstHitlEvent!.EventId,
                        TraceContext: AgentRunHostCallTracer.CaptureRunTraceContext(runActivity, io.RunId)));
                }

                foreach (GatewayToolApprovalRequest request in humanRequests)
                {
                    approvalStore.CreateRequest(request);
                }
                await io.EventWriter.WriteAsync(
                    io.Writer,
                    new GatewayChatRunPaused(NaradEventBodies.ApprovalWaitId(hitlPackHead.RequestId), hitlPackHead.RequestId),
                    io.RuntimeEventContext,
                    io.MessageLifecycle,
                    io.CancellationToken).ConfigureAwait(false);
                io.ApprovalPauseCommitted = true;
            }

            foreach (GatewayToolApprovalRequest request in humanRequests)
            {
                AgentChatServiceLog.PublishingHitlApprovalRequested(logger, request.Id, request.ToolName, io.RunId, io.UserId);
                try
                {
                    await mediator.Publish(new HitlApprovalRequested(
                        request.Id, request.ToolCallId, request.ToolName, request.ArgumentsJson,
                        io.SessionId, "agent", io.AgentId, approvalUserId, RunId: io.RunId,
                        ToolType: request.ToolType, OuterSessionId: request.OuterSessionId,
                        OuterAgentId: request.OuterAgentId), CancellationToken.None).ConfigureAwait(false);
                    AgentChatServiceLog.PublishedHitlApprovalRequested(logger, request.Id);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    AgentChatServiceLog.HitlChannelNotifyFailed(logger, ex, request.Id);
                }
            }

            if (packedApprovedToolInvoker is not null)
            {
                foreach (ToolApprovalResponseInfo autoResponse in autoResponses)
                {
                    if (!PackedToolApproval.CanExecuteIndependently(autoResponse.ToolName))
                    {
                        continue;
                    }

                    await io.EmitToolCallStart(
                        autoResponse.ToolCallId,
                        autoResponse.ToolName,
                        autoResponse.ArgumentsJson ?? "{}",
                        io.CancellationToken).ConfigureAwait(false);
                    string executed = await ApprovedToolExecution.RunAsync(approvalStore, autoResponse.RequestId, io.AgentId, io.SessionId, approvalUserId, autoResponse.ToolCallId, autoResponse.ToolName, autoResponse.ArgumentsJson, () => packedApprovedToolInvoker.InvokePinnedAsync(
                        io.AgentId,
                        io.SessionId,
                        approvalUserId,
                        autoResponse.ToolName,
                        autoResponse.ArgumentsJson,
                        io.Runtime.EffectiveBehavior.Tooling,
                        io.CancellationToken, approvalStore.GetById(autoResponse.RequestId)?.McpServerId).AsTask(), io.CancellationToken).ConfigureAwait(false);
                    string? modelResultOverride = await PublishToolOutputAsync(io, autoResponse.ToolCallId, autoResponse.ToolName,
                        ToolResultInspection.ReadSavedResult(executed), autoResponse.RequestId).ConfigureAwait(false);
                    if (wait is not null)
                    {
                        GetRunWaitStateStore().PutPackedToolResult(wait.WaitId, autoResponse.RequestId, modelResultOverride ?? executed, journaledStart: true,
                            activeElapsed: runBudget.CaptureElapsed(continuationRequest?.ActiveElapsed ?? TimeSpan.Zero));
                    }
                }
            }

            runBudget.Pause();
            return new PackedApprovalFinalizeOutcome(null, hitlRequestCount, PauseForHitl: true);
        }

        if (autoResponses.Count == 0 && malformedResponses.Count == 0)
        {
            return new PackedApprovalFinalizeOutcome(null, hitlRequestCount, PauseForHitl: false);
        }

        foreach (ToolApprovalResponseInfo autoResponse in autoResponses)
        {
            await io.EmitToolCallStart(
                autoResponse.ToolCallId,
                autoResponse.ToolName,
                autoResponse.ArgumentsJson ?? "{}",
                io.CancellationToken).ConfigureAwait(false);
        }

        autoResponses.AddRange(malformedResponses);
        ToolApprovalResponseInfo packHead = autoResponses[0];
        if (autoResponses.Count > 1)
        {
            packHead = packHead with { PackedSiblingResponses = autoResponses.Skip(1).ToList() };
        }

        AgentRunExecutionSummary continuation = await ProduceAgentStreamAsync(
            io.Writer,
            io.Runtime,
            io.AgentId,
            io.SessionId,
            string.Empty,
            inputAssets,
            workspaceFiles,
            packHead,
            continuationRequest,
            io.RunId,
            runStartTicks,
            runStartedAt,
            io.StopSignal,
            io.CancellationToken,
            io.UserId,
            io.RuntimeEventContext,
            io.MessageLifecycle,
            runActivity,
            malformedRetries: retriesUsed).ConfigureAwait(false);
        return new PackedApprovalFinalizeOutcome(continuation, hitlRequestCount, PauseForHitl: false);
    }

    private async ValueTask PauseParentForNestedApprovalAsync(
        string sessionId,
        string agentId,
        string? userId,
        string runId,
        string? continuationRunId,
        GatewayChatApprovalRequest approvalRequest,
        AgentToolCallerContextState callerContext,
        IReadOnlyList<GatewayConversationAsset> checkpointGeneratedAssets,
        Activity? runActivity,
        int malformedRetries)
    {
        string toolCallId = callerContext.CallerToolCallId;
        string toolName = callerContext.CallerToolName;
        if (string.IsNullOrWhiteSpace(continuationRunId))
        {
            throw new InvalidOperationException($"AAAT approval '{approvalRequest.RequestId}' has no parent continuation run.");
        }

        IAgentToolInvocationLinkStore invocationLinkStore = GetAgentToolInvocationLinkStore();
        GatewayToolApprovalRequest? storedApproval = approvalStore.GetById(approvalRequest.RequestId);
        AgentToolInvocationLink? link = invocationLinkStore.GetByApprovalRequestId(approvalRequest.RequestId);
        string? resolvedChildAgentId = approvalRequest.AgentId ?? storedApproval?.AgentId ?? link?.ChildAgentId;
        string? resolvedChildRunId = approvalRequest.RunId ?? storedApproval?.RunId ?? link?.ChildRunId;
        if (link is null
            || string.IsNullOrWhiteSpace(link.ChildSessionId)
            || !string.Equals(link.CallerToolCallId, toolCallId, StringComparison.Ordinal)
            || !string.Equals(link.CallerSessionId, sessionId, StringComparison.Ordinal)
            || !string.Equals(link.CallerRunId, callerContext.CallerRunId, StringComparison.Ordinal)
            || !string.Equals(link.ChildRunId, resolvedChildRunId, StringComparison.Ordinal)
            || !string.Equals(link.ChildAgentId, resolvedChildAgentId, StringComparison.Ordinal)
            || !string.Equals(link.RootRunId, callerContext.RootRunId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"AAAT approval '{approvalRequest.RequestId}' has incomplete parent/child lineage.");
        }

        string sessionStateJson = callerContext.PreExecSessionStateJson
            ?? throw new InvalidOperationException("AAAT parent continuation is missing the pre-execution session snapshot.");
        string behaviorJson = callerContext.PreExecBehaviorJson
            ?? throw new InvalidOperationException("AAAT parent continuation is missing the pre-execution behavior snapshot.");

        if (malformedRetries > 0)
        {
            behaviorJson = RunClockEnvelope.Wrap(behaviorJson, RunClockEnvelope.Unwrap(behaviorJson).Elapsed,
                malformedRetriesUsed: malformedRetries);
        }

        GetRunWaitStateStore().PauseRunForChild(new RunWaitStateCreateRequest(
            continuationRunId,
            runId,
            "agent",
            agentId,
            sessionId,
            agentId,
            userId ?? callerContext?.UserId,
            CorrelationId: link.ChildSessionId,
            sessionStateJson,
            behaviorJson,
            BuildArtifactManifestJson(checkpointGeneratedAssets),
            ToolCallId: toolCallId,
            ToolName: toolName,
            ApprovalRequestId: link.ApprovalRequestId,
            ChildSessionId: link.ChildSessionId,
            ParentRunId: runId,
            RootRunId: link.RootRunId,
            ChildRunId: link.ChildRunId,
            CanonicalEventId: link.CanonicalEventId,
            TraceContext: AgentRunHostCallTracer.CaptureRunTraceContext(runActivity, runId)));
    }
}
