using Microsoft.Extensions.AI;

namespace Kautuka.Gateway.Infrastructure.AI;

internal sealed class GeminiDeveloperApiChatClient(IChatClient inner) : DelegatingChatClient(inner)
{
    public override Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> chatMessages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
        => base.GetResponseAsync(Prepare(chatMessages), options, cancellationToken);

    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> chatMessages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
        => base.GetStreamingResponseAsync(Prepare(chatMessages), options, cancellationToken);

    // A conversation can switch providers. Earlier unsigned reasoning is display
    // data, not an answer to send to Google. Keep signed parts and the full
    // current tool loop, including on approval continuation.
    internal static IReadOnlyList<ChatMessage> Prepare(IEnumerable<ChatMessage> messages)
    {
        var history = GeminiDeveloperApiDisplayName.Strip(messages);
        int lastUser = history.Count - 1;
        while (lastUser >= 0 && history[lastUser].Role != ChatRole.User) lastUser--;

        List<ChatMessage>? filtered = null;
        for (int i = 0; i < lastUser; i++)
        {
            var message = history[i];
            if (message.Role != ChatRole.Assistant || !message.Contents.Any(IsUnsigned))
            {
                filtered?.Add(message);
                continue;
            }

            filtered ??= [.. history.Take(i)];
            var copy = message.Clone();
            copy.RawRepresentation = null;
            copy.Contents = [.. message.Contents.Where(static part => !IsUnsigned(part))];
            if (copy.Contents.Any(static part => part is not TextContent text || !string.IsNullOrWhiteSpace(text.Text)))
                filtered.Add(copy);
        }

        if (filtered is null) return history;
        filtered.AddRange(history.Skip(lastUser));
        return filtered;

        static bool IsUnsigned(AIContent part) => part is TextReasoningContent { ProtectedData: null or "" };
    }
}
