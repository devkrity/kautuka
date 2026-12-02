using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Hitl;
using Kautuka.Gateway.Domain.Sandbox;
using Kautuka.Gateway.Domain.Stores;

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Kautuka.IntegrationTests;

public sealed partial class NativeToolApprovalTests
{
    [Theory]
    [InlineData("web", true)]
    [InlineData("web", false)]
    [InlineData("telegram", true)]
    [InlineData("telegram", false)]
    [InlineData("concurrent", true)]
    [InlineData("outage", false)]
    public async Task MixedPackPublishesExactDecisionsBeforeOneContinuation(string surface, bool approveFirst)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int approvedInvocations = 0;
        int deniedInvocations = 0;
        bool approveHead = surface is not ("concurrent" or "outage");
        using var provider = new PackChatClient(approveHead);
        var publication = new PackedPublicationProbe(surface == "outage");
        AIFunction approvedTool = new ApprovalRequiredAIFunction(AIFunctionFactory.Create(
            () => Interlocked.Increment(ref approvedInvocations), "count_approved"));
        AIFunction deniedTool = new ApprovalRequiredAIFunction(AIFunctionFactory.Create(
            () => Interlocked.Increment(ref deniedInvocations), "count_denied"));
        await using var fixture = await PersonaSettingsEndpointsTests.PersonaApiFixture.CreateAsync(services =>
        {
            services.AddSingleton<IPlatformConfigurationProvider>(new FixedConfiguration());
            services.AddSingleton(new KautukaAiClientFactory([new FakeProvider(provider)], null!));
            services.AddSingleton<IAgentToolCatalog>(new Catalogue(approvedTool, deniedTool));
            services.AddSingleton<IWorkspaceRuntimeTool>(new Workspace());
            services.AddSingleton<IModelCapabilityService>(new Capabilities());
            services.AddSingleton<IAgentExecutionReadinessService>(new Ready());
            services.AddSingleton<IRuntimeEventPublicationObserver>(publication);
        });
        string token = await fixture.LoginAsBootstrapAdminAsync();
        using JsonDocument helper = await fixture.SendJsonAsync(HttpMethod.Put, "/api/settings/agents/helper",
            new { name = "Helper", modelId = "model" }, token);
        string owner = fixture.Services.GetRequiredService<GatewayState>().Users["admin"].Id;
        GatewaySession session = fixture.Services.GetRequiredService<IGatewaySessionStore>().CreateSession("agent", "helper", owner);
        var chat = fixture.Services.GetRequiredService<IChatGatewayService>();
        using JsonDocument request = JsonDocument.Parse(new JsonObject
        {
            ["target_id"] = "helper",
            ["session_id"] = session.Id,
            ["user_id"] = owner,
            ["message"] = "Please run both tools",
            ["source"] = "chat",
        }.ToJsonString());
        await foreach (NaradPersistedEvent item in chat.StreamChatAsync(request.RootElement, cancellationToken: ct))
        {
            Assert.NotEqual(NaradEventTypes.RunError, item.EventType);
        }

        var approvals = fixture.Services.GetRequiredService<IGatewayApprovalStore>();
        var history = fixture.Services.GetRequiredService<IRuntimeEventHistoryReader>();
        var publicationStore = fixture.Services.GetRequiredService<IApprovalResolutionEventStore>();
        IReadOnlyList<NaradPersistedEvent> ReadHistory() => history.ReadSessionHistory("helper", session.Id);
        var pending = approvals.ListPending(owner, false);
        GatewayToolApprovalRequest approve = Assert.Single(pending, item => item.ToolName == "count_approved");
        GatewayToolApprovalRequest deny = Assert.Single(pending, item => item.ToolName == "count_denied");
        var interrupt = Assert.Single(ReadHistory(), item => item.EventType == NaradEventTypes.InterruptRequested);
        string headId = NaradPersistedEventReader.ParseBody(interrupt).GetProperty("interruptId").GetString()!;
        Assert.Equal(approveHead ? approve.Id : deny.Id, headId);

        async Task AnswerAsync(GatewayToolApprovalRequest member, bool approved)
        {
            string decision = approved ? "approve" : "deny";
            if (surface == "telegram")
            {
                // Use the same command and source metadata issued by the Telegram callback handler.
                var commands = fixture.Services.GetRequiredService<IThreadCommandService>();
                ThreadCommandResult result = await commands.ResolveInterruptAsync(new ResolveThreadInterruptCommand(
                    member.Id, decision, null, owner, "Owner", null, HitlResolutionSource.ChannelCallback,
                    OriginatingChannelType: "telegram"), ct);
                Assert.Equal(ThreadCommandStatus.Accepted, result.Status);
                return;
            }

            using JsonDocument response = await fixture.SendJsonAsync(HttpMethod.Post, "/api/narad/v1/commands/resolve-interrupt",
                new { interruptId = member.Id, decision }, token);
        }

        if (surface == "concurrent")
        {
            var resolver = fixture.Services.GetRequiredService<IApprovalResolutionService>();
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<ApprovalResolutionResult> AnswerAsAsync(GatewayToolApprovalRequest member, bool approved, string decider)
                => Task.Run(async () =>
                {
                    await ready.Task.WaitAsync(ct);
                    return await resolver.ResolveAsync(new ApprovalResolutionCommand(member.Id, approved, null, decider,
                        HitlResolutionSource.Browser, UserId: owner), ct);
                }, ct);
            Task<ApprovalResolutionResult> first = AnswerAsAsync(approve, true, "person-1");
            Task<ApprovalResolutionResult> second = AnswerAsAsync(deny, false, "person-2");
            ready.SetResult();
            Assert.All(await Task.WhenAll(first, second), result => Assert.Equal(ApprovalResolutionStatus.Resolved, result.Status));
            Assert.Equal("person-1", approvals.GetById(approve.Id)!.DecidedBy);
            Assert.Equal("person-2", approvals.GetById(deny.Id)!.DecidedBy);
        }
        else
        {
            await AnswerAsync(approveFirst ? approve : deny, approveFirst);
            Assert.DoesNotContain(ReadHistory(), item => item.EventType == NaradEventTypes.InterruptResolved);
            Assert.Equal(0, Volatile.Read(ref approvedInvocations));
            await AnswerAsync(approveFirst ? deny : approve, !approveFirst);
        }

