using System.Runtime.CompilerServices;
using System.Text;

using Kautuka.Gateway.Domain.Usage;

using Microsoft.Extensions.AI;

namespace Kautuka.Gateway.Infrastructure.AI.ProviderPathPolicy;

internal sealed partial class ProviderPathTelemetryChatClient : DelegatingChatClient
{
    private readonly ProviderPathKey pathKey;
    private readonly IProviderPathObservationStore store;
    private readonly IProviderPathPolicyResolver resolver;
    private readonly IGatewayUsageCaptureAccessor usageCaptureAccessor;
    private readonly ILogger<ProviderPathTelemetryChatClient> logger;
    private readonly string pathStoreKey;
    private ProviderPathEffectiveMode? cachedMode;

    public ProviderPathTelemetryChatClient(
        IChatClient innerClient,
        ProviderPathKey pathKey,
        IProviderPathObservationStore store,
        IProviderPathPolicyResolver resolver,
        IGatewayUsageCaptureAccessor usageCaptureAccessor,
        ILogger<ProviderPathTelemetryChatClient> logger)
        : base(innerClient)
    {
        this.pathKey = pathKey;
        this.store = store;
        this.resolver = resolver;
        this.usageCaptureAccessor = usageCaptureAccessor;
        this.logger = logger;
        pathStoreKey = pathKey.ToStoreKey();
    }

    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> chatMessages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ProviderPathEffectiveMode mode = await GetModeAsync(cancellationToken).ConfigureAwait(false);

        bool hasTools = options?.Tools is { Count: > 0 };
        usageCaptureAccessor.RecordProviderRequestStarted();

        ChatOptions? effectiveOptions = options;

        if (effectiveOptions?.ResponseFormat == ChatResponseFormat.Json
            && mode.JsonMode == JsonCompatibilityMode.Relaxed)
        {
            ChatOptions relaxedOptions = effectiveOptions.Clone();
            relaxedOptions.ResponseFormat = ChatResponseFormat.Text;
            effectiveOptions = relaxedOptions;
        }

