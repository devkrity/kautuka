using System.Globalization;
using System.Text;
using System.Text.Json;

using System.Text.RegularExpressions;



using Microsoft.Extensions.AI;

namespace Kautuka.Gateway.Infrastructure.AI.ProviderPathPolicy;

internal sealed partial class ProviderPathTelemetryChatClient
{
    private async Task<ChatResponse> RunPromptedJsonGetResponseAsync(
        IEnumerable<ChatMessage> originalMessages,
        ChatOptions original,
        CancellationToken ct)
    {
        // Translate provider output into MAF's tool-call protocol. MAF and Gateway own
        // approval, invocation, journaling and continuation for every tool call.
        ChatOptions strippedOptions = original.Clone();
        strippedOptions.Tools = null;
        strippedOptions.ToolMode = null;
        List<ChatMessage> messages = BuildMessagesWithToolSchema(originalMessages, original.Tools?.ToArray());
        usageCaptureAccessor.RecordProviderRequestStarted();
        ChatResponse response = await base.GetResponseAsync(messages, strippedOptions, ct).ConfigureAwait(false);
        if (response.Messages.SelectMany(static message => message.Contents).Any())
            usageCaptureAccessor.RecordFirstModelOutput(DateTimeOffset.UtcNow);

        string text = response.Text?.Trim() ?? string.Empty;
        if (TryParseJsonToolCall(text, out string? toolName, out JsonElement toolArgs) && toolName is not null)
        {
            if (!(original.Tools ?? []).OfType<AIFunction>().Any(tool => string.Equals(tool.Name, toolName, StringComparison.Ordinal)))
                return new ChatResponse(new ChatMessage(ChatRole.Assistant, "The requested tool is unavailable."));

            var arguments = toolArgs.ValueKind == JsonValueKind.Object
                ? toolArgs.EnumerateObject().ToDictionary(property => property.Name, property => (object?)property.Value.Clone())
                : [];
            return new ChatResponse(new ChatMessage(ChatRole.Assistant,
                [new FunctionCallContent(Guid.NewGuid().ToString("N"), toolName, arguments)]))
            {
                Usage = response.Usage,
            };
        }

        // Reasoning is never an executable request or a substitute user-facing reply.
        return string.IsNullOrWhiteSpace(text)
            ? new ChatResponse(new ChatMessage(ChatRole.Assistant, "I couldn't determine an action to take. Please clarify your request.")) { Usage = response.Usage }
            : response;
    }

    private static List<ChatMessage> BuildMessagesWithToolSchema(
        IEnumerable<ChatMessage> original,
        IReadOnlyList<AITool>? tools)
    {
        var schema = new StringBuilder();
        schema.AppendLine("You have access to the following tools. When you need to use a tool, respond ONLY with a JSON object in this exact format (no other text):");
        schema.AppendLine("{\"tool\":\"<tool_name>\",\"arguments\":{\"<param_name>\":\"<value>\",...}}");
        schema.AppendLine("Do NOT include any prose before or after the JSON. After receiving the tool result, continue with your task or provide a final answer as plain text.");
        schema.AppendLine("Available tools:");
        foreach (AITool tool in tools ?? [])
        {
            schema.AppendLine(CultureInfo.InvariantCulture, $"- {tool.Name}: {tool.Description}");
            if (tool is AIFunction func)
            {
                AppendParameterSchema(schema, func.JsonSchema);
            }
        }

        var messages = original.ToList();
        int sysIdx = messages.FindIndex(m => m.Role == ChatRole.System);
        if (sysIdx >= 0)
        {
            string existing = messages[sysIdx].Text ?? string.Empty;
            messages[sysIdx] = new ChatMessage(ChatRole.System, $"{existing}\n\n{schema}");
        }
        else
        {
            messages.Insert(0, new ChatMessage(ChatRole.System, schema.ToString()));
        }

        return messages;
    }

    private static void AppendParameterSchema(StringBuilder sb, JsonElement jsonSchema)
    {
        if (jsonSchema.ValueKind != JsonValueKind.Object) return;
        if (!jsonSchema.TryGetProperty("properties", out JsonElement props)
            || props.ValueKind != JsonValueKind.Object) return;

        HashSet<string> required = [];
        if (jsonSchema.TryGetProperty("required", out JsonElement req) && req.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement r in req.EnumerateArray())
            {
                if (r.GetString() is string s) required.Add(s);
            }
        }

        foreach (JsonProperty prop in props.EnumerateObject())
        {
            string typeName = "string";
            string desc = string.Empty;
            if (prop.Value.ValueKind == JsonValueKind.Object)
            {
                if (prop.Value.TryGetProperty("type", out JsonElement typeEl))
                    typeName = typeEl.GetString() ?? "string";
                if (prop.Value.TryGetProperty("description", out JsonElement descEl))
                    desc = descEl.GetString() ?? string.Empty;
            }
            string req2 = required.Contains(prop.Name) ? ", required" : ", optional";
            string descPart = string.IsNullOrWhiteSpace(desc) ? string.Empty : $": {desc}";
            sb.AppendLine(CultureInfo.InvariantCulture, $"    - {prop.Name} ({typeName}{req2}){descPart}");
        }
    }

    private static bool TryParseJsonToolCall(string text, out string? toolName, out JsonElement arguments)
    {
        toolName = null;
        arguments = default;

        if (string.IsNullOrWhiteSpace(text)) return false;

        string json = text;
        Match fence = Regex.Match(text, @"```(?:json)?\s*([\s\S]*?)\s*```", RegexOptions.IgnoreCase);
        if (fence.Success)
            json = fence.Groups[1].Value.Trim();

        json = Regex.Replace(json,
            @"<[|/]*tool_call[|/]*>",
            string.Empty,
            RegexOptions.IgnoreCase).Trim();

        if (json.Length == 0 || json[0] != '{')
        {
            Match jsonBlock = Regex.Match(json, @"(\{[\s\S]*\})", RegexOptions.RightToLeft);
            if (!jsonBlock.Success) return false;
            json = jsonBlock.Groups[1].Value.Trim();
        }

        if (json.Length == 0 || json[0] != '{') return false;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;

            string? name = null;
            foreach (string key in new[] { "tool", "name", "function" })
            {
                if (root.TryGetProperty(key, out JsonElement keyEl) && keyEl.ValueKind == JsonValueKind.String)
                {
                    name = keyEl.GetString();
                    if (!string.IsNullOrWhiteSpace(name)) break;
                }
            }

            if (string.IsNullOrWhiteSpace(name)) return false;

            toolName = name;
            arguments = default;
            foreach (string key in new[] { "arguments", "parameters", "params", "input" })
            {
                if (root.TryGetProperty(key, out JsonElement argsEl) && argsEl.ValueKind == JsonValueKind.Object)
                {
                    arguments = argsEl.Clone();
                    break;
                }
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
