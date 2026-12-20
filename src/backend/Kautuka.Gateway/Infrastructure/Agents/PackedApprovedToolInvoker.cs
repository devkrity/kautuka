using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Sandbox;
using Kautuka.Gateway.Domain.Skills;
using Kautuka.NetworkAccess.Client;

using Microsoft.Extensions.AI;

using Kautuka.Gateway.Domain.Observability;

namespace Kautuka.Gateway.Infrastructure.Agents;

/// <summary>
/// Runs one packed tool after the human already decided. Unwraps approval wrappers so
/// the body executes; does not continue the model turn.
/// </summary>
internal sealed class PackedApprovedToolInvoker(
    IPlatformConfigurationProvider configProvider,
    IWorkspaceRuntimeTool workspaceTool,
    IAgentToolCatalog toolCatalog,
    IEffectiveSkillManifestResolver skillManifestResolver,
    ILogger<PackedApprovedToolInvoker> logger,
    GatewayState? state = null) : IPackedApprovedToolInvoker
{
    public async ValueTask<string> InvokeAsync(
        string agentId,
        string sessionId,
        string? userId,
        string toolName,
        string? argumentsJson,
        CancellationToken cancellationToken)
        => await InvokePinnedAsync(agentId, sessionId, userId, toolName, argumentsJson, null, cancellationToken).ConfigureAwait(false);

    public async ValueTask<string> InvokePinnedAsync(
        string agentId, string sessionId, string? userId, string toolName, string? argumentsJson,
        EffectiveToolingSnapshot? snapshot, CancellationToken cancellationToken, string? connectorId = null, string? approvalId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);

        using IDisposable failureCapture = GatewayFailureDiagnostics.BeginCapture(
            GatewayFailureDiagnostics.CaptureEnabled(state?.SystemSettings.CaptureMessageContent ?? false));
        AIFunction executable;
        AIFunctionArguments arguments;
        try
        {
            PlatformConfiguration config = configProvider.GetCurrent();
            AgentDefinition? agent = config.Agents.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, agentId, StringComparison.Ordinal));
            if (agent is null)
                throw new InvalidOperationException($"Agent '{agentId}' was not found for packed tool execution.");

            IReadOnlyList<EffectiveSkillManifestEntry> skillManifest = skillManifestResolver.Resolve(config, agent, userId);
            AgentToolContext toolContext = WorkspaceTooling.BuildAgentToolContext(
                workspaceTool, agent, agentId, sessionId, userId, stageTransitionId: null, effectiveSkillManifest: skillManifest);
            if (snapshot?.Definitions is null || string.IsNullOrWhiteSpace(snapshot.DefinitionsHash))
                throw new InvalidOperationException("This run has no saved tool definitions. Start a new run.");
            if (!snapshot.ToolNames.Contains(toolName, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException("This tool was not available when the run started. Start a new run.");
            AIFunction? match = await toolCatalog.BuildPinnedToolAsync(toolContext, snapshot.Definitions, snapshot.DefinitionsHash, toolName, connectorId, cancellationToken).ConfigureAwait(false);
            if (match is null)
            {
                PackedApprovedToolInvokerLog.ToolNotFound(logger, agentId, sessionId, toolName);
                return PackedToolApproval.CreateOutcomeResultJson(toolName, "error", $"Tool '{toolName}' was not found.");
            }

            executable = ConcurrencyLimitedAIFunction.UnwrapApprovalRequired(match);
            var savedArguments = PackedToolApproval.ReadSavedArguments(argumentsJson);
            arguments = savedArguments is null ? new AIFunctionArguments() : new AIFunctionArguments(savedArguments);
        }
        catch (JsonException ex)
        {
            GatewayFailureDiagnostics.Record(logger, "tool.approved.arguments", ex, toolName);
            return PackedToolApproval.CreateOutcomeResultJson(toolName, "malformed", PackedToolApproval.MalformedArgumentsMessage);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not NetworkAccessDeniedException)
        {
            GatewayFailureDiagnostics.Record(logger, "tool.approved", ex, toolName, level: LogLevel.Error);
            return PackedToolApproval.CreateOutcomeResultJson(toolName, "error", ex.Message);
        }
        try
        {
            object? result = await executable.InvokeAsync(arguments, cancellationToken).ConfigureAwait(false);
            if (approvalId is not null && result is JsonObject payload)
                Domain.Assets.ConnectorImageHandoff.HoldForApproval(payload, sessionId, userId, approvalId);
            return SerializeResult(result);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            GatewayFailureDiagnostics.Record(logger, "tool.approved", ex, toolName, level: LogLevel.Error);
            return PackedToolApproval.CreateOutcomeResultJson(toolName, "error", ex.Message);
        }
    }

    private static string SerializeResult(object? result)
    {
        if (result is null)
        {
            return "{}";
        }

        if (result is string text)
        {
            return new JsonObject { ["result"] = text }.ToJsonString();
        }

        if (result is JsonNode node)
        {
            return node.ToJsonString();
        }

        try
        {
            return JsonSerializer.Serialize(result, KautukaJsonContext.Default.Object);
        }
        catch (NotSupportedException)
        {
            return new JsonObject { ["result"] = result.ToString() }.ToJsonString();
        }
    }
}

internal static partial class PackedApprovedToolInvokerLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Packed tool {ToolName} was not found for agent {AgentId} session {SessionId}")]
    public static partial void ToolNotFound(ILogger logger, string agentId, string sessionId, string toolName);

}