        if (surface == "outage")
        {
            await publication.Failed.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            await Task.Delay(TimeSpan.FromMilliseconds(650), ct); // Span multiple worker poll intervals.
            Assert.False(publicationStore.IsResolutionEventPublished(headId));
            Assert.Equal(0, Volatile.Read(ref approvedInvocations));
            Assert.Equal(0, Volatile.Read(ref deniedInvocations));
            Assert.Equal(0, provider.Continuations);
            Assert.DoesNotContain(ReadHistory(), item => item.EventType == NaradEventTypes.RunResumed);
            var waits = fixture.Services.GetRequiredService<IRunWaitStateStore>();
            Assert.NotNull(PackedToolApproval.FindActiveWait(waits, approve.Id, continuationRunId: null));
            await fixture.RestartAsync();
            history = fixture.Services.GetRequiredService<IRuntimeEventHistoryReader>();
            publicationStore = fixture.Services.GetRequiredService<IApprovalResolutionEventStore>();
            Assert.False(publicationStore.IsResolutionEventPublished(headId));
            Assert.DoesNotContain(ReadHistory(), item => item.EventType is NaradEventTypes.RunResumed or NaradEventTypes.RunError);
            Assert.Equal(0, provider.Continuations);
            publication.Restore();
        }

        using var completion = CancellationTokenSource.CreateLinkedTokenSource(ct);
        completion.CancelAfter(TimeSpan.FromSeconds(15));
        while (!ReadHistory().Any(item => item.EventType == NaradEventTypes.RunFinished))
        {
            Assert.DoesNotContain(ReadHistory(), item => item.EventType == NaradEventTypes.RunError);
            await Task.Delay(TimeSpan.FromMilliseconds(50), completion.Token);
        }

        IReadOnlyList<NaradPersistedEvent> journal = ReadHistory();
        NaradPersistedEvent resolved = Assert.Single(journal, item => item.EventType == NaradEventTypes.InterruptResolved);
        Assert.True(publicationStore.IsResolutionEventPublished(headId));
        Assert.Equal($"approval-resolution:{headId}", resolved.EventId);
        var body = NaradPersistedEventReader.ParseBody(resolved);
        Assert.Equal("deny", body.GetProperty("decision").GetString());
        var members = body.GetProperty("members").EnumerateArray().ToDictionary(member => member.GetProperty("requestId").GetString()!);
        Assert.Equal(2, members.Count);
        Assert.Equal("approve", members[approve.Id].GetProperty("decision").GetString());
        Assert.Equal("deny", members[deny.Id].GetProperty("decision").GetString());
        Assert.Equal(approve.ToolCallId, members[approve.Id].GetProperty("toolCallId").GetString());
        Assert.Equal(deny.ToolCallId, members[deny.Id].GetProperty("toolCallId").GetString());

        NaradPersistedEvent resumed = Assert.Single(journal, item => item.EventType == NaradEventTypes.RunResumed);
        Assert.True(resolved.SessionSequence < resumed.SessionSequence);
        Assert.Equal(1, Volatile.Read(ref approvedInvocations));
        Assert.Equal(0, Volatile.Read(ref deniedInvocations));
        Assert.Equal(1, provider.Continuations);

        if (surface == "outage")
        {
            await AnswerAsync(approve, true);
        }

        var database = fixture.Services.GetRequiredService<KautukaDatabase>();
        using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync(ct);
        using var jobs = connection.CreateCommand();
        jobs.CommandText = "SELECT request_id FROM approval_continuation_jobs WHERE session_id = $sessionId";
        jobs.Parameters.AddWithValue("$sessionId", session.Id);
        var requestIds = new List<string>();
        using SqliteDataReader reader = await jobs.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            requestIds.Add(reader.GetString(0));
        }

        Assert.Equal(headId, Assert.Single(requestIds));
    }

    private sealed class PackedPublicationProbe(bool unavailable) : IRuntimeEventPublicationObserver
    {
        private int blocked = unavailable ? 1 : 0;
        public TaskCompletionSource Failed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Restore() => Volatile.Write(ref blocked, 0);

        public ValueTask OnPublishedAsync(NaradPersistedEvent persistedEvent, CancellationToken cancellationToken)
        {
            if (persistedEvent.EventType == NaradEventTypes.InterruptResolved && Volatile.Read(ref blocked) != 0)
            {
                Failed.TrySetResult();
                throw new IOException("Simulated publication outage.");
            }
            return ValueTask.CompletedTask;
        }
    }

    private sealed class PackChatClient(bool approveHead) : IChatClient
    {
        private int continuations;
        public int Continuations => Volatile.Read(ref continuations);

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            if (messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>().Any())
            {
                Interlocked.Increment(ref continuations);
                return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "Finished the approved tool.")));
            }

            var approve = new FunctionCallContent("call-approved", "count_approved", new Dictionary<string, object?>());
            var deny = new FunctionCallContent("call-denied", "count_denied", new Dictionary<string, object?>());
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, approveHead ? [approve, deny] : [deny, approve])));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ChatResponse response = await GetResponseAsync(messages, options, cancellationToken);
            foreach (ChatResponseUpdate update in response.ToChatResponseUpdates()) yield return update;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
