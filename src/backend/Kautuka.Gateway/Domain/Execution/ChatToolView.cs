using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kautuka.Gateway.Domain.Execution;

internal static class ChatToolView
{
    // File delivery metadata belongs to the UI. Preserve the connector's text and
    // structured data in place so normal calls and serialized approvals agree.
    internal static string CompleteDelivery(JsonObject payload, JsonObject structured, JsonArray saved, string? error)
    {
        structured.Remove("view");
        structured.Remove("files");
        structured.Remove("fileReceipt");
        if (structured.Count == 0) payload.Remove("structured_content");
        payload.Remove("meta");
        payload["savedFiles"] = saved;
        if (error is not null)
        {
            payload["outcome"] = "error";
            payload["result"] = error;
        }
        return payload.ToJsonString();
    }

    internal static JsonObject? Take(object? rawResult, ref string? resultJson)
    {
        JsonObject? root = rawResult switch
        {
            JsonObject node => node,
            JsonNode node => node as JsonObject,
            JsonElement element when element.ValueKind == JsonValueKind.Object => JsonNode.Parse(element.GetRawText()) as JsonObject,
            _ => null,
        };
        if (root?["structured_content"] is not JsonObject structured || structured["view"] is not JsonObject view)
        {
            return null;
        }

        if (root["content"] is JsonArray content)
        {
            foreach (JsonNode? block in content)
            {
                if (block is JsonObject item && item["text"]?.GetValue<string>() is string text && !string.IsNullOrWhiteSpace(text))
                {
                    resultJson = text;
                    break;
                }
            }
        }

        return view;
    }
}
