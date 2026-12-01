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
    {
        long total = perMessageOverheadTokens;
        foreach (AIContent content in message.Contents)
        {
            total += content switch
            {
                TextContent text => EstimateTextTokens(text.Text),
                TextReasoningContent reasoning => EstimateTextTokens(reasoning.Text),
                FunctionCallContent call => (long)perToolCallOverheadTokens + EstimateTextTokens(call.Name)
                    + (call.Arguments?.Sum(argument => (long)EstimateTextTokens(argument.Key) + EstimateTextTokens(argument.Value?.ToString())) ?? 0),
                FunctionResultContent result => EstimateTextTokens(result.Result?.ToString()),
                DataContent data when data.MediaType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase)
                    => (long)settings.CompactionPdfPageTokens * EstimatePdfPages(data.Data.Span),
                DataContent data => EstimateMediaTokens(data.MediaType, settings),
                UriContent uri => EstimateMediaTokens(uri.MediaType, settings),
                HostedFileContent file => EstimateMediaTokens(file.MediaType, settings),
                _ => 0,
            };
        }
        return (int)Math.Min(int.MaxValue, total);
    }

    private static int EstimateMediaTokens(string? mediaType, MemorySettings settings)
        => string.Equals(mediaType, "application/pdf", StringComparison.OrdinalIgnoreCase)
            ? settings.CompactionPdfPageTokens
            : settings.CompactionImageTokens;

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

    public static int EstimateUserMessageTokens(string? messageContent)
        => perMessageOverheadTokens + EstimateTextTokens(messageContent);

    public static int EstimateTextTokens(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? 0
            : Math.Max(1, (int)((Encoding.UTF8.GetByteCount(value) + 3L) / 4));
}
