using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Assets;
using Kautuka.Gateway.Domain.Observability;

using Narad.Contracts;

namespace Kautuka.Gateway.Domain.Execution;

internal sealed partial class AgentChatService
{
    private async Task<string?> PublishToolOutputAsync(
        PackedStreamIo io, string callId, string toolName, object? rawResult,
        string? approvalId = null, bool lifecycleJournaled = false)
    {
        string? workspaceRoot = null;
        if (workspaceTool is not null && !string.IsNullOrWhiteSpace(io.AgentId))
        {
            try
            {
                workspaceRoot = workspaceTool.DescribeAgentWorkspace(io.AgentId, io.UserId).HostWorkspacePath;
            }
            catch (InvalidOperationException)
            {
                // A result can contain text or inline assets without a workspace.
            }
        }

        using IDisposable decision = await RunStopCommandService.EnterDecisionAsync(
            io.RuntimeEventContext.RootRunId, io.CancellationToken).ConfigureAwait(false);
        io.CancellationToken.ThrowIfCancellationRequested();
        bool missingFunction = ModelTurnProgressContext.IsMissingFunction(toolName, rawResult);
        bool failed = missingFunction || ToolResultInspection.IsReportedFailure(rawResult);
        ChatToolResultProcessor.ProcessedToolResult result = failed
            ? new(ChatToolResultProcessor.SerializeToolResult(rawResult, toolName), [])
            : ChatToolResultProcessor.ProcessToolResult(rawResult, toolName, workspaceRoot);
        List<string> unavailable = [];
        Dictionary<string, GatewayConversationAsset> viewAssets = new(StringComparer.Ordinal);
        if (result.Assets.Count > 0)
        {
            IReadOnlyList<GatewayConversationAsset> assets = await CreateAssistantAssetsAsync(
                io.SessionId, io.UserId, result.Assets, approvalId, unavailable, viewAssets, io.CancellationToken).ConfigureAwait(false);
            io.GeneratedAssets.AddRange(assets);
            io.CheckpointGeneratedAssets.AddRange(assets);
        }

        if (result.View?["blocks"] is JsonArray blocks)
        {
            foreach (JsonObject block in blocks.OfType<JsonObject>())
            {
                if (block["type"]?.ToString() != "file") continue;
                // Only the Gateway can bind a view to a persisted asset. Never trust a
                // connector-supplied id or resolve by filename across different writes.
                block.Remove("assetId");
                if (block["role"]?.ToString() == "source")
                    continue;
                string name = block["name"]?.ToString() ?? "file";
                if (block["unavailable"]?.GetValueKind() == JsonValueKind.True || string.IsNullOrWhiteSpace(block["path"]?.ToString()))
                    unavailable.Add(name);
                else if (unavailable.Contains(name, StringComparer.Ordinal)
                    || (block["path"]?.ToString() is { } path && path.StartsWith("view-files/", StringComparison.Ordinal)
                        && !viewAssets.ContainsKey(path)))
                {
                    block.Remove("path");
                    block["unavailable"] = true;
                    unavailable.Add(name);
                }
                else if (block["path"]?.ToString() is { } sourcePath && viewAssets.TryGetValue(sourcePath, out GatewayConversationAsset? persisted))
                {
                    block["assetId"] = persisted.Id;
                    block["name"] = persisted.FileName;
                    if (blocks.Count == 1 && result.View["title"]?.ToString() == name)
                        result.View["title"] = persisted.FileName;
                }
            }
        }

        GatewayConversationAsset? shared = null;
        if (!failed && toolName == BuiltInToolProvider.Send && result.ResultJson is { } json
            && JsonNode.Parse(json) is JsonObject sent && sent["assetId"]?.ToString() is { } assetId)
        {
            if (assetStore.ListSessionAssets(io.SessionId, io.UserId, [assetId]) is [var reference]
                && reference.Origin == "agentOutput" && reference.FileName == sent["sent"]?.ToString())
            {
                shared = reference;
                if (!io.GeneratedAssets.Any(item => item.Id == reference.Id))
                {
                    io.GeneratedAssets.Add(reference);
                    io.CheckpointGeneratedAssets.Add(reference);
                }
                result = result with
                {
                    View = new JsonObject
                    {
                        ["title"] = reference.FileName,
                        ["blocks"] = new JsonArray(new JsonObject
                        {
                            ["type"] = "file",
                            ["role"] = "primary",
                            ["name"] = reference.FileName,
                            ["assetId"] = reference.Id,
                            ["contentType"] = reference.ContentType,
                            ["sizeBytes"] = reference.SizeBytes,
                        }),
                    }
                };
            }
            else unavailable.Add(sent["sent"]?.ToString() ?? "file");
        }

        string? deliveryError = null;
        string? receipt = null;
        GatewayChatStreamEvent terminal;
        if (unavailable.Count > 0)
        {
            string message = "Chat could not deliver: " + string.Join(", ", unavailable.Distinct(StringComparer.Ordinal)) + ".";
            deliveryError = CreateFileReceipt(rawResult, result.View, viewAssets, message)
                ?? PackedToolApproval.CreateOutcomeResultJson(toolName, "error", message);
            ChatExecutionHelpers.RecordToolCallFailure(io.CompletedToolCalls, callId, deliveryError);
            terminal = new GatewayChatToolFailure(callId, toolName, "asset_delivery_failed", message);
        }
        else if (failed)
        {
            GatewayChatToolFailure failure = missingFunction
                ? new GatewayChatToolFailure(callId, toolName, "tool_not_found", "The requested tool was not available for this turn.")
                : new GatewayChatToolFailure(callId, toolName, GatewayChatToolFailure.ExecutionFailedCode,
                    ToolResultInspection.ReportedErrorText(rawResult) ?? GatewayChatToolFailure.ExecutionFailedMessage);
            ChatExecutionHelpers.RecordToolCallFailure(io.CompletedToolCalls, callId, result.ResultJson ?? failure.Message);
            terminal = failure;
        }
        else
        {
            receipt = CreateFileReceipt(rawResult, result.View, viewAssets);
            ChatExecutionHelpers.RecordToolCallResult(io.CompletedToolCalls, callId, receipt ?? result.ResultJson);
            terminal = new GatewayChatToolResult(callId, receipt ?? result.ResultJson, FileDelivered: shared is not null || result.Assets.Count > 0);
        }

        io.SuppressToolFailureAssistantOutput = !ChatExecutionHelpers.CanEmitAssistantOutput(io.CompletedToolCalls);
        if (!lifecycleJournaled || !GetRuntimeEventHistoryReader().ReadToolHistory(io.RuntimeEventContext.RootRunId, io.RuntimeEventContext.RunId, io.RuntimeEventContext.RootAgentId)
            .Any(item => item.RunId == io.RuntimeEventContext.RunId && item.EventType == NaradEventTypes.ToolCallFinished
                && NaradPersistedEventReader.String(item, "toolCallId") == callId))
        {
            await io.EventWriter.WriteAsync(io.Writer, terminal, io.RuntimeEventContext, io.MessageLifecycle,
                io.CancellationToken).ConfigureAwait(false);
        }

        if (result.View is not null)
        {
            await io.EventWriter.WriteAsync(io.Writer, new GatewayChatViewOpened(callId, result.View.ToJsonString(),
                approvalId is null ? null : $"approval-tool-view:{approvalId}"),
                io.RuntimeEventContext, io.MessageLifecycle, io.CancellationToken).ConfigureAwait(false);
            io.HasDeliveredToolView |= result.View["blocks"] is JsonArray { Count: > 0 };
        }
        // Set the receipt only after the entire tool result was saved and its events published.
        if (terminal is GatewayChatToolResult { FileDelivered: true })
        {
            io.HasDeliveredToolFile = true;
        }
        return deliveryError ?? receipt;
    }

