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

    [Theory]
    [InlineData("", false)]
    [InlineData("  ", false)]
    [InlineData("", true)]
    public async Task ABlankToolCallIdGetsItsOwnSavedApproval(string blank, bool hasIdentifiedSibling)
    {
        var model = new ExactApprovalModel([
            new(ChatRole.Assistant, hasIdentifiedSibling
                ? [ExactCall(blank, "expected"), ExactCall("identified", "denied")]
                : [ExactCall(blank, "expected")]),
        ]);
        var invoked = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var tool = new ApprovalRequiredAIFunction(AIFunctionFactory.Create((string key) =>
        {
            invoked.Enqueue(key);
            return key;
        }, "lookup"));
        var (host, session, _) = await StartChatAsync(new CompactionConfiguration(), model, tool);
        await using var fixture = host;
        var events = await SendTurnAsync(fixture.Services, session, "Make a call that needs approval.");
        Assert.Contains(events, item => item.EventType == NaradEventTypes.RunPaused);

        var approvals = fixture.Services.GetRequiredService<IGatewayApprovalStore>();
        var rows = approvals.ListBySession(session.Id);
        Assert.Equal(hasIdentifiedSibling ? 2 : 1, rows.Count);
        var generated = Assert.Single(rows, row => row.ToolCallId != "identified");
        Assert.False(string.IsNullOrWhiteSpace(generated.ToolCallId));
        Assert.Null(generated.Decision);
        Assert.Empty(invoked);

        await fixture.RestartAsync();
        approvals = fixture.Services.GetRequiredService<IGatewayApprovalStore>();
        Assert.Equal(generated.ToolCallId, approvals.GetById(generated.Id)?.ToolCallId);
        if (hasIdentifiedSibling)
        {
            var sibling = Assert.Single(rows, row => row.ToolCallId == "identified");
            Assert.True((await ResolveExactApprovalAsync(fixture.Services, session, sibling.Id, false)).ApprovalPackStillWaiting);
        }
        Assert.Equal(ThreadCommandStatus.Accepted, (await ResolveExactApprovalAsync(fixture.Services, session, generated.Id, true)).Status);
        var results = await model.ReceivedResults.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        await WaitForExactApprovalRunAsync(fixture.Services, generated.Id);
        Assert.Equal("expected", Assert.Single(invoked));
        Assert.Contains("expected", Assert.Single(results, result => result.CallId == generated.ToolCallId).Result?.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", " ")]
    [InlineData("same", "same")]
    public async Task AmbiguousToolCallIdsAreRefusedWithModelServerAdvice(string firstId, string secondId)
    {
        var model = new ExactApprovalModel([
            new(ChatRole.Assistant, [ExactCall(firstId, "first"), ExactCall(secondId, "second")]),
        ]);
        int calls = 0;
        var tool = new ApprovalRequiredAIFunction(AIFunctionFactory.Create((string key) =>
        {
            calls++;
            return key;
        }, "lookup"));
        var (host, session, _) = await StartChatAsync(new CompactionConfiguration(), model, tool);
        await using var fixture = host;

        var events = await SendTurnAsync(fixture.Services, session, "Use the tool twice.", expectFailure: true);
        Assert.Contains("sending distinct tool-call IDs",
            Assert.Single(events, item => item.EventType == NaradEventTypes.RunError).EventJson, StringComparison.Ordinal);
        Assert.Empty(fixture.Services.GetRequiredService<IGatewayApprovalStore>().ListBySession(session.Id));
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData(null, 3, false)]
    [InlineData(0, 0, false)]
    [InlineData(1, 1, false)]
    [InlineData(0, 0, true)]
    public async Task MalformedToolCallRetriesUseTheSavedRuntimeSetting(int? setting, int expectedRetries, bool includeValidCall)
    {
        var model = new ExactApprovalModel(Enumerable.Range(0, 5)
            .Select(index =>
            {
                FunctionCallContent malformed = FunctionCallContent.CreateFromParsedArguments("{bad", $"malformed-{index}", "lookup",
                    raw => JsonSerializer.Deserialize(raw, KautukaJsonContext.Default.DictionaryStringObject)!);
                return new ChatMessage(ChatRole.Assistant, includeValidCall
                    ? [new FunctionCallContent("valid", "lookup", new Dictionary<string, object?>()), malformed]
                    : [malformed]);
            }).ToArray());
        int calls = 0;
        var tool = new ApprovalRequiredAIFunction(AIFunctionFactory.Create(() => ++calls, "lookup"));
        var (host, session, token) = await StartChatAsync(new CompactionConfiguration(), model, tool);
        await using var fixture = host;
        const string settingsPath = "/api/settings/system";
        if (setting is { } retries)
        {
            using var saved = await fixture.SendJsonAsync(HttpMethod.Put, settingsPath,
                new { system = new { runtimeLimits = new { malformedToolCallRetries = retries } } }, token);
            await fixture.RestartAsync();
        }
        using var settings = await fixture.SendJsonAsync(HttpMethod.Get, settingsPath, null, token);
        Assert.Equal(expectedRetries, settings.RootElement.GetProperty("system").GetProperty("runtimeLimits")
            .GetProperty("malformedToolCallRetries").GetInt32());

        var events = await SendTurnAsync(fixture.Services, session, "Keep sending unreadable calls.", expectFailure: true);
        Assert.Contains("has no retries left", Assert.Single(events, item => item.EventType == NaradEventTypes.RunError).EventJson, StringComparison.Ordinal);
        Assert.Empty(fixture.Services.GetRequiredService<IGatewayApprovalStore>().ListBySession(session.Id));
        Assert.Equal(expectedRetries + 1, model.Requests);
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData(null, 3, null, false)]
    [InlineData(1, 1, null, false)]
    [InlineData(3, 1, 1, false)]
    [InlineData(1, 0, null, true)]
    public async Task MalformedRetriesStaySpentAcrossApprovalAndRestart(
        int? initialLimit, int retriesBeforePause, int? resumedLimit, bool malformedBesideApproval)
    {
        static FunctionCallContent Malformed(string id) => FunctionCallContent.CreateFromParsedArguments(
            "{bad", id, "lookup", raw => JsonSerializer.Deserialize(raw, KautukaJsonContext.Default.DictionaryStringObject)!);

        var replies = Enumerable.Range(0, retriesBeforePause)
            .Select(index => new ChatMessage(ChatRole.Assistant, [Malformed($"bad-before-{index}")])).ToList();
        FunctionCallContent approvedCall = ExactCall("valid-approval", "expected");
        replies.Add(new ChatMessage(ChatRole.Assistant,
            malformedBesideApproval ? [approvedCall, Malformed("bad-beside-approval")] : [approvedCall]));
        replies.Add(new ChatMessage(ChatRole.Assistant, [Malformed("bad-after-approval")]));
        var model = new ExactApprovalModel(replies);
        var invocations = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var tool = new ApprovalRequiredAIFunction(AIFunctionFactory.Create((string key) =>
        {
            invocations.Enqueue(key);
            return key;
        }, "lookup"));

        var (host, session, token) = await StartChatAsync(new CompactionConfiguration(), model, tool);
        await using var fixture = host;
        async Task SaveLimitAsync(int limit)
        {
            using var saved = await fixture.SendJsonAsync(HttpMethod.Put, "/api/settings/system",
                new { system = new { runtimeLimits = new { malformedToolCallRetries = limit } } }, token);
        }
        if (initialLimit is { } before)
        {
            await SaveLimitAsync(before);
        }

        var events = await SendTurnAsync(fixture.Services, session, "Use the lookup tool.");
        Assert.Contains(events, item => item.EventType == NaradEventTypes.RunPaused);
        Assert.Equal(retriesBeforePause + 1, model.Requests);
        Assert.Empty(invocations);
        var store = fixture.Services.GetRequiredService<IGatewayApprovalStore>();
        var pending = Assert.Single(store.ListBySession(session.Id));
        Assert.Equal("valid-approval", pending.ToolCallId);

        if (resumedLimit is { } after)
        {
            await SaveLimitAsync(after);
        }
        await fixture.RestartAsync();
        Assert.Equal(ThreadCommandStatus.Accepted,
            (await ResolveExactApprovalAsync(fixture.Services, session, pending.Id, true)).Status);
        await WaitForExactApprovalRunAsync(fixture.Services, pending.Id);

        var history = fixture.Services.GetRequiredService<IRuntimeEventHistoryReader>()
            .ReadSessionHistory(session.TargetId, session.Id);
        var failure = Assert.Single(history, item => item.EventType == NaradEventTypes.RunError);
        Assert.Equal(pending.RunId, failure.RunId);
        Assert.Equal("malformed_tool_call_retry_limit",
            NaradPersistedEventReader.ParseBody(failure).GetProperty("code").GetString());
        Assert.Equal(retriesBeforePause + 2, model.Requests);
        Assert.Equal("expected", Assert.Single(invocations));
        Assert.Single(fixture.Services.GetRequiredService<IGatewayApprovalStore>().ListBySession(session.Id));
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
        public int Requests => next;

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
