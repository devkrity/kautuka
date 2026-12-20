using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Execution;

using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace Kautuka.Gateway.Infrastructure.Agents;

/// <summary>
/// MAF session JSON helpers for Native AOT.
/// </summary>
/// <remarks>
/// MAF 1.28 uses <see cref="AgentRequestMessageSourceAttribution"/> in the message's
/// <c>AdditionalProperties["_attribution"]</c> to track its source during the run.
/// The options used by MAF's in-memory history provider,
/// <see cref="AgentAbstractionsJsonUtilities.DefaultOptions"/>, are read-only. Their
/// source-generated resolvers lack metadata for that value, and Native AOT does not
/// use the reflection resolver. Remove the run-scoped tag before saving history.
/// </remarks>
internal static class MafSessionJson
{
    internal static JsonElement PrepareHistoryForReplay(JsonElement state)
    {
        if (!MafSessionStore.TryGetHistory(state, out JsonElement saved)) return state;
        var seen = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var edits = new Dictionary<int, JsonNode?>();
        int index = -1;
        foreach (JsonElement message in saved.EnumerateArray())
        {
            index++;
            if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("role", out var role)
                || !message.TryGetProperty("contents", out var contents) || contents.ValueKind != JsonValueKind.Array) continue;
            string? kind = role.ToString();
            if (kind == "assistant" && message.TryGetProperty("messageId", out var key) && key.ValueKind == JsonValueKind.String
                && key.GetString() is { Length: > 0 } id && !seen.TryAdd(id, message) && JsonElement.DeepEquals(seen[id], message))
            {
                edits[index] = null;
                continue;
            }
            if (kind is not ("assistant" or "tool")) continue;
            var copy = JsonNode.Parse(message.GetRawText())!.AsObject();
            var blocks = copy["contents"]!.AsArray();
            if (kind == "tool")
            {
                bool changed = false;
                foreach (var item in blocks.OfType<JsonObject>())
                {
                    if (item["$type"]?.ToString() != "functionResult" || item["result"] is not JsonObject result
                        || result["content"] is not JsonArray content) continue;
                    foreach (var block in content.OfType<JsonObject>())
                    {
                        if (block["type"]?.ToString() != "resource" || block["fileName"] is not JsonValue) continue;
                        changed |= block.Remove("contentBase64");
                        changed |= block.Remove("base64Data");
                        changed |= block.Remove("base64");
                    }
                }
                if (changed) edits[index] = copy;
                continue;
            }
            // Keep signed or provider-specific reasoning untouched. For native plaintext
            // echoes the identical diagnostic text must not be replayed as an answer.
            var plain = blocks.OfType<JsonObject>().Where(block => block.Count == 2
                && block["$type"]?.ToString() == "reasoning" && block["text"] is JsonValue).ToArray();
            if (plain.Length == 0) continue;
            var echoes = blocks.OfType<JsonObject>().Where(block => block["$type"]?.ToString() == "text"
                && plain.Any(reason => ChatReasoningEcho.IsNativeReasoningEcho(block["text"]?.ToString() ?? "", reason["text"]!.ToString()))).ToArray();
            if (echoes.Length == 0) continue;
            foreach (var echo in echoes) blocks.Remove(echo);
            edits[index] = blocks.All(block => plain.Contains(block)) ? null : copy;
        }
        if (edits.Count == 0) return state;
        var resultState = JsonNode.Parse(state.GetRawText())!;
        var messages = resultState["stateBag"]!["InMemoryChatHistoryProvider"]!["messages"]!.AsArray();
        foreach (var (position, replacement) in edits.OrderByDescending(pair => pair.Key))
        {
            if (replacement is null) messages.RemoveAt(position);
            else messages[position] = replacement;
        }
        using var json = JsonDocument.Parse(resultState.ToJsonString());
        return json.RootElement.Clone();
    }

    /// <summary>
    /// Clears run-scoped <c>_attribution</c> tags that MAF cannot AOT-serialize.
    /// </summary>
    public static void StripAgentRequestMessageAttributions(IEnumerable<ChatMessage> messages)
    {
        foreach (ChatMessage message in messages)
        {
            message.AdditionalProperties?.Remove(AgentRequestMessageSourceAttribution.AdditionalPropertiesKey);
        }
    }
}
