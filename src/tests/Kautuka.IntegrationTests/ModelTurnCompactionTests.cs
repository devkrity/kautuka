using Kautuka.Gateway.Domain.Execution;

using Microsoft.Extensions.AI;

namespace Kautuka.IntegrationTests;

public sealed class ModelTurnCompactionTests
{
    [Fact]
    public async Task ProviderUsageAndConfiguredThresholdControlParallelExchangeReduction()
    {
        var ct = TestContext.Current.CancellationToken;
        var policy = new ModelTurnCompaction(new(32768, 90), new());
        ChatMessage[] input =
        [
            new(ChatRole.User, "add arithmetic"),
            new(ChatRole.Assistant, [new FunctionCallContent("a", "read"), new FunctionCallContent("b", "list")]),
            new(ChatRole.Tool, [new FunctionResultContent("a", new string('x', 16000)), new FunctionResultContent("b", "private")]),
            new(ChatRole.Assistant, [new FunctionCallContent("c", "save")]),
            new(ChatRole.Tool, [new FunctionResultContent("c", "done")]),
        ];
        Assert.Same(input, await policy.PrepareAsync(input, null, ct));
        policy.Observe(28000);
        Assert.Same(input, await policy.PrepareAsync(input, null, ct));
        policy.Observe(30000);
        var reduced = (await policy.PrepareAsync(input, null, ct)).ToArray();
        Assert.Equal("c", Assert.Single(reduced.SelectMany(m => m.Contents).OfType<FunctionCallContent>()).CallId);
        Assert.Equal("c", Assert.Single(reduced.SelectMany(m => m.Contents).OfType<FunctionResultContent>()).CallId);
        Assert.DoesNotContain(reduced, m => m.Text.Contains("private", StringComparison.Ordinal));
        Assert.Equal(3, input.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Count());
        var pending = input[..^1];
        Assert.Same(pending, await new ModelTurnCompaction(new(1024, 80), new()).PrepareAsync(pending, null, ct));
    }

    [Fact]
    public async Task ColdRequestKeepsCurrentTurnAndPreviewButShedsOldContext()
    {
        var ct = TestContext.Current.CancellationToken;
        var policy = new ModelTurnCompaction(new(32768, 80), new());
        ChatMessage[] messages = [
            new(ChatRole.System, "rules"),
            new(ChatRole.User, [new TextContent("old"), new DataContent(new byte[5], "image/jpeg")]),
            new(ChatRole.Assistant, new string('x', 91000)),
            new(ChatRole.User, "correct the deck"),
            new(ChatRole.Assistant, [new FunctionCallContent("check", "preview")]),
            new(ChatRole.Tool, [new FunctionResultContent("check", "Rev 2")]),
            new(ChatRole.User, [new DataContent(new byte[8], "image/jpeg")])
        ];
        var view = (await policy.PrepareAsync(messages, null, ct)).ToArray();
        Assert.Contains(view, item => item.Text == "rules");
        Assert.Contains(view, item => item.Text == "correct the deck");
        Assert.Single(view.SelectMany(item => item.Contents).OfType<FunctionResultContent>());
        Assert.Single(view.SelectMany(item => item.Contents).OfType<DataContent>());
        Assert.Same(messages[^1], view[^1]);
        Assert.DoesNotContain(view, item => item.Text.Length > 1000);
        Assert.Equal(2, messages.SelectMany(item => item.Contents).OfType<DataContent>().Count());
    }

    [Fact]
    public async Task OversizeOwnerInputFailsBeforeProviderDispatch()
    {
        var policy = new ModelTurnCompaction(new(32768, 80), new());
        var error = await Assert.ThrowsAsync<ModelToolCallException>(async () =>
            await policy.PrepareAsync([new ChatMessage(ChatRole.User, new string('x', 130000))], null, TestContext.Current.CancellationToken));
        Assert.Equal("context_budget_exceeded", error.Code);
    }

    [Fact]
    public async Task ToolLoopCrossesThresholdAfterAdmissionAndKeepsTheLatestResult()
    {
        var publisher = new ModelTurnProgressChatClientTests.RecordingNaradEventPublisher();
        using var scope = ModelTurnProgressContext.Begin(publisher, new NaradEventContext("agent", "session", "user", "run", "run"));
        var requests = new List<ChatMessage[]>();
        using var provider = new ScriptedOllamaChatClient(
            [new ChatResponseUpdate { Role = ChatRole.Assistant, Contents = [new FunctionCallContent("first", "read")] }],
            [new ChatResponseUpdate { Role = ChatRole.Assistant, Contents = [new FunctionCallContent("second", "save")] }],
            [new ChatResponseUpdate { Role = ChatRole.Assistant, Contents = [new TextContent("done")] }])
        {
            OnRequest = messages => requests.Add([.. messages]),
        };
        using var client = new FunctionInvokingChatClient(new ModelTurnProgressChatClient(provider, new ModelTurnCompaction(new(32768, 80), new())));
        string large = new('x', 84000);
        var options = new ChatOptions
        {
            Tools = [AIFunctionFactory.Create(() => large, "read"), AIFunctionFactory.Create(() => "Revision 18", "save")],
        };
        ChatMessage[] input = [new(ChatRole.System, "rules"), new(ChatRole.User, "add arithmetic")];
        await foreach (var _ in client.GetStreamingResponseAsync(input, options, TestContext.Current.CancellationToken)) { }

        Assert.Equal(3, requests.Count);
        var notices = publisher.Published.Select(item => NaradPersistedEventReader.ParseBody(item))
            .Where(body => body.GetProperty("category").GetString() == "context.compaction");
        Assert.Equal("Context compacted", Assert.Single(notices).GetProperty("label").GetString());
        Assert.Equal(large, Assert.Single(requests[1].SelectMany(m => m.Contents).OfType<FunctionResultContent>()).Result?.ToString());
        var final = requests[2];
        Assert.Equal("rules", final[0].Text);
        Assert.Contains(final, m => m.Role == ChatRole.User && m.Text == "add arithmetic");
        Assert.Equal("second", Assert.Single(final.SelectMany(m => m.Contents).OfType<FunctionCallContent>()).CallId);
        Assert.Equal("Revision 18", Assert.Single(final.SelectMany(m => m.Contents).OfType<FunctionResultContent>()).Result?.ToString());
    }
}
