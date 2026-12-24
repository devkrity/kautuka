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
            (IsTrue(obj["is_error"]) || IsTrue(obj["isError"])
            || (obj["outcome"] is JsonValue outcome && outcome.TryGetValue<string>(out string? state)
                && state is "error" or "malformed" or "denied" or "expired"));
    }

    // Only the connector's explicit MCP error text belongs in the journal.
    internal static string? ReportedErrorText(object? raw)
    {
        if (raw is JsonElement { ValueKind: JsonValueKind.Object } element)
            raw = JsonNode.Parse(element.GetRawText());
        if (raw is not JsonObject obj || obj["content"] is not JsonArray blocks
            || !IsTrue(obj["is_error"]) && !IsTrue(obj["isError"])) return null;
        foreach (var block in blocks.OfType<JsonObject>())
            if (block["type"] is JsonValue type && type.TryGetValue<string>(out var kind) && kind == "text"
                && block["text"] is JsonValue value && value.TryGetValue<string>(out var text)
                && !string.IsNullOrWhiteSpace(text))
                return text.Length <= 2048 ? text : text[..2047] + "…";
        return null;
    }

    private static bool IsTrue(JsonNode? node) => node is JsonValue v && v.TryGetValue<bool>(out bool flag) && flag;

    internal static bool MayDeliverOutput(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
            return element.EnumerateArray().Any(MayDeliverOutput);
        if (element.ValueKind != JsonValueKind.Object)
            return false;
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (property.Name is "view" or "artifacts" || MayDeliverOutput(property.Value))
                return true;
        }
        return false;
    }
}