    internal static string? CreateFileReceipt(object? rawResult, JsonObject? view,
        Dictionary<string, GatewayConversationAsset> viewAssets, string? deliveryError = null)
    {
        if (rawResult is not JsonObject payload || payload["structured_content"] is not JsonObject structured
            || view?["blocks"] is not JsonArray { Count: > 0 } blocks
            || !blocks.All(block => block is JsonObject file && file["type"]?.ToString() == "file"
                && file["role"]?.ToString() == "primary"))
            return null;

        // Use view order even when the store renames duplicate files. The UI still owns the
        // view object. Only the delivery fields are removed from the live model result.
        JsonArray names = [];
        foreach (JsonObject file in blocks.OfType<JsonObject>())
        {
            if (file["path"]?.ToString() is { } path && viewAssets.TryGetValue(path, out GatewayConversationAsset? saved))
                names.Add((JsonNode?)saved.FileName);
        }
        if (deliveryError is null && names.Count != blocks.Count)
            return null;

        return ChatToolView.CompleteDelivery(payload, structured, names, deliveryError);
    }

    private bool HasPublishedFileReceipt(string rootRunId, string runId)
    {
        foreach (NaradPersistedEvent item in GetRuntimeEventHistoryReader().ReadToolHistory(rootRunId, runId))
        {
            if (item.RunId != runId || item.EventType != NaradEventTypes.ToolCallFinished)
                continue;

            using JsonDocument record = JsonDocument.Parse(item.EventJson);
            if (record.RootElement.TryGetProperty("fileDelivered", out JsonElement delivered)
                && delivered.ValueKind == JsonValueKind.True)
                return true;
        }
        return false;
    }

