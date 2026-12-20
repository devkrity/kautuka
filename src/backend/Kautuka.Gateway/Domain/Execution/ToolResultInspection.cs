using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kautuka.Gateway.Domain.Execution;

/// <summary>Classifies live and saved tool results before the delivery step reads any files.</summary>
internal static class ToolResultInspection
{
    internal static object ReadSavedResult(string value)
    {
        try
        {
            return (object?)JsonNode.Parse(value) ?? value;
        }
        catch (JsonException)
        {
            return value;
        }
    }

    internal static bool IsFailureJson(string? json)
        => !string.IsNullOrWhiteSpace(json) && json.AsSpan().TrimStart().StartsWith("{", StringComparison.Ordinal)
            && IsReportedFailure(ReadSavedResult(json));

    internal static bool IsReportedFailure(object? raw)
    {
        if (raw is JsonElement element && element.ValueKind == JsonValueKind.Object)
            raw = JsonNode.Parse(element.GetRawText());
        return raw is JsonObject obj &&
            ((obj["is_error"] is JsonValue snake && snake.TryGetValue<bool>(out bool a) && a)
            || (obj["isError"] is JsonValue camel && camel.TryGetValue<bool>(out bool b) && b)
            || (obj["outcome"] is JsonValue outcome && outcome.TryGetValue<string>(out string? state)
                && state is "error" or "malformed" or "denied" or "expired"));
    }

    internal static bool MayDeliverOutput(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
            return element.EnumerateArray().Any(MayDeliverOutput);
        if (element.ValueKind != JsonValueKind.Object)
            return false;
        if ((element.TryGetProperty("name", out _) || element.TryGetProperty("fileName", out _))
            && (element.TryGetProperty("text", out _) || element.TryGetProperty("base64", out _)
                || element.TryGetProperty("base64Data", out _) || element.TryGetProperty("contentBase64", out _)))
            return true;
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (property.Name is "view" or "path" or "filePath" or "uri" || MayDeliverOutput(property.Value))
                return true;
        }
        return false;
    }
}
