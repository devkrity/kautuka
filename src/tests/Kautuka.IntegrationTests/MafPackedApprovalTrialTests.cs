using System.Collections.Concurrent;
using System.Text.Json;

using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace Kautuka.IntegrationTests;

public sealed class MafPackedApprovalTrialTests
{
    [Fact]
    public async Task NativeMixedPackResumesFromSavedHistoryButReplaysEffectsAfterInterruption()
    {
        var effects = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        var human = new ApprovalRequiredAIFunction(AIFunctionFactory.Create((string value) => RunTool(value), "human"));
        var automatic = AIFunctionFactory.Create(() => RunTool("automatic"), "automatic");
        var ct = TestContext.Current.CancellationToken;

        using var initialModel = new TrialModel();
        ChatClientAgent initial = CreateAgent(initialModel);
        AgentSession session = await initial.CreateSessionAsync(ct);
        AgentResponse paused = await initial.RunAsync([new ChatMessage(ChatRole.User, "Run the pack")], session, cancellationToken: ct);
        var pending = paused.Messages.SelectMany(static message => message.Contents).OfType<ToolApprovalRequestContent>().ToArray();
        Assert.Equal(3, pending.Length);
        Assert.Empty(effects);
        MafSessionJson.StripAgentRequestMessageAttributions(initial.GetService<InMemoryChatHistoryProvider>()!.GetMessages(session));
        string checkpoint = (await initial.SerializeSessionAsync(session, cancellationToken: ct)).GetRawText();
        var answers = new ChatMessage(ChatRole.Tool, [.. pending.Select(request =>
            new ToolApprovalResponseContent(request.RequestId, request.ToolCall.CallId != "denied-call", request.ToolCall))]);

        using var interruptedModel = new TrialModel(interruptAfterTools: true);
        ChatClientAgent interrupted = CreateAgent(interruptedModel);
        using var persisted = JsonDocument.Parse(checkpoint);
        AgentSession interruptedSession = await interrupted.DeserializeSessionAsync(persisted.RootElement, cancellationToken: ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => interrupted.RunAsync([answers], interruptedSession, cancellationToken: ct));
        AssertResults(interruptedModel);
        Assert.Equal(1, effects["approved"]);
        Assert.Equal(1, effects["automatic"]);
        Assert.False(effects.ContainsKey("denied"));

        using var replayModel = new TrialModel();
        ChatClientAgent replay = CreateAgent(replayModel);
        AgentSession replaySession = await replay.DeserializeSessionAsync(persisted.RootElement, cancellationToken: ct);
        await replay.RunAsync([answers], replaySession, cancellationToken: ct);
        AssertResults(replayModel);
        Assert.Equal(2, effects["approved"]);
        Assert.Equal(2, effects["automatic"]);
        Assert.False(effects.ContainsKey("denied"));

        string RunTool(string value)
        {
            effects.AddOrUpdate(value, 1, static (_, existing) => existing + 1);
            return "effect:" + value;
        }

        ChatClientAgent CreateAgent(IChatClient model) => new(model, new ChatClientAgentOptions
        {
            ChatOptions = new ChatOptions { Tools = [human, automatic] },
            ChatHistoryProvider = new InMemoryChatHistoryProvider(),
            DisableApprovalNotRequiredFunctionBypassing = true,
        });

        static void AssertResults(TrialModel model)
        {
            Assert.Equal(3, model.Results.Count);
            Assert.Contains("effect:approved", model.Results["approved-call"], StringComparison.Ordinal);
            Assert.Contains("effect:automatic", model.Results["automatic-call"], StringComparison.Ordinal);
            Assert.Contains("reject", model.Results["denied-call"], StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed class TrialModel(bool interruptAfterTools = false) : IChatClient
    {
        public IReadOnlyDictionary<string, string?> Results { get; private set; } = new Dictionary<string, string?>();

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Results = messages.SelectMany(static message => message.Contents).OfType<FunctionResultContent>()
                .ToDictionary(static result => result.CallId, static result => result.Result?.ToString(), StringComparer.Ordinal);
            if (Results.Count == 0)
            {
                return Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant,
                [
                    new FunctionCallContent("approved-call", "human", new Dictionary<string, object?> { ["value"] = "approved" }),
                    new FunctionCallContent("denied-call", "human", new Dictionary<string, object?> { ["value"] = "denied" }),
                    new FunctionCallContent("automatic-call", "automatic"),
                ])]));
            }

            return interruptAfterTools
                ? Task.FromException<ChatResponse>(new InvalidOperationException("Interrupted after tool execution."))
                : Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, "Pack complete.")]));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