        ChatResponse response;
        try
        {
            response = await base.GetResponseAsync(chatMessages, effectiveOptions, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (hasTools && IsToolProtocolFailure(error))
        {
            if (await RecordToolFailureAsync(cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException(ToolFailureAdvice, error);
            throw;
        }
        if (response.Messages.SelectMany(static message => message.Contents).Any())
        {
            usageCaptureAccessor.RecordFirstModelOutput(DateTimeOffset.UtcNow);
        }

        if (hasTools)
        {
            bool toolCalled = response.Messages
                .SelectMany(static m => m.Contents)
                .OfType<FunctionCallContent>()
                .Any();

            if (toolCalled)
                await store.RecordNativeToolSuccessAsync(pathKey, cancellationToken).ConfigureAwait(false);
            else if (options?.ToolMode is RequiredChatToolMode)
                if (await RecordToolFailureAsync(cancellationToken).ConfigureAwait(false))
                    throw new InvalidOperationException(ToolFailureAdvice);
        }

        if (effectiveOptions?.ResponseFormat == ChatResponseFormat.Json)
        {
            string text = response.Text?.Trim() ?? string.Empty;
            if (TryParseJson(text, out _))
            {
                if (mode.JsonMode == JsonCompatibilityMode.Strict)
                    await store.RecordStrictJsonSuccessAsync(pathKey, cancellationToken).ConfigureAwait(false);
                else
                    await store.RecordRelaxedJsonSuccessAsync(pathKey, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await store.RecordJsonFailureAsync(pathKey, cancellationToken).ConfigureAwait(false);
            }
        }

        bool hasReasoning = response.Messages
            .SelectMany(static m => m.Contents)
            .OfType<TextReasoningContent>()
            .Any(static r => !string.IsNullOrWhiteSpace(r.Text));

        bool hasText = response.Messages
            .SelectMany(static m => m.Contents)
            .OfType<TextContent>()
            .Any(static t => !string.IsNullOrWhiteSpace(t.Text));

        if (hasReasoning && !hasText)
        {
            await store.RecordReasoningOnlyAsync(pathKey, cancellationToken).ConfigureAwait(false);

            if (mode.ReasoningMode == ReasoningCompatibilityMode.PromoteReasoningWhenEmpty)
            {
                response = PromoteReasoningToText(response);
            }
        }

        return response;
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> chatMessages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ProviderPathEffectiveMode mode = await GetModeAsync(cancellationToken).ConfigureAwait(false);

        bool hasTools = options?.Tools is { Count: > 0 };
        ChatOptions? effectiveOptions = options;
        if (effectiveOptions?.ResponseFormat == ChatResponseFormat.Json
            && mode.JsonMode == JsonCompatibilityMode.Relaxed)
        {
            ChatOptions relaxedOptions = effectiveOptions.Clone();
            relaxedOptions.ResponseFormat = ChatResponseFormat.Text;
            effectiveOptions = relaxedOptions;
        }

        var reasoningBuffer = new StringBuilder();
        var textBuffer = new StringBuilder();
        bool gotText = false;
        bool gotToolCall = false;
        bool firstOutputRecorded = false;

        usageCaptureAccessor.RecordProviderRequestStarted();

        IAsyncEnumerator<ChatResponseUpdate> updates = base.GetStreamingResponseAsync(chatMessages, effectiveOptions, cancellationToken)
            .GetAsyncEnumerator(cancellationToken);
        await using var updatesLifetime = updates.ConfigureAwait(false);
        while (true)
        {
            bool available;
            try { available = await updates.MoveNextAsync().ConfigureAwait(false); }
            catch (Exception error) when (hasTools && IsToolProtocolFailure(error))
            {
                if (await RecordToolFailureAsync(cancellationToken).ConfigureAwait(false))
                    throw new InvalidOperationException(ToolFailureAdvice, error);
                throw;
            }
            if (!available) break;
            ChatResponseUpdate update = updates.Current;
            if (!firstOutputRecorded && update.Contents.Count > 0)
            {
                firstOutputRecorded = true;
                usageCaptureAccessor.RecordFirstModelOutput(DateTimeOffset.UtcNow);
            }

            foreach (AIContent content in update.Contents)
            {
                if (content is TextReasoningContent reasoning && !string.IsNullOrWhiteSpace(reasoning.Text))
                {
                    if (reasoningBuffer.Length > 0) reasoningBuffer.Append('\n');
                    reasoningBuffer.Append(reasoning.Text);
                    continue;
                }

                if (content is FunctionCallContent)
                    gotToolCall = true;

                if (content is TextContent tc && !string.IsNullOrWhiteSpace(tc.Text))
                {
                    textBuffer.Append(tc.Text);
                    gotText = true;
                }
            }

            yield return update;
        }

        if (hasTools)
        {
            if (gotToolCall)
                await store.RecordNativeToolSuccessAsync(pathKey, cancellationToken).ConfigureAwait(false);
            else if (options?.ToolMode is RequiredChatToolMode)
                if (await RecordToolFailureAsync(cancellationToken).ConfigureAwait(false))
                    throw new InvalidOperationException(ToolFailureAdvice);
        }

        bool hadReasoning = reasoningBuffer.Length > 0;

        if (!hadReasoning && gotText && textBuffer.Length > 0 && IsAllTaggedReasoning(textBuffer.ToString()))
        {
            hadReasoning = true;
            gotText = false;
        }

        if (hadReasoning && !gotText)
        {
            await store.RecordReasoningOnlyAsync(pathKey, cancellationToken).ConfigureAwait(false);

            if (mode.ReasoningMode == ReasoningCompatibilityMode.PromoteReasoningWhenEmpty)
            {
                string promoted = reasoningBuffer.ToString();
                ProviderPathTelemetryChatClientLog.PromotingReasoningOnlyOutput(logger, promoted.Length, pathStoreKey);

                yield return new ChatResponseUpdate
                {
                    Contents = [new TextContent(promoted)],
                };
            }
        }
    }

    internal const string ToolFailureAdvice = "This model has repeatedly failed to use tools correctly. Choose another model for this helper that supports tool calling.";

    private static bool IsToolProtocolFailure(Exception error)
        => (error is NotSupportedException or System.Text.Json.JsonException
                || error is System.ClientModel.ClientResultException { Status: 400 or 422 }
                || error is HttpRequestException { StatusCode: System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.UnprocessableEntity })
            && (error.Message.Contains("tool", StringComparison.OrdinalIgnoreCase)
                || error.Message.Contains("function", StringComparison.OrdinalIgnoreCase));

    private async ValueTask<bool> RecordToolFailureAsync(CancellationToken ct)
    {
        await store.RecordNativeToolFailureAsync(pathKey, ct).ConfigureAwait(false);
        cachedMode = await resolver.ResolveAsync(pathKey, ct).ConfigureAwait(false);
        return cachedMode.ToolCallingUnreliable;
    }

    private async ValueTask<ProviderPathEffectiveMode> GetModeAsync(CancellationToken ct)
    {
        cachedMode ??= await resolver.ResolveAsync(pathKey, ct).ConfigureAwait(false);
        return cachedMode;
    }
}
