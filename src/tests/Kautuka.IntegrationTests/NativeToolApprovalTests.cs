using System.Text.Json;
using Kautuka.Gateway.Domain.Stores;

using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Runtime;
using Kautuka.Gateway.Domain.Sandbox;
using Kautuka.Gateway.Domain.Skills;
using Kautuka.Gateway.Domain.Usage;
using Kautuka.Gateway.Infrastructure.AI.ProviderPathPolicy;
using Kautuka.Gateway.Infrastructure.ModelCapability;
using Kautuka.Gateway.Infrastructure.ProviderPathPolicy;

using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kautuka.IntegrationTests;

[Collection(ProcessEnvironmentTestGroup.Name)]
public sealed partial class NativeToolApprovalTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeToolsCannotExecuteBeforeApproval(bool streaming)
    {
        string root = Path.Combine(Path.GetTempPath(), "kautuka-fallback-approval", Guid.NewGuid().ToString("N"));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kautuka:ContainerStateRoot"] = root,
        }).Build();
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();
        var definitions = new SqliteAgentDefinitionStore(configuration, database);
        var storedConfiguration = new SqlitePlatformConfigurationProvider(database, definitions);
        var store = new SqliteProviderPathObservationStore(database);
        var resolver = new ProviderPathPolicyResolver(store, storedConfiguration);
        var key = new ProviderPathKey("OLLAMA", "http://localhost:11434/", "IChatClient", "test");
        var scripted = new ScriptedClient();
        int invocations = 0;
        var tool = new ApprovalRequiredAIFunction(AIFunctionFactory.Create(() => { invocations++; return "counted"; }, "count"));
        using var services = new ServiceCollection().BuildServiceProvider();
        var runtimeConfiguration = new FixedConfiguration();
        var clock = new MutableClock();
        var factory = new AgentRuntimeFactory(runtimeConfiguration,
            new KautukaAiClientFactory([new FakeProvider(scripted)], null!), new Workspace(), new Catalogue(tool),
            new FixedNotes(),
            new Skills(), new ProviderPathTelemetryChatClientDecorator(store, resolver, new GatewayUsageCaptureAccessor(), NullLogger<ProviderPathTelemetryChatClient>.Instance),
            new Persona(), new SamplingPolicyResolver(), new MafSessionStore(database), new Capabilities(), new InvocationSettings(),
            services, NullLogger<AgentRuntimeFactory>.Instance, clock: clock);

        try
        {
            AgentRuntime native = await BuildAsync(factory);
            JsonObject saved = JsonSerializer.SerializeToNode(native.EffectiveBehavior, KautukaJsonContext.Default.EffectiveRunBehavior)!.AsObject();
            Assert.False(saved.ContainsKey("combinedSystemContext"));
            Assert.False(saved.ContainsKey("memoryContext"));
            Assert.False(saved.ContainsKey("skillAdvertisingContext"));
            Assert.Equal("unique-private-note", saved["promptSnapshot"]!["notes"]!.GetValue<string>());
            Assert.Equal(4, saved["promptSnapshot"]!["templates"]!.AsObject().Count);
            Assert.DoesNotContain("unique-private-note", saved["systemContextSections"]!.ToJsonString(), StringComparison.Ordinal);
            Assert.DoesNotContain("baseInstructions", saved["systemContextSections"]!.ToJsonString(), StringComparison.Ordinal);
            clock.Now = clock.Now.AddHours(1);
            AgentRuntimeResult resumed = await factory.BuildAsync("helper", "", "member", null, [], true, false, null,
                saved.ToJsonString(), TestContext.Current.CancellationToken, executionSource: "hitl");
            Assert.True(resumed.IsSuccess, resumed.ErrorMessage);
            Assert.Equal(native.EffectiveBehavior.PromptSnapshot!.BaseInstructions, resumed.Runtime.EffectiveBehavior.PromptSnapshot!.BaseInstructions);
            Assert.Equal("unique-private-note", resumed.Runtime.EffectiveBehavior.PromptSnapshot.Notes);
            Assert.NotEqual(native.EffectiveBehavior.RuntimeGrounding.CurrentUtc, resumed.Runtime.EffectiveBehavior.RuntimeGrounding.CurrentUtc);
            Assert.EndsWith(resumed.Runtime.EffectiveBehavior.RuntimeGrounding.CurrentLocal, Assert.Single(resumed.Runtime.EffectiveBehavior.SystemContextSections).Content, StringComparison.Ordinal);

            IReadOnlyList<AIContent> result = await InvokeAsync(native, streaming);
            Assert.Equal(0, invocations);

            ToolApprovalRequestContent pending = Assert.Single(result.OfType<ToolApprovalRequestContent>());
            var denied = new ChatMessage(ChatRole.Tool, [new ToolApprovalResponseContent(pending.RequestId, false, pending.ToolCall)]);
            await InvokeAsync(native, streaming, [denied]);
            Assert.Equal(0, invocations);

            AgentRuntime approvedRun = await BuildAsync(factory);
            scripted.RequestAgain();
            pending = Assert.Single((await InvokeAsync(approvedRun, streaming)).OfType<ToolApprovalRequestContent>());
            var approved = new ChatMessage(ChatRole.Tool, [new ToolApprovalResponseContent(pending.RequestId, true, pending.ToolCall)]);
            IReadOnlyList<AIContent> completed = await InvokeAsync(approvedRun, streaming, [approved]);
            Assert.Equal(1, invocations);
            Assert.True(scripted.SawResult);
            Assert.DoesNotContain(completed, content => content is ToolApprovalRequestContent);
            Assert.Contains(completed.OfType<TextContent>(), text => text.Text.Contains("counted", StringComparison.Ordinal));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ModelCanRetryMatchingInputsWithDistinctCallsAndFreshApprovals(bool approval)
    {
        using var workspace = new ObservationDirectory();
        int invocations = 0;
        var provider = new ChatEntryClient(true, "recovered", repeat: true);
        AIFunction tool = AIFunctionFactory.Create(() =>
        {
            invocations++;
            return invocations == 5
                ? new JsonObject { ["result"] = "recovered" }
                : new JsonObject { ["isError"] = true, ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "Temporary failure" }) };
        }, "count");
        if (approval) tool = new ApprovalRequiredAIFunction(tool);
        await using var fixture = await PersonaSettingsEndpointsTests.PersonaApiFixture.CreateAsync(services =>
        {
            services.AddSingleton<IPlatformConfigurationProvider>(new FixedConfiguration());
            services.AddSingleton(new KautukaAiClientFactory([new FakeProvider(provider)], null!));
            services.AddSingleton<IAgentToolCatalog>(new Catalogue(tool));
            services.AddSingleton<IWorkspaceRuntimeTool>(new Workspace(workspace.Root));
            services.AddSingleton<IModelCapabilityService>(new Capabilities());
            services.AddSingleton<IAgentExecutionReadinessService>(new Ready());
        });
        string token = await fixture.LoginAsBootstrapAdminAsync();
        using JsonDocument helper = await fixture.SendJsonAsync(HttpMethod.Put, "/api/settings/agents/helper", new { name = "Helper", modelId = "model" }, token);
        string owner = fixture.Services.GetRequiredService<GatewayState>().Users["admin"].Id;
        var sessions = fixture.Services.GetRequiredService<IGatewaySessionStore>();
        GatewaySession session = sessions.CreateSession("agent", "helper", owner);
        var chat = fixture.Services.GetRequiredService<IChatGatewayService>();
        using JsonDocument request = JsonDocument.Parse(new JsonObject { ["target_id"] = "helper", ["session_id"] = session.Id, ["user_id"] = owner, ["message"] = "Please count", ["source"] = "chat" }.ToJsonString());
        var events = new List<Narad.Contracts.NaradPersistedEvent>();
        await foreach (var item in chat.StreamChatAsync(request.RootElement, cancellationToken: TestContext.Current.CancellationToken)) events.Add(item);
        var approvals = fixture.Services.GetRequiredService<IGatewayApprovalStore>();
        for (int attempt = 0; approval && attempt < 5; attempt++)
        {
            GatewayToolApprovalRequest pending = Assert.Single(approvals.ListPending(owner, false));
            Assert.True(approvals.Resolve(pending.Id, true, null, owner, "browser"));
            var response = new ToolApprovalResponseInfo(pending.Id, pending.ToolCallId, pending.ToolName,
                pending.ArgumentsJson, true, null, RunId: pending.RunId);
            await foreach (var item in chat.StreamChatWithApprovalAsync("agent", "helper", session.Id, response,
                owner, cancellationToken: TestContext.Current.CancellationToken)) events.Add(item);
        }
        Assert.Equal(5, invocations);
        Assert.Contains(events, item => item.EventType == Narad.Contracts.NaradEventTypes.ReasoningDelta
            && item.EventJson.Contains("progress-after-failure", StringComparison.Ordinal));
        Assert.True(provider.SawResult);
        Assert.Empty(approvals.ListPending(owner, false));
        var terminal = Assert.Single(events, item => Narad.Contracts.NaradEventTypes.IsRootRunTerminalEventType(item.EventType));
        Assert.Equal(Narad.Contracts.NaradEventTypes.RunFinished, terminal.EventType);
    }

    [Theory]
    [InlineData(false, false, "chat", false)]
    [InlineData(false, true, "chat", false)]
    [InlineData(true, false, "chat", false)]
    [InlineData(true, true, "chat", false)]
    [InlineData(false, true, "autopilot", false)]
    [InlineData(true, true, "autopilot", false)]
    [InlineData(true, true, "chat", true)]
    public async Task NormalChatPersistsNativeApprovalAndExecutesOnlyWhenApproved(bool streaming, bool approved, string source, bool partialDelivery)
    {
        using var workspace = new ObservationDirectory();
        int invocations = 0;
        string toolResult = Guid.NewGuid().ToString("N");
        var provider = new ChatEntryClient(streaming, toolResult);
        bool returnsView = streaming && source == "chat";
        AIFunction tool = new ApprovalRequiredAIFunction(returnsView
            ? AIFunctionFactory.Create(() =>
            {
                invocations++;
                return new JsonObject
                {
                    ["artifacts"] = partialDelivery ? new JsonArray(
                        new JsonObject { ["fileName"] = "kept.txt", ["text"] = "retained" },
                        new JsonObject { ["fileName"] = ".kautuka", ["text"] = "reserved name" }) : null,
                    ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = toolResult }),
                    ["structured_content"] = new JsonObject
                    {
                        ["view"] = new JsonObject { ["viewId"] = "count-view", ["blocks"] = new JsonArray() },
                    },
                };
            }, "count")
            : AIFunctionFactory.Create(() => { invocations++; return toolResult; }, "count"));
        await using var fixture = await PersonaSettingsEndpointsTests.PersonaApiFixture.CreateAsync(services =>
        {
            services.AddSingleton<IPlatformConfigurationProvider>(new FixedConfiguration());
            services.AddSingleton(new KautukaAiClientFactory([new FakeProvider(provider)], null!));
            services.AddSingleton<IAgentToolCatalog>(new Catalogue(tool));
            services.AddSingleton<IWorkspaceRuntimeTool>(new Workspace(workspace.Root));
            services.AddSingleton<IModelCapabilityService>(new Capabilities());
            services.AddSingleton<IAgentExecutionReadinessService>(new Ready());
        });
        string token = await fixture.LoginAsBootstrapAdminAsync();
        using JsonDocument helper = await fixture.SendJsonAsync(HttpMethod.Put, "/api/settings/agents/helper", new { name = "Helper", modelId = "model" }, token);
        string owner = fixture.Services.GetRequiredService<GatewayState>().Users["admin"].Id;
        var sessions = fixture.Services.GetRequiredService<IGatewaySessionStore>();
        GatewaySession session = sessions.CreateSession("agent", "helper", owner);
        var chat = fixture.Services.GetRequiredService<IChatGatewayService>();
        using JsonDocument request = JsonDocument.Parse(new JsonObject { ["target_id"] = "helper", ["session_id"] = session.Id, ["user_id"] = owner, ["message"] = "Please count", ["source"] = source }.ToJsonString());
        var events = new List<Narad.Contracts.NaradPersistedEvent>();
        await foreach (var item in chat.StreamChatAsync(request.RootElement, cancellationToken: TestContext.Current.CancellationToken)) events.Add(item);
        Assert.DoesNotContain(events, item => item.EventType == Narad.Contracts.NaradEventTypes.RunError);
        var approvals = fixture.Services.GetRequiredService<IGatewayApprovalStore>();
        GatewayToolApprovalRequest pending = Assert.Single(approvals.ListPending(owner, false));
        Assert.Equal(0, invocations);
        Assert.Contains(source == "chat" ? "You are talking with" : "for a scheduled run", provider.Setup, StringComparison.Ordinal);
        Assert.True(sessions.TryGetSession(session.Id, out GatewaySession? paused));
        Assert.Equal("count", pending.ToolName);
        Assert.Contains(paused!.Messages, message => message.Role == "user" && message.Content == "Please count");
        // Resume from disk, not the original in-memory MAF object.
        await fixture.RestartAsync();
        GatewayState resumedState = fixture.Services.GetRequiredService<GatewayState>();
        resumedState.Users["admin"] = resumedState.Users["admin"] with { DisplayName = "Updated person" };
        approvals = fixture.Services.GetRequiredService<IGatewayApprovalStore>();
        Assert.Null(approvals.GetById(pending.Id)!.Decision);
        Assert.True(approvals.Resolve(pending.Id, approved, null, owner, "browser"));
        chat = fixture.Services.GetRequiredService<IChatGatewayService>();
        var response = new ToolApprovalResponseInfo(pending.Id, pending.ToolCallId, pending.ToolName, pending.ArgumentsJson, approved, null, RunId: pending.RunId);
        events.Clear();
        await foreach (var item in chat.StreamChatWithApprovalAsync("agent", "helper", session.Id, response, owner, cancellationToken: TestContext.Current.CancellationToken)) events.Add(item);
        if (!partialDelivery) Assert.DoesNotContain(events, item => item.EventType == Narad.Contracts.NaradEventTypes.RunError);
        Assert.Equal(approved ? 1 : 0, invocations);
        Assert.Equal(approved ? "approved" : "denied", approvals.GetById(pending.Id)!.Decision);
        sessions = fixture.Services.GetRequiredService<IGatewaySessionStore>();
        Assert.True(sessions.TryGetSession(session.Id, out GatewaySession? completed));
        IReadOnlyList<Narad.Contracts.NaradPersistedEvent> history = fixture.Services.GetRequiredService<IRuntimeEventHistoryReader>().ReadSessionHistory("helper", session.Id);
        Assert.Contains(history, item => item.EventType == Narad.Contracts.NaradEventTypes.ToolCallFinished);
        var definitions = fixture.Services.GetRequiredService<IAgentDefinitionStore>();
        var views = definitions.ListNaradSessionHistoryFull(definitions.GetStorageLocatorKey("helper"), session.Id)
            .Where(item => item.EventType == Narad.Contracts.NaradEventTypes.ViewOpened);
        if (returnsView && approved)
        {
            JsonElement viewBody = NaradPersistedEventReader.ParseBody(Assert.Single(views));
            Assert.Equal("count-view", viewBody.GetProperty("viewId").GetString());
            Assert.Equal(pending.ToolCallId, viewBody.GetProperty("model").GetProperty("toolCallId").GetString());
        }
        else
        {
            Assert.Empty(views);
        }
        if (partialDelivery)
        {
            Assert.Equal(Narad.Contracts.NaradEventTypes.RunError,
                Assert.Single(history, item => Narad.Contracts.NaradEventTypes.IsRootRunTerminalEventType(item.EventType)).EventType);
            var finish = Assert.Single(history, item => item.EventType == Narad.Contracts.NaradEventTypes.ToolCallFinished);
            Assert.Contains("asset_delivery_failed", NaradPersistedEventReader.ParseBody(finish).GetRawText(), StringComparison.Ordinal);
            var assets = fixture.Services.GetRequiredService<Kautuka.Gateway.Domain.Assets.IConversationAssetStore>();
            Assert.Equal("kept.txt", Assert.Single(assets.ListSessionAssets(session.Id, owner)).FileName);
            Assert.DoesNotContain(completed!.Messages, message => message.Role == "assistant" && message.Content.Contains(toolResult, StringComparison.Ordinal));
        }
        else
        {
            Assert.DoesNotContain(history, item => item.EventType == Narad.Contracts.NaradEventTypes.RunError);
        }
        if (approved && !partialDelivery)
        {
            Assert.True(provider.SawResult);
            Assert.Contains(source == "chat" ? "You are talking with Updated person" : "on behalf of Updated person", provider.Setup, StringComparison.Ordinal);
            if (source != "chat") Assert.Contains("for a scheduled run", provider.Setup, StringComparison.Ordinal);
            Assert.DoesNotContain("approval continuation", provider.Setup, StringComparison.Ordinal);
            Assert.Contains(completed!.Messages, message => message.Content.Contains(toolResult, StringComparison.Ordinal));
            Assert.NotNull(approvals.GetToolExecutionResult(pending.Id));
        }
        Assert.Empty(approvals.ListPending(owner, false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeRepliesStayNativeAndOnlyActualToolFailuresProduceAdvice(bool streaming)
    {
        using var temp = new ObservationDirectory();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Kautuka:ContainerStateRoot"] = Path.GetDirectoryName(temp.SqlitePath) }).Build();
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();
        var store = new SqliteProviderPathObservationStore(database);
        var policy = new SqlitePlatformConfigurationProvider(database, new SqliteAgentDefinitionStore(configuration, database));
        var resolver = new ProviderPathPolicyResolver(store, policy);
        var key = new ProviderPathKey("OLLAMA", "http://localhost:11434/", "IChatClient", "native-test");
        await store.SaveEffectiveModeAsync(new ProviderPathEffectiveMode { Key = key, JsonMode = JsonCompatibilityMode.Strict, VisionMode = VisionCompatibilityMode.Enabled, ResolvedAt = DateTimeOffset.UtcNow }, TestContext.Current.CancellationToken);
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(database.ConnectionString))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE provider_path_effective_modes SET toolMode = 'PromptedJson'";
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }
        await resolver.ResolveAsync(key, TestContext.Current.CancellationToken);
        Assert.Equal(JsonCompatibilityMode.Strict, (await store.GetEffectiveModeAsync(key, TestContext.Current.CancellationToken))!.JsonMode);
        var scripted = new ObservationClient();
        using var client = new ProviderPathTelemetryChatClient(scripted, key, store, resolver, new GatewayUsageCaptureAccessor(), NullLogger<ProviderPathTelemetryChatClient>.Instance);
        var options = new ChatOptions { Tools = [AIFunctionFactory.Create(() => "unused", "count")] };
        async Task<string> AskAsync(ChatMessage message)
        {
            if (!streaming) return (await client.GetResponseAsync([message], options, TestContext.Current.CancellationToken)).Text;
            var text = new System.Text.StringBuilder();
            await foreach (var update in client.GetStreamingResponseAsync([message], options, TestContext.Current.CancellationToken))
                foreach (TextContent content in update.Contents.OfType<TextContent>()) text.Append(content.Text);
            return text.ToString();
        }
        for (int i = 0; i < 12; i++) Assert.Equal("Hello.", await AskAsync(new ChatMessage(ChatRole.User, "Hello")));
        Assert.Equal("Hello.", await AskAsync(new ChatMessage(ChatRole.Tool, [new FunctionResultContent("call", "done")])));
        Assert.Null(await store.GetAsync(key, TestContext.Current.CancellationToken));
        scripted.Answer = "Example: {\"tool\":\"count\",\"arguments\":{}}";
        Assert.Equal(scripted.Answer, await AskAsync(new ChatMessage(ChatRole.User, "Show an example")));
        Assert.Null(await store.GetAsync(key, TestContext.Current.CancellationToken));
        scripted.Error = new HttpRequestException("tools temporarily unavailable", null, System.Net.HttpStatusCode.ServiceUnavailable);
        await Assert.ThrowsAsync<HttpRequestException>(() => AskAsync(new ChatMessage(ChatRole.User, "count")));
        Assert.Null(await store.GetAsync(key, TestContext.Current.CancellationToken));
        scripted.Error = new NotSupportedException("The function-call response is malformed.");
        for (int i = 0; i < 4; i++) await Assert.ThrowsAsync<NotSupportedException>(() => AskAsync(new ChatMessage(ChatRole.User, "count")));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => AskAsync(new ChatMessage(ChatRole.User, "count")));
        Assert.Equal(ProviderPathTelemetryChatClient.ToolFailureAdvice, error.Message);
        Assert.Equal(5, (await store.GetAsync(key, TestContext.Current.CancellationToken))!.NativeToolFailureCount);
        await resolver.ResolveAsync(key, TestContext.Current.CancellationToken);
        scripted.Error = null;
        Assert.Equal(scripted.Answer, await AskAsync(new ChatMessage(ChatRole.User, "Hello")));
    }

    [Theory]
    [InlineData("ollama", false, false)]
    [InlineData("ollama", false, true)]
    [InlineData("ollama", true, false)]
    [InlineData("ollama", true, true)]
    [InlineData("openai", false, false)]
    [InlineData("openai", false, true)]
    [InlineData("openai", true, false)]
    [InlineData("openai", true, true)]
    [InlineData("google", false, false)]
    [InlineData("google", false, true)]
    [InlineData("google", true, false)]
    [InlineData("google", true, true)]
    public async Task UnsupportedToolsGiveProviderIndependentAdviceForOwnersAndMembers(string provider, bool streaming, bool canChangeModel)
    {
        using var temp = new ObservationDirectory();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Kautuka:ContainerStateRoot"] = temp.Root }).Build();
        var database = new KautukaDatabase(configuration);
        database.EnsureReady();
        var store = new SqliteProviderPathObservationStore(database);
        var policy = new SqlitePlatformConfigurationProvider(database, new SqliteAgentDefinitionStore(configuration, database));
        var scripted = new ObservationClient
        {
            Error = provider switch
            {
                "ollama" => new OllamaSharp.Models.Exceptions.ModelDoesNotSupportToolsException(),
                "openai" => new System.ClientModel.ClientResultException("This model does not support tools.", new ToolErrorResponse(), null),
                _ => new Google.GenAI.ClientError("Function calling is not enabled for this model.", 400, "INVALID_ARGUMENT", null),
            }
        };
        using var client = new ProviderPathTelemetryChatClient(scripted, new(provider, "http://localhost/", "IChatClient", "test"), store,
            new ProviderPathPolicyResolver(store, policy), new GatewayUsageCaptureAccessor(), NullLogger<ProviderPathTelemetryChatClient>.Instance, canChangeModel);
        var options = new ChatOptions { Tools = [AIFunctionFactory.Create(() => "unused", "count")] };
        async Task AskAsync()
        {
            if (!streaming) await client.GetResponseAsync([new(ChatRole.User, "count")], options, TestContext.Current.CancellationToken);
            else await foreach (var _ in client.GetStreamingResponseAsync([new(ChatRole.User, "count")], options, TestContext.Current.CancellationToken)) { }
        }
        var error = await Assert.ThrowsAsync<InvalidOperationException>(AskAsync);
        Assert.Equal(canChangeModel ? ProviderPathTelemetryChatClient.ToolFailureAdvice : ProviderPathTelemetryChatClient.MemberToolFailureAdvice, error.Message);
    }

    [Fact]
    public async Task OllamaUnsupportedToolProbeDoesNotAbortHelperSetup()
    {
        using var client = new ToolProbeClient();
        var prober = new DefaultModelCapabilityProber(NullLogger<DefaultModelCapabilityProber>.Instance);
        ProbedCapabilities result = await prober.ProbeAsync(client, TestContext.Current.CancellationToken);
        Assert.False(result.SupportsFunctionCalling);
    }

    private sealed class ToolProbeClient : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            if (options?.Tools is { Count: > 0 }) throw new OllamaSharp.Models.Exceptions.ModelDoesNotSupportToolsException();
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "Hello.")));
        }
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var update in (await GetResponseAsync(messages, options, cancellationToken)).ToChatResponseUpdates()) yield return update;
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class ToolErrorResponse : System.ClientModel.Primitives.PipelineResponse
    {
        public override int Status => 400;
        public override string ReasonPhrase => "Bad Request";
        protected override System.ClientModel.Primitives.PipelineResponseHeaders HeadersCore => null!;
        public override Stream? ContentStream { get; set; }
        public override BinaryData Content => BinaryData.FromString("{}");
        public override BinaryData BufferContent(CancellationToken cancellationToken = default) => Content;
        public override ValueTask<BinaryData> BufferContentAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(Content);
        public override void Dispose() { }
    }

    private sealed class ObservationDirectory : IDisposable
    {
        // Workspace file opens reject symlinks in the full path. macOS TMPDIR can pass through /var.
        public string Root { get; } = Path.Combine(OperatingSystem.IsMacOS() ? "/private/tmp" : Path.GetTempPath(),
            "kautuka-native-observation", Guid.NewGuid().ToString("N"));
        public string SqlitePath => Path.Combine(Root, "gateway.db");
        public void Dispose()
        {
            SqliteTestPoolCleanup.ClearPoolsUnderDirectory(Root);
            if (Directory.Exists(Root)) Directory.Delete(Root, true);
        }
    }

    private sealed class ObservationClient : IChatClient
    {
        public string Answer { get; set; } = "Hello.";
        public Action? OnRequest { get; init; }
        public Exception? Error { get; set; }
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Assert.NotEmpty(options?.Tools ?? []);
            OnRequest?.Invoke();
            if (Error is not null) throw Error;
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, Answer)));
        }
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var update in (await GetResponseAsync(messages, options, cancellationToken)).ToChatResponseUpdates()) yield return update;
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class Ready : IAgentExecutionReadinessService
    {
        public Task<AgentExecutionReadiness> CheckAsync(CancellationToken cancellationToken) => Task.FromResult(new AgentExecutionReadiness(true, "READY", "ready", []));
    }

    private sealed class ChatEntryClient(bool streaming, string expectedResult, bool repeat = false) : IChatClient
    {
        public string Setup { get; private set; } = "";
        public bool SawResult { get; private set; }
        private ChatResponse Reply(IEnumerable<ChatMessage> messages, ChatOptions? options)
        {
            Setup = options?.Instructions + "\n" + string.Join("\n", messages.Where(message => message.Role == ChatRole.System).Select(message => message.Text));
            Assert.NotEmpty(options?.Tools ?? []);
            var results = messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>().ToArray();
            if (results.LastOrDefault() is { } result && (!repeat || results.Length >= 5))
            {
                string text = result.Result?.ToString() ?? "";
                SawResult = text.Contains(expectedResult, StringComparison.Ordinal);
                return new(new ChatMessage(ChatRole.Assistant, SawResult ? $"The tool returned {expectedResult}." : "The action was declined."));
            }
            if (repeat && results.Length > 0)
                return new(new ChatMessage(ChatRole.Assistant, [new TextReasoningContent("progress-after-failure"),
                    new FunctionCallContent(Guid.NewGuid().ToString("N"), "count", new Dictionary<string, object?>())]));
            return new(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent(Guid.NewGuid().ToString("N"), "count", new Dictionary<string, object?>())]));
        }
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => Task.FromResult(Reply(messages, options));
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ChatResponse response = streaming ? Reply(messages, options) : await GetResponseAsync(messages, options, cancellationToken);
            foreach (ChatResponseUpdate update in response.ToChatResponseUpdates()) yield return update;
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private static async Task<AgentRuntime> BuildAsync(AgentRuntimeFactory factory)
    {
        AgentRuntimeResult result = await factory.BuildAsync("helper", "", "member", null, [], false, false, null, null, TestContext.Current.CancellationToken);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        return result.Runtime;
    }

    private static async Task<IReadOnlyList<AIContent>> InvokeAsync(AgentRuntime runtime, bool streaming, IEnumerable<ChatMessage>? messages = null)
    {
        messages ??= [new ChatMessage(ChatRole.User, "Please count")];
        if (!streaming)
        {
            AgentResponse result = await runtime.Agent.RunAsync(messages, runtime.Session, cancellationToken: TestContext.Current.CancellationToken);
            return result.Messages.SelectMany(message => message.Contents).ToArray();
        }
        var contents = new List<AIContent>();
        await foreach (AgentResponseUpdate update in runtime.Agent.RunStreamingAsync(messages, runtime.Session, cancellationToken: TestContext.Current.CancellationToken))
            contents.AddRange(update.Contents);
        return contents;
    }

    private sealed class ScriptedClient : IChatClient
    {
        private bool requested;
        public bool SawResult { get; private set; }
        public void RequestAgain() => requested = false;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Assert.NotEmpty(options?.Tools ?? []);
            FunctionResultContent? result = messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>().LastOrDefault();
            if (result is not null)
            {
                SawResult = true;
                return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "The tool returned counted.")));
            }
            AIContent content = requested ? new TextContent("Finished.") : new FunctionCallContent(Guid.NewGuid().ToString("N"), "count", new Dictionary<string, object?>());
            requested = true;
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, [content])));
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

    [Fact]
    public async Task ChangingAgentModelUsesExactUpstreamTagOnNextRunInSameSession()
    {
        using var workspace = new ObservationDirectory();
        var provider = new ModelEchoProvider();
        await using var fixture = await PersonaSettingsEndpointsTests.PersonaApiFixture.CreateAsync(services =>
        {
            services.AddSingleton(new KautukaAiClientFactory([provider], null!));
            services.AddSingleton<IAgentToolCatalog>(new Catalogue(AIFunctionFactory.Create(() => "unused", "count")));
            services.AddSingleton<IWorkspaceRuntimeTool>(new Workspace(workspace.Root));
            services.AddSingleton<IModelCapabilityService>(new Capabilities());
            services.AddSingleton<IAgentExecutionReadinessService>(new Ready());
        });
        string token = await fixture.LoginAsBootstrapAdminAsync();
        using var saved = await fixture.SendJsonAsync(HttpMethod.Post, "/api/settings/providers/save",
            new { id = "local", type = "ollama", settings = new { base_url = "http://localhost:11434" } }, token);
        string owner = fixture.Services.GetRequiredService<GatewayState>().Users["admin"].Id;
        var sessions = fixture.Services.GetRequiredService<IGatewaySessionStore>();
        var chat = fixture.Services.GetRequiredService<IChatGatewayService>();
        GatewaySession? session = null;
        foreach (var (id, tag) in new[] { ("first", "mistral-small:24b"), ("second", "nemotron:latest"), ("first", "mistral-small:24b") })
        {
            using var model = await fixture.SendJsonAsync(HttpMethod.Post, "/api/settings/models/save",
                new { id, providerId = "local", modelName = tag, settings = new { } }, token);
            using var agent = await fixture.SendJsonAsync(HttpMethod.Put, "/api/settings/agents/helper",
                new { name = "My Assistant", modelId = id }, token);
            session ??= sessions.CreateSession("agent", "helper", owner);
            using var request = JsonDocument.Parse(new JsonObject
            {
                ["target_id"] = "helper",
                ["session_id"] = session.Id,
                ["user_id"] = owner,
                ["message"] = "Which model?",
                ["source"] = "chat"
            }.ToJsonString());
            var events = new List<Narad.Contracts.NaradPersistedEvent>();
            await foreach (var item in chat.StreamChatAsync(request.RootElement, cancellationToken: TestContext.Current.CancellationToken))
                events.Add(item);
            Assert.DoesNotContain(events, item => item.EventType == Narad.Contracts.NaradEventTypes.RunError);
            Assert.Contains(events, item => item.EventType == Narad.Contracts.NaradEventTypes.RunFinished);
            Assert.NotEmpty(provider.Invocations);
            Assert.All(provider.Invocations, name => Assert.Equal(tag, name));
            provider.Invocations.Clear();
        }
    }

    private sealed class ModelEchoProvider : IAiClientProvider
    {
        public string ProviderType => "ollama";
        public List<string> Invocations { get; } = [];
        public IChatClient TryCreate(JsonObject settings, string modelName, string? apiKey)
            => new ObservationClient { OnRequest = () => Invocations.Add(modelName) };
    }

    private sealed class FakeProvider(IChatClient client, string providerType = "ollama") : IAiClientProvider
    {
        public string ProviderType => providerType;
        public IChatClient TryCreate(JsonObject settings, string modelName, string? apiKey) => client;
    }
    private sealed class FixedConfiguration(string modelName = "test") : IPlatformConfigurationProvider
    {
        public PlatformConfiguration GetCurrent() => new()
        {
            Agents = [new AgentDefinition { Id = "helper", Name = "Helper", ModelId = "model" }],
            Models = [new ModelDefinition { Id = "model", ProviderId = "provider", ModelName = modelName }],
            Providers = [new ProviderDefinition { Id = "provider", Type = "ollama", Settings = new() { ["base_url"] = "http://localhost:11434/" } }],
        };
    }
    private sealed class Catalogue(params AIFunction[] tools) : IAgentToolCatalog
    {
        public ValueTask<IReadOnlyList<AIFunction>> BuildToolsAsync(AgentToolContext context, CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<AIFunction>>(tools);
        public ValueTask<AgentRunToolSet> BuildRunToolsAsync(AgentToolContext context, AgentToolSurfaceCatalogue? pinned, CancellationToken ct) => ValueTask.FromResult(new AgentRunToolSet(tools, new(), "test"));
        public ValueTask<AIFunction> BuildPinnedToolAsync(AgentToolContext context, AgentToolSurfaceCatalogue pinned, string expectedHash, string toolName, string? connectorId, CancellationToken ct) => ValueTask.FromResult(tools.Single(tool => tool.Name == toolName));
    }
    private sealed class MutableClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 29, 0, 3, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private sealed class FixedNotes : IInjectedMemoryContextBuilder
    {
        public string Build(IReadOnlyList<InjectedMemoryFact> facts) => "unique-private-note";
    }
    private sealed class Persona : IPersonaSettingsReader { public JsonObject ResolveProfile(string agentId) => new(); }
    private sealed class Skills : IEffectiveSkillManifestResolver
    {
        public IReadOnlyList<EffectiveSkillManifestEntry> Resolve(PlatformConfiguration configuration, AgentDefinition agentDefinition, string? actingUserId) => [];
    }
    private sealed class InvocationSettings : IToolInvocationSettingsResolver
    {
        public ResolvedToolInvocationSettings ResolveForAgent(string? agentId) => new(true, false, 1);
        public ResolvedToolInvocationSettings Resolve(AgentRuntimeDefinition? agentRuntime) => new(true, false, 1);
    }
    private sealed class Capabilities : IModelCapabilityService
    {
        public ValueTask<ModelCapabilityProfile> GetOrProbeAsync(ModelCapabilityKey key, IChatClient rawClient, CancellationToken ct = default)
            => ValueTask.FromResult(ModelCapabilityProfile.CreateNew(key, new(), new()));
        public ValueTask RecordObservationAsync(ModelCapabilityKey key, RuntimeObservation observation, CancellationToken ct = default) => ValueTask.CompletedTask;
    }
    private sealed class Workspace(string hostPath = "/workspace") : IWorkspaceRuntimeTool
    {
        public WorkspaceRuntimeContext DescribeAgentWorkspace(string agentId, string? userId = null) => new("agent", agentId, userId, hostPath, "/workspace", "/workspace", "test", 120, [], new Dictionary<string, string>());
        public WorkspaceRuntimeContext RebuildAgentWorkspace(string agentId, string? userId = null) => DescribeAgentWorkspace(agentId, userId);
        public bool DeleteAgentWorkspace(string agentId) => throw new NotSupportedException();
        public Task<WorkspaceSandboxSession> SpawnAgentSandboxAsync(string agentId, string? userId = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<WorkspaceSandboxSession> InspectAgentSandboxAsync(string agentId, string? userId = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<WorkspaceCommandResult> RunAgentShellAsync(string agentId, string command, string? userId = null, int? timeoutSeconds = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task CloseAgentSandboxAsync(string agentId, string? userId = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
