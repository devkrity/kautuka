using System.Runtime.CompilerServices;
using System.Text.Json;

using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Hitl;
using Kautuka.Gateway.Domain.Stores;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Kautuka.IntegrationTests;

public sealed partial class NativeToolApprovalTests
{
    [Theory]
    [InlineData(true, "browser")]
    [InlineData(false, "browser")]
    [InlineData(true, "channel")]
    [InlineData(false, "channel")]
    public async Task AnswersSettleOnlyTheirOwnCallInTheSameToolPack(bool approveFirst, string sourceName)
    {
        var model = new ExactApprovalModel([
            new(ChatRole.Assistant, [ExactCall("call-one", "keep"), ExactCall("call-two", "deny")]),
        ]);
        var invoked = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var tool = new ApprovalRequiredAIFunction(AIFunctionFactory.Create((string key) =>
        {
            invoked.Enqueue(key);
            return $"ran {key}";
        }, "lookup"));
        var (host, session, _) = await StartChatAsync(new CompactionConfiguration(), model, tool);
        await using var fixture = host;
        var events = await SendTurnAsync(fixture.Services, session, "Make both calls.");
        Assert.Contains(events, evt => evt.EventType == NaradEventTypes.RunPaused);

        var store = fixture.Services.GetRequiredService<IGatewayApprovalStore>();
        var rows = store.ListPending(session.OwnerUserId, false).ToDictionary(request => request.ToolCallId, StringComparer.Ordinal);
        Assert.Equal(2, rows.Count);
        string approve = rows["call-one"].Id;
        string deny = rows["call-two"].Id;
        string first = approveFirst ? approve : deny;
        string second = approveFirst ? deny : approve;
        HitlResolutionSource source = sourceName == "browser" ? HitlResolutionSource.Browser : HitlResolutionSource.ChannelCallback;
        var firstAnswer = await ResolveExactApprovalAsync(fixture.Services, session, first, approveFirst, source);
        Assert.Equal(ThreadCommandStatus.Accepted, firstAnswer.Status);
        Assert.True(firstAnswer.ApprovalPackStillWaiting);
        Assert.Equal(second, Assert.Single(store.ListPending(session.OwnerUserId, false)).Id);
        Assert.Empty(invoked);
        Assert.False(model.ReceivedResults.IsCompleted);

        var lastAnswer = await ResolveExactApprovalAsync(fixture.Services, session, second, !approveFirst, source);
        Assert.Equal(ThreadCommandStatus.Accepted, lastAnswer.Status);
        Assert.False(lastAnswer.ApprovalPackStillWaiting);
        var results = await model.ReceivedResults.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        await WaitForExactApprovalRunAsync(fixture.Services, second);
        Assert.Equal("keep", Assert.Single(invoked));
        Assert.Contains("ran keep", Assert.Single(results, result => result.CallId == "call-one").Result?.ToString(), StringComparison.Ordinal);
        Assert.Contains("denied", Assert.Single(results, result => result.CallId == "call-two").Result?.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ThreadCommandStatus.AlreadyApplied, (await ResolveExactApprovalAsync(fixture.Services, session, approve, true, source)).Status);
        Assert.Single(invoked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MalformedCallGivesTheModelAnErrorAndCreatesNoApproval(bool hasSibling)
    {
        FunctionCallContent malformed = FunctionCallContent.CreateFromParsedArguments(
            "{bad", "call-bad", "lookup",
            raw => JsonSerializer.Deserialize(raw, KautukaJsonContext.Default.DictionaryStringObject)!);
        Assert.NotNull(malformed.Exception);
        var model = new ExactApprovalModel([
            new(ChatRole.Assistant, hasSibling ? [malformed, ExactCall("call-sibling", "valid")] : [malformed]),
            new(ChatRole.Assistant, [ExactCall("call-corrected", "corrected")]),
        ]);
        var invoked = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var tool = new ApprovalRequiredAIFunction(AIFunctionFactory.Create((string key = "unexpected default") =>
        {
            invoked.Enqueue(key);
            return $"ran {key}";
        }, "lookup"));
        var (host, session, _) = await StartChatAsync(new CompactionConfiguration(), model, tool);
        await using var fixture = host;

        await SendTurnAsync(fixture.Services, session, "Handle an unreadable call.");
        var store = fixture.Services.GetRequiredService<IGatewayApprovalStore>();
        if (hasSibling)
        {
            var valid = Assert.Single(store.ListBySession(session.Id));
            Assert.Equal("call-sibling", valid.ToolCallId);
            Assert.Empty(invoked);
            // The malformed result must survive the same restart as the valid approval.
            await fixture.RestartAsync();
            store = fixture.Services.GetRequiredService<IGatewayApprovalStore>();
            Assert.Equal(ThreadCommandStatus.Accepted, (await ResolveExactApprovalAsync(fixture.Services, session, valid.Id, true)).Status);
        }

        var results = await model.ReceivedResults.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Contains("arguments were malformed", Assert.Single(results, result => result.CallId == "call-bad").Result?.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(store.ListBySession(session.Id), row => row.ToolCallId == "call-bad");
        Assert.Equal(hasSibling ? new[] { "valid" } : Array.Empty<string>(), invoked.ToArray());
        var corrected = await WaitForExactPendingApprovalAsync(fixture.Services, store, session, "call-corrected");
        Assert.Equal(ThreadCommandStatus.Accepted, (await ResolveExactApprovalAsync(fixture.Services, session, corrected.Id, true)).Status);
        await WaitForExactApprovalRunAsync(fixture.Services, corrected.Id);
        Assert.Equal(hasSibling ? new[] { "valid", "corrected" } : ["corrected"], invoked.ToArray());
    }

    private static FunctionCallContent ExactCall(string callId, string key)
        => new(callId, "lookup", new Dictionary<string, object?> { ["key"] = key });

    private static ValueTask<ThreadCommandResult> ResolveExactApprovalAsync(
        IServiceProvider services, GatewaySession session, string requestId, bool approved,
        HitlResolutionSource source = HitlResolutionSource.ChannelCallback)
        => services.GetRequiredService<IThreadCommandService>().ResolveInterruptAsync(
            new ResolveThreadInterruptCommand(requestId, approved ? "approve" : "deny", null,
                session.OwnerUserId, session.OwnerUserId, ExpectedRevision: null, source,
                OriginatingChannelType: source is HitlResolutionSource.ChannelCallback ? "telegram" : null),
            TestContext.Current.CancellationToken);

    private static async Task WaitForExactApprovalRunAsync(IServiceProvider services, string requestId)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var waits = services.GetRequiredService<IRunWaitStateStore>();
        while (waits.GetActiveByCorrelationId(requestId) is not null)
        {
            await Task.Delay(25, timeout.Token);
        }
    }

    private static async Task<GatewayToolApprovalRequest> WaitForExactPendingApprovalAsync(
        IServiceProvider services, IGatewayApprovalStore store, GatewaySession session, string toolCallId)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (true)
        {
            var pending = store.ListPending(session.OwnerUserId, false).SingleOrDefault(row => row.ToolCallId == toolCallId);
            if (pending is not null && services.GetRequiredService<IRunWaitStateStore>().GetActiveByCorrelationId(pending.Id) is not null)
            {
                return pending;
            }
            await Task.Delay(25, timeout.Token);
        }
    }

    private sealed class ExactApprovalModel(IReadOnlyList<ChatMessage> replies) : IChatClient
    {
        private int next;
        private readonly TaskCompletionSource<IReadOnlyList<FunctionResultContent>> receivedResults =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IReadOnlyList<FunctionResultContent>> ReceivedResults => receivedResults.Task;

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var results = messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>().ToArray();
            if (results.Length > 0)
            {
                receivedResults.TrySetResult(results);
            }
            int index = next++;
            return Task.FromResult(new ChatResponse(index < replies.Count ? replies[index] : new ChatMessage(ChatRole.Assistant, "Done.")));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var update in (await GetResponseAsync(messages, options, cancellationToken)).ToChatResponseUpdates())
            {
                yield return update;
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
