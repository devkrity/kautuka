using System.Runtime.CompilerServices;

using Kautuka.Gateway.Domain.Execution;

using Microsoft.Extensions.AI;

namespace Kautuka.Gateway.Infrastructure.AI;

/// <summary>Validates model call identities and routes malformed arguments to the packed continuation.</summary>
internal sealed class MalformedToolCallChatClient(IChatClient inner) : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        ChatResponse response = await base.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
        PrepareToolCalls(response.Messages.Select(static message => message.Contents));
        return response;
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        List<ChatResponseUpdate>? toolUpdates = null;
        await foreach (ChatResponseUpdate update in base.GetStreamingResponseAsync(messages, options, cancellationToken).ConfigureAwait(false))
        {
            if (toolUpdates is null && !update.Contents.Any(static content =>
                content is FunctionCallContent
                    || content is FunctionResultContent result && string.IsNullOrWhiteSpace(result.CallId)))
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

        PrepareToolCalls(toolUpdates.Select(static update => update.Contents));
        foreach (ChatResponseUpdate update in toolUpdates)
        {
            yield return update;
        }
    }

    private static void PrepareToolCalls(IEnumerable<IList<AIContent>> contents)
    {
        var batches = contents.ToList();
        var items = batches.SelectMany(static batch => batch).ToList();
        var completed = items.OfType<FunctionResultContent>().Select(static result => result.CallId)
            .ToHashSet(StringComparer.Ordinal);
        FunctionResultContent[] unidentifiedResults = [.. items.OfType<FunctionResultContent>()
            .Where(static result => string.IsNullOrWhiteSpace(result.CallId))];
        var callIds = new HashSet<string>(StringComparer.Ordinal);
        FunctionCallContent? unidentifiedCall = null;
        foreach (FunctionCallContent call in items.OfType<FunctionCallContent>())
        {
            if (string.IsNullOrWhiteSpace(call.CallId))
            {
                if (call.InformationalOnly && unidentifiedResults.Length == 0)
                {
                    continue;
                }
                if (unidentifiedCall is not null || unidentifiedResults.Length > 1)
                {
                    throw AmbiguousCalls();
                }
                unidentifiedCall = call;
            }
            else if (!call.InformationalOnly && !callIds.Add(call.CallId))
            {
                throw AmbiguousCalls();
            }
        }

        if (unidentifiedCall is not null)
        {
            string callId = $"call_{Guid.NewGuid():N}";
            var replacement = new FunctionCallContent(callId, unidentifiedCall.Name, unidentifiedCall.Arguments)
            {
                Exception = unidentifiedCall.Exception,
                InformationalOnly = unidentifiedCall.InformationalOnly,
                AdditionalProperties = unidentifiedCall.AdditionalProperties,
                RawRepresentation = unidentifiedCall.RawRepresentation,
            };
            FunctionResultContent? unidentifiedResult = unidentifiedResults.Length == 1 ? unidentifiedResults[0] : null;
            foreach (IList<AIContent> batch in batches)
            {
                for (int i = 0; i < batch.Count; i++)
                {
                    if (ReferenceEquals(batch[i], unidentifiedCall))
                    {
                        batch[i] = replacement;
                    }
                    else if (unidentifiedResult is not null && ReferenceEquals(batch[i], unidentifiedResult))
                    {
                        batch[i] = new FunctionResultContent(callId, unidentifiedResult.Result)
                        {
                            Exception = unidentifiedResult.Exception,
                            AdditionalProperties = unidentifiedResult.AdditionalProperties,
                            RawRepresentation = unidentifiedResult.RawRepresentation,
                        };
                    }
                }
            }
            if (unidentifiedResult is not null)
            {
                completed.Add(callId);
            }
        }

        bool IsPending(FunctionCallContent call)
            => !call.InformationalOnly && !completed.Contains(call.CallId);

        if (!batches.SelectMany(static batch => batch).OfType<FunctionCallContent>()
            .Any(call => IsPending(call) && call.Exception is not null))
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

    private static ModelToolCallException AmbiguousCalls()
        => new("ambiguous_tool_call_ids", "Your model server isn't sending distinct tool-call IDs, so the helper can't tell these calls apart. Turn off several tool requests per reply in Tasks and approvals settings, then retry your message.");
}
