using System.Text.Json;
using System.Text.Json.Nodes;

using Narad.Contracts;

namespace Kautuka.Gateway.Domain.Execution;

internal static class AgentExecutionNaradToolBodies
{
    public static JsonElement? ViewOpened(GatewayChatViewOpened opened)
    {
        if (JsonNode.Parse(opened.ViewJson) is not JsonObject model)
            return null;

        string viewId = model["viewId"]?.GetValue<string>() ?? opened.EventId ?? Guid.NewGuid().ToString("N")[..12];
        model["toolCallId"] = opened.ToolCallId;
        var body = new JsonObject
        {
            ["viewId"] = viewId,
            ["model"] = model,
        };
        return JsonSerializer.SerializeToElement(body, KautukaJsonContext.Default.JsonObject);
    }

    public static JsonElement ToolCallStarted(GatewayChatToolCall toolCall)
    {
        JsonElement args = string.IsNullOrWhiteSpace(toolCall.ArgumentsJson)
            ? JsonSerializer.SerializeToElement(new JsonObject(), KautukaJsonContext.Default.JsonObject)
            : JsonDocument.Parse(toolCall.ArgumentsJson).RootElement;
        string executor = string.Equals(toolCall.ActionKind, "client", StringComparison.OrdinalIgnoreCase)
            ? "client"
            : "backend";
        return NaradEventBodies.ToolCallStarted(toolCall.ToolCallId, toolCall.ToolName, args, executor);
    }

    public static JsonElement ToolCallFinished(
        string toolCallId,
        string outcome,
        string? resultJson = null,
        string? toolName = null,
        string? code = null,
        string? message = null,
        bool fileDelivered = false)
    {
        _ = toolName;
        JsonElement? response = null;
        if (!string.IsNullOrWhiteSpace(resultJson))
        {
            try
            {
                response = JsonDocument.Parse(resultJson).RootElement;
            }
            catch (JsonException)
            {
                // A view tool journals the content text. That text is the result, and it is
                // often a filename or a document, not a JSON value.
                response = JsonDocument.Parse(JsonValue.Create(resultJson)!.ToJsonString()).RootElement;
            }
        }

        JsonElement body = NaradEventBodies.ToolCallFinished(toolCallId, outcome, response, code, message);
        if (!fileDelivered)
        {
            return body;
        }

        // Keep the Gateway receipt outside the tool-controlled response.
        var receipt = JsonObject.Create(body)!;
        receipt["fileDelivered"] = true;
        return JsonSerializer.SerializeToElement(receipt, KautukaJsonContext.Default.JsonObject);
    }
}