    private async Task<IReadOnlyList<GatewayConversationAsset>> CreateAssistantAssetsAsync(
        string sessionId,
        string? userId,
        IReadOnlyList<ChatToolResultProcessor.PendingConversationAsset> pendingAssets,
        string? approvalId,
        List<string> unavailable,
        Dictionary<string, GatewayConversationAsset> viewAssets,
        CancellationToken cancellationToken)
    {
        var createdAssets = new List<GatewayConversationAsset>(pendingAssets.Count);

        string? approvalKey = approvalId is null ? null :
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(approvalId)));
        for (int i = 0; i < pendingAssets.Count; i++)
        {
            ChatToolResultProcessor.PendingConversationAsset pendingAsset = pendingAssets[i];
            // A resumed approval can replay the same saved result after a crash.
            string? assetId = approvalKey is null ? null : FormattableString.Invariant($"asset-approved-{approvalKey}-{i}");
            if (assetId is not null && assetStore.ListSessionAssets(sessionId, userId, [assetId]) is [var existing, ..])
            {
                createdAssets.Add(existing);
                if (pendingAsset.SourcePath is { } existingPath)
                    viewAssets.TryAdd(existingPath, existing);
                continue;
            }
            try
            {
                using var content = new MemoryStream(pendingAsset.ContentBytes, writable: false);
                GatewayConversationAsset createdAsset = await assetStore.CreateUploadAsync(
                    sessionId,
                    userId,
                    new AssetUploadCommand(
                        pendingAsset.FileName,
                        pendingAsset.ContentType,
                        pendingAsset.ContentBytes.Length,
                        "agentOutput",
                        pendingAsset.Disposition,
                        content,
                        assetId),
                    cancellationToken).ConfigureAwait(false);
                createdAssets.Add(createdAsset);
                if (pendingAsset.SourcePath is { } createdPath)
                    viewAssets.TryAdd(createdPath, createdAsset);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                unavailable.Add(pendingAsset.FileName);
                GatewayFailureDiagnostics.Record(logger, "reply.output-asset", ex, sessionId);
            }
        }

        return createdAssets;
    }
}
