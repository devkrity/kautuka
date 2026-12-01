using System.Runtime.CompilerServices;

using Microsoft.Extensions.AI;

namespace Kautuka.Gateway.Infrastructure.AI;

/// <summary>Directs malformed model calls to the Gateway's packed continuation without invoking them.</summary>
internal sealed class MalformedToolCallChatClient(IChatClient inner) : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        ChatResponse response = await base.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
        RouteMalformedTurn(response.Messages.Select(static message => message.Contents));
        return response;
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        List<ChatResponseUpdate>? toolUpdates = null;
        await foreach (ChatResponseUpdate update in base.GetStreamingResponseAsync(messages, options, cancellationToken).ConfigureAwait(false))
        {
            if (toolUpdates is null && !update.Contents.Any(static content => content is FunctionCallContent))
            {
                yield return update;
                continue;
            }

            (toolUpdates ??= []).Add(update);
        }

        if (toolUpdates is null)
        {
            yield break;
        }

        RouteMalformedTurn(toolUpdates.Select(static update => update.Contents));
        foreach (ChatResponseUpdate update in toolUpdates)
        {
            yield return update;
        }
    }

    private static void RouteMalformedTurn(IEnumerable<IList<AIContent>> contents)
    {
        var batches = contents.ToList();
        var items = batches.SelectMany(static batch => batch).ToList();
        var completed = items.OfType<FunctionResultContent>().Select(static result => result.CallId)
            .ToHashSet(StringComparer.Ordinal);
        bool IsPending(FunctionCallContent call)
            => !call.InformationalOnly && !completed.Contains(call.CallId);

        var ids = new HashSet<string>(StringComparer.Ordinal);
        bool hasMalformedCall = false;
        foreach (FunctionCallContent call in items.OfType<FunctionCallContent>())
        {
            if (!IsPending(call))
            {
                continue;
            }
            if (string.IsNullOrWhiteSpace(call.CallId) || !ids.Add(call.CallId))
            {
                throw new InvalidOperationException("The model returned tool calls without distinct call IDs. Retry the message.");
            }
            hasMalformedCall |= call.Exception is not null;
        }

        if (!hasMalformedCall)
        {
            return;
        }

        // Park the other local calls together with the malformed one. Otherwise the invoker could
        // run those siblings and start another model turn before Gateway supplies the error result.
        foreach (IList<AIContent> batch in batches)
        {
            for (int i = 0; i < batch.Count; i++)
            {
                if (batch[i] is FunctionCallContent call && IsPending(call))
                {
                    batch[i] = new ToolApprovalRequestContent(Guid.NewGuid().ToString("N"), call);
                }
            }
        }
    }
}
