using System.Text.Json;

namespace Kautuka.Manager.Protos;

public static class McpToolArguments
{
    public static Dictionary<string, object?> Parse(string toolInputJson)
    {
        using var document = JsonDocument.Parse(toolInputJson);
        var element = document.RootElement;
        if (element.ValueKind != JsonValueKind.Object)
            throw new JsonException("MCP tool arguments must be a JSON object.");
        var dictionary = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!dictionary.TryAdd(property.Name, property.Value.ValueKind switch
            {
                JsonValueKind.Object or JsonValueKind.Array => property.Value.Clone(),
                JsonValueKind.String => property.Value.GetString(),
                JsonValueKind.Number => property.Value.TryGetInt64(out long integer) ? (object)integer : property.Value.GetDouble(),
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Null => null,
                _ => null,
            })) throw new JsonException("Duplicate MCP argument name.");
        }

        return dictionary;
    }
}
