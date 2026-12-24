using System.Text;
using System.Text.RegularExpressions;

using Microsoft.Extensions.AI;

namespace Kautuka.Gateway.Domain.Sessions;

internal static partial class SessionContextEstimator
{
    private const int fixedPromptOverheadTokens = 512;
    private const int perMessageOverheadTokens = 24;
    private const int perToolCallOverheadTokens = 32;
    private const int perAssetOverheadTokens = 12;

    public static int EstimateTokens(IReadOnlyList<GatewayMessage> messages, int injectionTokenBudget)
    {
        int total = fixedPromptOverheadTokens + Math.Max(0, injectionTokenBudget);

        foreach (GatewayMessage message in messages)
        {
            total += perMessageOverheadTokens;
            total += EstimateTextTokens(message.Content);
            total += EstimateTextTokens(message.Thinking);

            if (message.ToolCalls is { Count: > 0 })
            {
                foreach (GatewayToolCall toolCall in message.ToolCalls)
                {
                    total += perToolCallOverheadTokens;
                    total += EstimateTextTokens(toolCall.ToolName);
                    total += EstimateTextTokens(toolCall.ArgumentsJson);
                    total += EstimateTextTokens(toolCall.ResultJson);
                }
            }

            if (message.Assets is { Count: > 0 })
            {
                total += message.Assets.Count * perAssetOverheadTokens;
                foreach (GatewayConversationAsset asset in message.Assets)
                {
                    total += EstimateTextTokens(asset.FileName);
                    total += EstimateTextTokens(asset.ContentType);
                }
            }
        }

        return total;
    }

    public static int EstimateMessageTokens(ChatMessage message, MemorySettings settings)
        => Measure([message]).Estimate(settings);

    public static SessionContextSize Measure(IEnumerable<ChatMessage> messages)
    {
        long text = 0, images = 0, pages = 0;
        foreach (ChatMessage message in messages)
        {
            text += perMessageOverheadTokens;
            foreach (AIContent content in message.Contents)
            {
                switch (content)
                {
                    case DataContent data when data.MediaType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase):
                        pages += EstimatePdfPages(data.Data.Span);
                        break;
                    case UriContent uri when string.Equals(uri.MediaType, "application/pdf", StringComparison.OrdinalIgnoreCase):
                    case HostedFileContent file when string.Equals(file.MediaType, "application/pdf", StringComparison.OrdinalIgnoreCase):
                        pages++;
                        break;
                    case DataContent or UriContent or HostedFileContent:
                        images++;
                        break;
                    case TextContent value: text += EstimateTextTokens(value.Text); break;
                    case TextReasoningContent reasoning: text += EstimateTextTokens(reasoning.Text); break;
                    case FunctionCallContent call:
                        text += perToolCallOverheadTokens + EstimateTextTokens(call.Name)
                            + (call.Arguments?.Sum(argument => (long)EstimateTextTokens(argument.Key) + EstimateTextTokens(argument.Value?.ToString())) ?? 0);
                        break;
                    case FunctionResultContent result: text += EstimateTextTokens(result.Result?.ToString()); break;
                }
            }
        }
        return new(text, images, pages);
    }

    // Common PDFs expose individual page dictionaries. Compressed or remote page trees
    // fall back to one page when the number is unavailable.
    private static int EstimatePdfPages(ReadOnlySpan<byte> bytes)
    {
        string pdf = Encoding.Latin1.GetString(bytes);
        int pages = 0;
        try
        {
            foreach (var _ in PdfPageMarkers().EnumerateMatches(pdf))
                pages++;
        }
        catch (RegexMatchTimeoutException)
        {
            // Keep a usable estimate for malformed or unusually large documents.
        }
        return Math.Max(1, pages);
    }

    [GeneratedRegex(@"/Type\s*/Page\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex PdfPageMarkers();

    public static int EstimateTools(IEnumerable<AITool>? tools)
        => tools?.OfType<AIFunction>().Sum(tool => EstimateTextTokens(tool.Name)
            + EstimateTextTokens(tool.Description) + EstimateTextTokens(tool.JsonSchema.GetRawText())) ?? 0;

    public static int EstimateTextTokens(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? 0
            : Math.Max(1, (int)((Encoding.UTF8.GetByteCount(value) + 3L) / 4));
}

internal readonly record struct SessionContextSize(long TextTokens, long ImageCount, long PdfPages)
{
    public int Estimate(MemorySettings settings, long prompt = 0)
        => (int)Math.Min(int.MaxValue, prompt + TextTokens + ImageCount * settings.CompactionImageTokens + PdfPages * settings.CompactionPdfPageTokens);
}
