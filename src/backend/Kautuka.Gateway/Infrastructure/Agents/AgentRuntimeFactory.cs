using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Runtime;
using Kautuka.Gateway.Domain.Sandbox;
using Kautuka.Gateway.Domain.Sessions;
using Kautuka.Gateway.Domain.Skills;
using Kautuka.Gateway.Domain.Stores;

using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

using Kautuka.Gateway.Domain.Observability;

namespace Kautuka.Gateway.Infrastructure.Agents;

internal interface IAgentRuntimeFactory
{
    ValueTask<AgentRuntimeResult> BuildAsync(
        string agentId,
        string sessionId,
        string? userId,
        string? stageTransitionId,
        IReadOnlyList<InjectedMemoryFact> memoryFacts,
        bool isContinuationResume,
        bool requireApprovalForAllTools,
        string? sessionStateOverrideJson,
        string? effectiveBehaviorOverrideJson,
        CancellationToken ct, string? executionSource = null, string? ownerQuestion = null);

    ValueTask SaveSessionAsync(AgentRuntime runtime, CancellationToken ct);
}

internal sealed class AgentRuntimeFactory(
    IPlatformConfigurationProvider configProvider,
    KautukaAiClientFactory aiClientFactory,
    IWorkspaceRuntimeTool workspaceTool,
    IAgentToolCatalog toolCatalog,
    IInjectedMemoryContextBuilder memoryContextBuilder,
    IEffectiveSkillManifestResolver effectiveSkillManifestResolver,
    IProviderPathTelemetryChatClientDecorator providerPathTelemetryChatClientDecorator,
    IPersonaSettingsReader personaSettingsReader,
    ISamplingPolicyResolver samplingPolicyResolver,
    MafSessionStore mafSessionStore,
    IModelCapabilityService capabilityService,
    IToolInvocationSettingsResolver toolInvocationSettingsResolver,
    IServiceProvider serviceProvider,
    ILogger<AgentRuntimeFactory> logger,
    IGatewaySettingsStore? settingsStore = null, GatewayState? state = null, TimeProvider? clock = null) : IAgentRuntimeFactory
{
    /// <summary>
    /// Increment this when capability probe logic changes in a way that
    /// makes prior cached probes invalid.
    /// </summary>
    private const int probeSchemaVersion = 1;
    private const string providerPathClientType = "IChatClient";
    private static readonly Action<ILogger, string, string, string, Exception?> logOtelWrappersConfigured =
        LoggerMessage.Define<string, string, string>(
            LogLevel.Information,
            new EventId(6201, nameof(AgentRuntimeFactory)),
            "Agent runtime OpenTelemetry wrappers configured. AgentId={AgentId}, ProviderId={ProviderId}, Model={Model}");
    private static readonly Action<ILogger, string, bool, bool, int, Exception?> logToolInvocationPolicyApplied =
        LoggerMessage.Define<string, bool, bool, int>(
            LogLevel.Information,
            new EventId(6202, nameof(AgentRuntimeFactory)),
            "Agent runtime tool invocation policy applied. AgentId={AgentId}, AllowMultipleToolCalls={AllowMultipleToolCalls}, AllowConcurrentInvocation={AllowConcurrentInvocation}, MaxParallelTools={MaxParallelTools}");

    public async ValueTask<AgentRuntimeResult> BuildAsync(
        string agentId,
        string sessionId,
        string? userId,
        string? stageTransitionId,
        IReadOnlyList<InjectedMemoryFact> memoryFacts,
        bool isContinuationResume,
        bool requireApprovalForAllTools,
        string? sessionStateOverrideJson,
        string? effectiveBehaviorOverrideJson,
        CancellationToken ct, string? executionSource = null, string? ownerQuestion = null)
    {
        PlatformConfiguration config = configProvider.GetCurrent();
        bool captureMessageContent = GatewayFailureDiagnostics.CaptureEnabled(config.System.Observability.CaptureMessageContent);
        using IDisposable failureCapture = GatewayFailureDiagnostics.BeginCapture(captureMessageContent);

        AgentDefinition? agentDef = config.Agents.FirstOrDefault(a =>
            string.Equals(a.Id, agentId, StringComparison.Ordinal));
        if (agentDef is null)
            return AgentRuntimeResult.Failure(AgentRuntimeError.AgentNotFound,
                $"Agent '{agentId}' not found in configuration.");

        EffectiveRunBehavior? resumedBehavior = DeserializeEffectiveBehavior(effectiveBehaviorOverrideJson);

        string resolvedModelId = resumedBehavior?.ModelId ?? agentDef.ModelId;
        ModelDefinition? modelDef = config.Models.FirstOrDefault(m =>
            string.Equals(m.Id, resolvedModelId, StringComparison.OrdinalIgnoreCase));
        if (modelDef is null)
            return AgentRuntimeResult.Failure(AgentRuntimeError.ModelNotFound,
                $"Model '{resolvedModelId}' for agent '{agentId}' not found.");

        string resolvedProviderId = resumedBehavior?.ProviderId ?? modelDef.ProviderId;
        ProviderDefinition? providerDef = config.Providers.FirstOrDefault(p =>
            string.Equals(p.Id, resolvedProviderId, StringComparison.OrdinalIgnoreCase));
        if (providerDef is null)
            return AgentRuntimeResult.Failure(AgentRuntimeError.ProviderNotFound,
                $"Provider '{resolvedProviderId}' for model '{resolvedModelId}' not found.");

        IChatClient? rawChatClient = await aiClientFactory.TryCreateAsync(providerDef, modelDef.ModelName, ct).ConfigureAwait(false);
        if (rawChatClient is null)
            return AgentRuntimeResult.Failure(AgentRuntimeError.ClientCreationFailed,
                $"Could not create chat client for provider '{providerDef.Id}'. Check API key and provider settings.");

        IChatClient chatClient = rawChatClient;
        try
        {
#pragma warning disable CA2000 // The chat client pipeline owns the provider.
            chatClient = rawChatClient = new ModelFailureChatClient(rawChatClient, logger, modelDef.ModelName, captureMessageContent).AsBuilder()
#pragma warning restore CA2000
                .UseOpenTelemetry(sourceName: "Experimental.Microsoft.Extensions.AI",
                    configure: telemetry => telemetry.EnableSensitiveData = captureMessageContent)
                .Build();

            if (logger.IsEnabled(LogLevel.Information))
            {
                logOtelWrappersConfigured(logger, agentId, providerDef.Id, modelDef.ModelName, null);
            }

            var capKey = new ModelCapabilityKey(
                ProviderId: providerDef.Id,
                BaseUrl: KautukaAiClientFactory.GetBaseUrl(providerDef),
                ModelId: modelDef.ModelName,
                ModelDigest: null,
                ProbeSchemaVersion: probeSchemaVersion);

            ModelCapabilityProfile capabilityProfile =
                await capabilityService.GetOrProbeAsync(capKey, rawChatClient, ct).ConfigureAwait(false);
            // ── End capability pipeline ──────────────────────────────────────────

            // ── Compatibility telemetry middleware ───────────────────────────────
            var pathKey = new ProviderPathKey(
                ProviderType: providerDef.Type.ToUpperInvariant(),
                EndpointKey: KautukaAiClientFactory.GetBaseUrl(providerDef).AbsoluteUri,
                ClientType: providerPathClientType,
                ModelKey: modelDef.ModelName);

            GatewayUser? actingPerson = state?.Users.Values.FirstOrDefault(user => user.Id == userId);
            bool canChangeModel = state is null || (state.Agents.TryGetValue(agentId, out GatewayAgent? storedAgent)
                && GatewayOwnershipAccess.CanManageAgent(actingPerson, storedAgent));
            chatClient = providerPathTelemetryChatClientDecorator.Decorate(rawChatClient, pathKey, canChangeModel);
            // ── End compatibility middleware ──────────────────────────────────────
            IReadOnlyList<EffectiveSkillManifestEntry> effectiveSkillManifest = effectiveSkillManifestResolver.Resolve(config, agentDef, userId);
            JsonObject personaProfile = personaSettingsReader.ResolveProfile(agentId);
            EffectivePersonaProfile persona = BuildPersonaProfile(personaProfile);
            HelperSetupTemplates copy = resumedBehavior?.PromptSnapshot is { } saved
                ? new HelperSetupTemplates(saved.Templates) : HelperSetupTemplates.Load(settingsStore);
            string? savedSource = resumedBehavior?.PromptSnapshot?.ExecutionSource;
            if (isContinuationResume && string.IsNullOrWhiteSpace(savedSource)
                && state?.Sessions.TryGetValue(sessionId, out GatewaySession? sourceSession) == true)
                savedSource = sourceSession.Messages.LastOrDefault(message => message.Role == "user" && !message.Internal)?.Source;
            string source = !string.IsNullOrWhiteSpace(savedSource) ? savedSource : isContinuationResume ? "unknown" : executionSource ?? "web";
            // Older prompt snapshots persisted the provider id as their presentation source.
            // Resolve only against current provider metadata; unknown archived sources stay automated.
            bool historicChannel = isContinuationResume && (serviceProvider.GetService<Kautuka.Gateway.Domain.Channels.IChannelAttachmentRegistry>()
                ?.GetActiveChatRegistrations(userId ?? string.Empty).Any(registration => string.Equals(registration.ChannelType, source, StringComparison.OrdinalIgnoreCase)) == true);
            string promptSource = historicChannel ? "channel" : source;
            string zone = RegionalSettings.EffectiveZone(settingsStore, userId, config.System.TimeZone);
            EffectiveRuntimeGrounding runtimeGrounding = HelperPromptComposer.Grounding(config.System.Locale, zone, clock ?? TimeProvider.System, copy);
            string memoryContext = resumedBehavior?.PromptSnapshot?.Notes ?? resumedBehavior?.MemoryContext ?? memoryContextBuilder.Build(memoryFacts);
            string skillAdvertisingContext = resumedBehavior?.PromptSnapshot is null
                ? resumedBehavior?.SkillAdvertisingContext ?? ChatExecutionHelpers.BuildSkillAdvertisingContext(effectiveSkillManifest, copy) : string.Empty;
            ResolvedToolInvocationSettings invocation = resumedBehavior?.Tooling is { } persistedTooling
                ? ToolInvocationSettings.FromSnapshot(
                    persistedTooling.AllowMultipleToolCalls,
                    persistedTooling.AllowConcurrentInvocation,
                    persistedTooling.MaxParallelTools)
                : toolInvocationSettingsResolver.Resolve(agentDef.Runtime);
            string toolCallGuidance = GeminiParallelToolCallGuidance.Build(
                providerDef.Type,
                invocation.AllowMultipleToolCalls);
            EffectiveSamplingPolicy samplingPolicy = resumedBehavior?.SamplingPolicy ?? samplingPolicyResolver.Resolve(ReadPersonaTemperature(personaProfile));
            // Approvals resume with the original run's choice, even after an edit.
            if (resumedBehavior is null && !isContinuationResume)
                samplingPolicy = ReasoningControls.Resolve(samplingPolicy, providerDef.Type, modelDef, agentDef.Runtime.Reasoning);

            AgentToolContext toolContext = WorkspaceTooling.BuildAgentToolContext(
                workspaceTool, agentDef, agentId, sessionId, userId, stageTransitionId, effectiveSkillManifest: effectiveSkillManifest)
                with
            {
                IncludedMemoryTokens = Kautuka.Gateway.Domain.Sessions.SessionContextEstimator.EstimateTextTokens(memoryContext),
                OwnerQuestion = ownerQuestion,
                Disclosure = new SkillToolDisclosure(),
                PrivateReply = !isContinuationResume && Kautuka.Gateway.Domain.Memory.RetainedChatSearch.IsPrivateReply(executionSource, stageTransitionId),
            };
            if (resumedBehavior is not null && resumedBehavior.Tooling.Definitions is null)
                throw new InvalidOperationException("This run has no saved tool definitions. Start a new run.");
            AgentRunToolSet toolSet = await toolCatalog.BuildRunToolsAsync(toolContext, resumedBehavior?.Tooling.Definitions, ct).ConfigureAwait(false);
            if (resumedBehavior is not null && !string.Equals(resumedBehavior.Tooling.DefinitionsHash, toolSet.Hash, StringComparison.Ordinal))
                throw new InvalidOperationException("The saved tool definitions changed. Start a new run.");
            IReadOnlyList<AIFunction> tools = toolSet.Tools;
            tools = ApplyPersistedToolSurface(tools, resumedBehavior?.Tooling);
            if (requireApprovalForAllTools)
            {
                tools = tools.Select(tool => tool is ApprovalRequiredAIFunction
                    ? tool
                    : new ApprovalRequiredAIFunction(tool)).ToArray();
            }
            tools = ConcurrencyLimitedAIFunction.Apply(tools, invocation.ConcurrencyLimit);
            if (logger.IsEnabled(LogLevel.Information))
            {
                logToolInvocationPolicyApplied(
                    logger,
                    agentId,
                    invocation.AllowMultipleToolCalls,
                    invocation.AllowConcurrentInvocation,
                    invocation.MaxParallelTools,
                    null);
            }

            GatewayUser? owner = state?.Users.Values.FirstOrDefault(user => user.Id == agentDef.OwnerUserId);
            GatewayUser? person = state?.Users.Values.FirstOrDefault(user => user.Id == userId);
            var connectorIds = toolSet.Catalogue.Entries.Where(entry => entry.Source == AgentToolSurfaceSources.Mcp).Select(entry => entry.SourceId).ToHashSet(StringComparer.Ordinal);
            string[] connectors = config.McpServers.Where(server => connectorIds.Contains(server.Id)).Select(server => server.Name).Order(StringComparer.Ordinal).ToArray();
            string baseInstructions = resumedBehavior?.PromptSnapshot?.BaseInstructions ?? HelperPromptComposer.BuildBase(copy, agentDef, personaProfile, owner,
                state?.OrganizationSettings ?? new GatewayOrganizationSettings(), toolSet.Catalogue, connectors, skillAdvertisingContext, toolCallGuidance);
            var dynamicTemplates = new JsonObject();
            foreach (string key in new[] { "person", "automated_person", "time", "unknown_time" })
                dynamicTemplates[key] = copy.ToJson()[key]?.DeepClone();
            var snapshot = new HelperPromptSnapshot(1, baseInstructions, memoryContext, source, dynamicTemplates);
            string suffix = HelperPromptComposer.Suffix(copy, memoryContext, person, promptSource, runtimeGrounding);
            var chatOptions = new ChatOptions
            {
                Instructions = baseInstructions,
                Temperature = samplingPolicy.Temperature,
                TopP = samplingPolicy.TopP,
            };
            ReasoningControls.Apply(chatOptions, providerDef.Type, samplingPolicy);
            if (tools.Count > 0)
            {
                chatOptions.Tools = [.. tools];
                chatOptions.ToolMode = ChatToolMode.Auto;
                chatOptions.AllowMultipleToolCalls = invocation.AllowMultipleToolCalls;
            }

            EffectiveRunBehavior effectiveBehavior = resumedBehavior ?? BuildEffectiveBehavior(
                agentDef,
                providerDef,
                modelDef,
                persona,
                runtimeGrounding,
                samplingPolicy,
                string.IsNullOrEmpty(memoryContext) ? 0 : memoryContext.Split('\n').Count(line => line.StartsWith("- ", StringComparison.Ordinal)),
                tools,
                invocation,
                toolSet);

            var activeSkills = resumedBehavior?.Tooling.ActiveConnectorSkills ?? [];
            if (chatOptions.Tools is not null && toolContext.Disclosure.Configure(
                effectiveSkillManifest, toolSet.Catalogue, chatOptions, activeSkills))
            {
                effectiveBehavior = effectiveBehavior with
                {
                    Tooling = effectiveBehavior.Tooling with { ActiveConnectorSkills = activeSkills },
                };
            }

            var historyProvider = new InMemoryChatHistoryProvider(new InMemoryChatHistoryProviderOptions());
            var agentOptions = new ChatClientAgentOptions
            {
                Id = agentId,
                Name = agentDef.Name,
                // Same-session conversational context is always retained.
                ChatHistoryProvider = historyProvider,
                AIContextProviders = [new HelperRunContextProvider(suffix)],
                ChatOptions = chatOptions,
                AllowConcurrentInvocation = invocation.AllowConcurrentInvocation,
                // FICC is all-or-nothing: if any tool in a response is ApprovalRequiredAIFunction,
                // Disable…=true converts ALL FunctionCallContent to ToolApprovalRequestContent.
                // Bypass (false) lets unwrapped MCP/connectors run before HITL cards exist, so
                // interrupt.requested waits on the fetch. Keep the pack on the interrupt path.
                DisableApprovalNotRequiredFunctionBypassing = true,
            };

#pragma warning disable CA2000
            chatClient = new ConnectorImageChatClient(chatClient,
                aiClientFactory.SupportsImageInput(providerDef.Type, modelDef));

            chatClient = new MalformedToolCallChatClient(new ModelTurnProgressChatClient(chatClient));
#pragma warning restore CA2000

            // MEAI's Trace logger can write tool arguments independently of the span opt-in.
            AIAgent agent = chatClient
                .AsAIAgent(agentOptions, loggerFactory: NullLoggerFactory.Instance)
                .AsBuilder()
                .UseOpenTelemetry(sourceName: "Experimental.Microsoft.Agents.AI",
                    configure: telemetry => telemetry.EnableSensitiveData = captureMessageContent)
                .Build(serviceProvider);

            AgentSession agentSession;
            if (!string.IsNullOrEmpty(sessionId))
            {
                if (!string.IsNullOrWhiteSpace(sessionStateOverrideJson))
                {
                    JsonElement overrideState = ParseSessionStateOverride(sessionStateOverrideJson, isContinuationResume);
                    agentSession = await agent.DeserializeSessionAsync(overrideState, cancellationToken: ct).ConfigureAwait(false);
                }
                else
                {
                    // If this is a new user message (not a continuation resume), start fresh to avoid
                    // carrying over orphaned tool calls from previous failed executions.
                    // When resuming interrupted runs, we must reuse the session with its full history.
                    if (isContinuationResume)
                    {
                        // This fallback only applies when we do not have an explicit checkpoint
                        // snapshot for the approval boundary. In that case we still need to strip
                        // stale approval content from the persisted maf session before deserializing.
                        JsonElement? stored = await mafSessionStore.LoadCleanedForApprovalResumeAsync(sessionId, ct).ConfigureAwait(false);
                        agentSession = stored.HasValue
                            ? await agent.DeserializeSessionAsync(stored.Value, cancellationToken: ct).ConfigureAwait(false)
                            : await agent.CreateSessionAsync(ct).ConfigureAwait(false);
                    }
                    else
                    {
                        JsonElement? stored = await mafSessionStore.LoadAsync(sessionId, ct).ConfigureAwait(false);
                        agentSession = stored.HasValue
                            ? await agent.DeserializeSessionAsync(stored.Value, cancellationToken: ct).ConfigureAwait(false)
                            : await agent.CreateSessionAsync(ct).ConfigureAwait(false);
                    }
                }
            }
            else
            {
                agentSession = await agent.CreateSessionAsync(ct).ConfigureAwait(false);
            }

            HelperSessionHistory.RemoveReplayedMessages(historyProvider, agentSession);
            if (state?.Sessions.TryGetValue(sessionId, out GatewaySession? storedSession) == true)
                HelperSessionHistory.SeedSummary(historyProvider, agentSession, storedSession);

            effectiveBehavior = effectiveBehavior with
            {
                RuntimeGrounding = runtimeGrounding,
                CombinedSystemContext = null,
                SerializedModelVisibleContext = null,
                SkillAdvertisingContext = null,
                ScopeContractContext = null,
                MemoryContext = null,
                SystemContextSections = [new("runContext", HelperPromptComposer.Suffix(copy, "", person, promptSource, runtimeGrounding))],
                PromptSnapshot = snapshot,
            };
            KautukaAgentSession.BindWorkspace(
                agentSession,
                toolContext.WorkspaceBinding.WorkspaceId,
                toolContext.WorkspaceBinding.ScopeType,
                toolContext.WorkspaceBinding.ScopeId,
                toolContext.WorkspaceBinding.UserId,
                toolContext.WorkspaceBinding.StageTransitionId);

            // Save only a size estimate for the prompt and advertised tool definitions.
            // The next admission check runs before it constructs the new runtime.
            int promptTokens = SessionContextEstimator.EstimateTextTokens(baseInstructions)
                + SessionContextEstimator.EstimateTextTokens(suffix);
            foreach (AIFunction tool in (chatOptions.Tools ?? []).OfType<AIFunction>())
                promptTokens += SessionContextEstimator.EstimateTextTokens(tool.Name)
                    + SessionContextEstimator.EstimateTextTokens(tool.Description)
                    + SessionContextEstimator.EstimateTextTokens(tool.JsonSchema.GetRawText());
            agentSession.StateBag.SetValue(MafSessionStore.PromptTokensKey, promptTokens.ToString(System.Globalization.CultureInfo.InvariantCulture));

            return AgentRuntimeResult.Success(
                new AgentRuntime(
                    agent,
                    agentSession,
                    sessionId,
                    agentId,
                    agentDef.Name,
                    capabilityProfile,
                    pathKey,
                    chatClient,
                    agentDef.SuperExecMode,
                    agentDef.Sandbox.Enabled,
                    effectiveBehavior,
                    requireApprovalForAllTools,
                    captureMessageContent));
        }
        catch
        {
            if (chatClient is IDisposable decoratedChatClient)
            {
                decoratedChatClient.Dispose();
            }

            throw;
        }
    }

    public async ValueTask SaveSessionAsync(AgentRuntime runtime, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(runtime);

        if (string.IsNullOrEmpty(runtime.SessionId)) return;
        IReadOnlyList<ChatMessage> history = runtime.HistoryProvider.GetMessages(runtime.Session);
        MafSessionJson.StripAgentRequestMessageAttributions(history);
        HelperSessionHistory.RemoveReplayedMessages(runtime.HistoryProvider, runtime.Session);
        history = runtime.HistoryProvider.GetMessages(runtime.Session);
        JsonElement serial = await runtime.Agent.SerializeSessionAsync(runtime.Session, cancellationToken: ct).ConfigureAwait(false);
        var size = SessionContextEstimator.Measure(history);
        await mafSessionStore.SaveAsync(runtime.SessionId, runtime.AgentId, "agent", serial, ct, size).ConfigureAwait(false);
    }

    internal static JsonElement ParseSessionStateOverride(string sessionStateOverrideJson, bool isContinuationResume)
    {
        JsonElement overrideState = JsonDocument.Parse(sessionStateOverrideJson).RootElement.Clone();
        return isContinuationResume
            ? MafSessionStore.StripApprovalContentItems(overrideState)
            : overrideState;
    }

    internal static EffectiveRunBehavior? DeserializeEffectiveBehavior(string? effectiveBehaviorOverrideJson)
    {
        if (string.IsNullOrWhiteSpace(effectiveBehaviorOverrideJson))
        {
            return null;
        }

        return JsonSerializer.Deserialize(effectiveBehaviorOverrideJson, KautukaJsonContext.Default.EffectiveRunBehavior);
    }

    internal static IReadOnlyList<AIFunction> ApplyPersistedToolSurface(
        IReadOnlyList<AIFunction> tools,
        EffectiveToolingSnapshot? persistedTooling)
    {
        if (persistedTooling is null)
        {
            return tools;
        }

        var allowedToolNames = new HashSet<string>(persistedTooling.ToolNames, StringComparer.OrdinalIgnoreCase);
        return [.. tools.Where(tool => allowedToolNames.Contains(tool.Name))];
    }

    private static EffectiveRunBehavior BuildEffectiveBehavior(
        AgentDefinition agentDef,
        ProviderDefinition providerDef,
        ModelDefinition modelDef,
        EffectivePersonaProfile persona,
        EffectiveRuntimeGrounding runtimeGrounding,
        EffectiveSamplingPolicy samplingPolicy,
        int memoryFactCount,
        IReadOnlyList<AIFunction> tools,
        ResolvedToolInvocationSettings invocation,
        AgentRunToolSet toolSet)
    {
        string[] toolNames = [.. tools.Select(static tool => tool.Name).OrderBy(static name => name, StringComparer.OrdinalIgnoreCase)];

        return new EffectiveRunBehavior(
            agentDef.Id,
            agentDef.Name,
            providerDef.Id,
            providerDef.Type,
            KautukaAiClientFactory.GetBaseUrl(providerDef).AbsoluteUri,
            modelDef.Id,
            modelDef.ModelName,
            persona,
            runtimeGrounding,
            samplingPolicy,
            [], null, null, null, null, null,
            memoryFactCount,
            new EffectiveToolingSnapshot(
                toolNames,
                toolNames.Length > 0 ? "Auto" : "None",
                invocation.AllowMultipleToolCalls,
                invocation.AllowConcurrentInvocation,
                invocation.MaxParallelTools,
                toolSet.Catalogue,
                toolSet.Hash));
    }

    private static EffectivePersonaProfile BuildPersonaProfile(JsonObject personaProfile)
        => new(
            ReadPersonaString(personaProfile, "style", "professional"),
            ReadPersonaString(personaProfile, "tone", "neutral"),
            ReadPersonaString(personaProfile, "verbosity", "concise"));

    private static string ReadPersonaString(JsonObject personaProfile, string propertyName, string fallback)
    {
        if (personaProfile[propertyName] is JsonValue value)
        {
            try
            {
                string? parsed = value.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(parsed))
                {
                    return parsed;
                }
            }
            catch (InvalidOperationException)
            {
            }
            catch (FormatException)
            {
            }
        }

        return fallback;
    }

    private static float? ReadPersonaTemperature(JsonObject personaProfile)
    {
        if (personaProfile["temperature"] is JsonValue value)
        {
            try
            {
                return (float)value.GetValue<double>();
            }
            catch (InvalidOperationException)
            {
            }
            catch (FormatException)
            {
            }
        }

        return null;
    }


}
