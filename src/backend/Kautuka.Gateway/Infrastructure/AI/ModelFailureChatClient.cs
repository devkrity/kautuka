using System.Runtime.CompilerServices;

using Kautuka.Gateway.Domain.Observability;

using Microsoft.Extensions.AI;

namespace Kautuka.Gateway.Infrastructure.AI;

internal sealed class ModelFailureChatClient(IChatClient inner, ILogger logger, string model, bool captureMessageContent)
    : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> chatMessages,
        ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        try
        {
            return await base.GetResponseAsync(chatMessages, options, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            GatewayFailureDiagnostics.Record(logger, "model.call", error, model, captureMessageContent, LogLevel.Error);
            throw;
        }
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> chatMessages,
        ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        IAsyncEnumerator<ChatResponseUpdate> updates;
        try
        {
            updates = base.GetStreamingResponseAsync(chatMessages, options, cancellationToken).GetAsyncEnumerator(cancellationToken);
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            GatewayFailureDiagnostics.Record(logger, "model.call", error, model, captureMessageContent, LogLevel.Error);
            throw;
        }

        await using var lifetime = updates.ConfigureAwait(false);
        while (true)
        {
            bool hasUpdate;
            try
            {
                hasUpdate = await updates.MoveNextAsync().ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                GatewayFailureDiagnostics.Record(logger, "model.call", error, model, captureMessageContent, LogLevel.Error);
                throw;
            }

            if (!hasUpdate)
            {
                yield break;
            }
            yield return updates.Current;
        }
    }
}
