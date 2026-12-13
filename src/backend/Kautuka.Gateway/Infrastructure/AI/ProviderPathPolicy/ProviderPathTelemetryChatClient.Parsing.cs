using System.Text.Json;
using System.Text.RegularExpressions;

using Microsoft.Extensions.AI;

namespace Kautuka.Gateway.Infrastructure.AI.ProviderPathPolicy;

internal sealed partial class ProviderPathTelemetryChatClient
{
    private static ChatResponse PromoteReasoningToText(ChatResponse response)
    {
        var promoted = new List<ChatMessage>();
        foreach (ChatMessage msg in response.Messages)
        {
            var newContents = new List<AIContent>();
            foreach (AIContent content in msg.Contents)
            {
                if (content is TextReasoningContent rc && !string.IsNullOrWhiteSpace(rc.Text))
                    newContents.Add(new TextContent(rc.Text));
                else
                    newContents.Add(content);
            }

            promoted.Add(new ChatMessage(msg.Role, newContents));
        }

        return new ChatResponse(promoted)
        {
            FinishReason = response.FinishReason,
            ModelId = response.ModelId,
            Usage = response.Usage,
        };
    }

    private static readonly Regex thinkingTagRegex = new(
        @"<(think|thinking|thought)[\s\S]*?</(think|thinking|thought)>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static bool IsAllTaggedReasoning(string text)
    {
        string remainder = thinkingTagRegex.Replace(text, string.Empty);
        return string.IsNullOrWhiteSpace(remainder);
    }

    internal static bool TryParseJson(string text, out JsonDocument? document)
    {
        document = null;
        if (string.IsNullOrWhiteSpace(text)) return false;

        string json = text;
        Match fence = Regex.Match(text, @"```(?:json)?\s*([\s\S]*?)\s*```", RegexOptions.IgnoreCase);
        if (fence.Success)
            json = fence.Groups[1].Value.Trim();

        if (json.Length == 0 || json[0] == '<') return false;

        try
        {
            document = JsonDocument.Parse(json);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

internal static partial class ProviderPathTelemetryChatClientLog
{
    [LoggerMessage(EventId = 3, Level = LogLevel.Debug, Message = "ProviderPathTelemetry: promoting reasoning-only output ({Len} chars) to text on path {Key}")]
    public static partial void PromotingReasoningOnlyOutput(ILogger logger, int len, string key);

}
