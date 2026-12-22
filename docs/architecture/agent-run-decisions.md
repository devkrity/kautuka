# Agent runs, mobile and file delivery

Read this before changing agent execution, Narad, mobile access or connector delivery. Update the affected decision and its regression check in the same commit as a behaviour change. Link the implementation and the test. If a decision changes, explain why. Keep private installation details, credentials and local test data out of this file.

## Ownership

When moving a responsibility, trace its old callers, settings, tests, restart behaviour and documentation in the same change. An alternate route needs a reason to exist. Test production entry points. A no-op overload or a second implementation called only from a test does not establish production behaviour.


| Responsibility | Owner | Regression to prevent |
| --- | --- | --- |
| Sessions, run state, tool selection policy, approvals and durable events | Gateway | A client guesses completion from silence or a connector implements its own approval path. |
| Chat, session and run synchronisation | Narad | Polling replaces live events, or reconnect loses the last answer. Settings continue to use their own APIs. |
| Identity, device pairing and mobile transport | Remote host and Gateway | Public port forwarding, middleware operated by the project, or a separate APK for each install. |
| Workspace grants, mounts, runtime isolation, revocation and container lifecycle | Manager | Treating the agent sandbox as a connector permission. |
| Document access, formatting, validation, inspection, saving and rendering | Office connector | Gateway parses Office operations, renders a preview or saves connector output on its behalf. |
| Choosing actions and correcting tool arguments | Model | A harness silently rewrites tool calls, guesses files, fabricates a successful result or hides the actual error. |
| Provider upload and delivery outcome | ChannelHost | A Telegram or Slack upload forces every chat client to maintain a duplicate file. |

## File lifecycle

1. Manager runs a local connector in its own container. **No access** mounts no agent files. **Can read** mounts read-only. **Can edit** permits working file changes and deletion. Chat attachments remain read-only and internal files stay hidden. A remote connector gets no workspace mount. Skills can use an isolated runtime or the agent sandbox. SuperExec retains its sandbox and approval controls.
   On rootless Linux, use the default workload user namespace and the shared workspace group for both file grants. With Podman 5.8.9, a separate keep-id namespace left only loopback visible at the OCI network hook. Keep the hook fail-closed. Test a writable connector through Manager with the hook active, then verify attachment protection and grant revocation.
2. Honour an existing explicit edit grant only for its original owner, agent, connector and workspace. An old sandbox selection is not an edit grant. Reconcile running containers on revocation and restart. Check pending approvals against the current scope.
3. Office writes the file in its granted workspace. Verify the installed digest, eight create/edit skills, ten native MCP functions, and the actual file saved. Saving does not publish it. Check the exact filename before further operations.
4. The Gateway lists built-in functions together. `list_conversation_files` and `send_file_to_chat` use the existing **Disabled**, **Ask me first** and **Trusted** function controls. Both default to Trusted. The separate `read_file` function defaults to **Ask me first**. Use the same per-agent controls for all three. Listing is paged, excludes unsent uploads and grants no file access. Keep file inventories out of the initial prompt.
5. `send_file_to_chat` links an allowed working filename to the current conversation. The existing conversation asset row holds metadata and a reference. Do not copy working bytes into `attachments/`, rename the file again or let a connector publish a guessed workspace path. Uploaded attachments and existing stored downloads retain their original storage semantics.
6. Browser and Android use the authenticated session asset URL. Resolve the reference at download time. Recheck owner, session, agent, containment, link safety and size. An in-place edit is visible on the next download. Moving or deleting the file makes the link unavailable. Reusing the same path makes the link point to the replacement. Deleting a conversation must not delete the working file.
7. A Narad file block carries the authorised asset ID. Only the Gateway binds it. The channel projector preserves the exact source thread and configured owner DM mirrors. A replay must not send another copy to the same destination.
8. For a linked working file, ChannelHost verifies the recipient and requests the file before the provider action. The Gateway serves only the original scoped outbox reference over the existing authenticated gRPC stream. No new listener, file path supplied by ChannelHost, or provider credential in Gateway is needed. ChannelHost verifies the transfer and uploads to Telegram or Slack. A provider upload is a point-in-time delivery. Later edits affect the chat link, never a file already uploaded. Preserve idempotency and distinguish definite non-delivery from an uncertain outcome.

The shared session URL works without enabling the skill sandbox. It grants access only to the referenced file. The separate agent file browser still applies its own sandbox access rules. Keep the difference explicit when testing downloads.

The previous snapshot implementation reused the upload writer because channel delivery needed bytes. That coupled storage to presentation and could give a second filename to the same document. The previous browser selector discarded the asset ID and projection assumed a materialised view path. Test the event, download and provider transfer together.

## Skill placement and file access

Use **Where it runs** to select **Isolated** or **In agent sandbox**. Only the isolated choice shows **Agent Files**. Disabled, Ask first and Trusted remain independent. Skills still require sandbox capability to be enabled.

| Placement | Agent Files | Effective workspace |
| --- | --- | --- |
| Isolated | No access | Private writable workspace for the user, agent and skill |
| Isolated | Can read | Agent workspace mounted read-only |
| Isolated | Can edit | Writable working files, with read-only mounts for attachments and the internal directory containing staged skill packages |
| In agent sandbox | Inherited | Existing agent workspace and its permissions, including writable attachments |

Keep the single saved skill context. The original **Isolated with access to Agent Files** mode introduced in `04177c75` was read-only. The owner requested a migration to **Can edit** for those legacy skill grants. Decode the old skill value `OwnContextWithAgentFiles` as `OwnContextWithEditableAgentFiles`. New read-only grants use `OwnContextWithReadOnlyAgentFiles` so future loads preserve them. Missing or null saved context stays isolated without agent files. Explicit sandbox placement stays in the sandbox. The same legacy string on a **connector** continues to mean read-only.

Read and edit containers have different identities. Reject stale execution contexts, retire containers outside desired state and never let skill cleanup rebuild or delete the shared workspace. Check [skill settings](../../src/frontend/web/src/test/AgentForm.skills.test.tsx), [saved context migration](../../src/tests/Kautuka.IntegrationTests/AgentToolingFingerprintTests.cs) and [Podman mounts](../../src/tests/Kautuka.IntegrationTests/PodmanContainerToolTests.cs) when changing placement.

## Skill-scoped connector tools

For a connector skill, an optional space-separated list in SKILL.md frontmatter associates native functions with the skill. For example:

```yaml
metadata:
  kautuka-tools: "inspect_document edit_pptx render_document"
```

This is a Kautuka discovery convention. It confers no permission. Match names exactly against the same connector's permitted tools. Keep ordinary tools visible. A shared tool is available after any associated skill loads. Keep the complete policy-wrapped catalogue pinned for audit and approval recovery, and advertise just the visible subset to the provider.

A successful `load_skill` or `read_skill_resource` for a connector skill adds its permitted functions to the next MAF model request. A follow-up prompt can reuse a resource path from conversation history. Failed reads disclose nothing. Reject guessed same-batch invocations. Keep activation local to the run, checkpoint skill IDs for approval recovery and intersect them with the available functions on resume. A new prompt starts fresh. Verify the actual provider payload before and after activation, including under streaming.

## Office and provider feedback

The [Office specialist previews](../../mcps/office-specialists/README.md) each expose a filename lookup at the start of a run. Word, Excel and PowerPoint authoring tools become available through their respective skills. Verify lookup from a fresh conversation and confirm that a failed skill resource read leaves the tool set unchanged. Keep overlapping authoring connectors off the same test agent. See [specialist acceptance results](../../mcps/office-specialists/ACCEPTANCE.md).

The combined Office 4.1 connector exposes separate creation and editing skills for DOCX, XLSX, PPTX and PDF. The isolated connector owns its native functions, numbered revisions, validation and preview rendering. Verify the installed image digest and open the delivered files independently. Check that the first model request contains skill summaries and no Office schemas. Never infer success from a finished run alone.

Use [the shared import mapping](../../src/backend/Kautuka.Gateway/Domain/Connectors/ConnectorImportRequests.cs) for connector validation and activation. Keep caller authorization, local discovery inputs and hosted provenance checks in their respective flows. Hosted validation must never inherit caller credentials or test environment values.

### Reading and sharing files

- A local connector or skill can write working files only with its existing grant. It returns the exact filename. The model can call [read_file](../../src/backend/Kautuka.Gateway/Infrastructure/Agents/BuiltInToolProvider.cs) for an exact working filename or `attachments/<filename>` in this conversation. Refuse ambiguous names, unshared uploads, other sessions, path traversal and disabled agents. Reading for a model does not publish anything. Check the selected provider before trusting an agent with private files.
- [The file reader](../../src/backend/Kautuka.Gateway/Domain/Assets/ViewAttachmentReader.cs) uses ordinary text, the existing internal [MarkItDown client](../../src/backend/Kautuka.Gateway/Infrastructure/Assets/MarkItDownMcpClient.cs) for supported documents, or one result-bound image handoff. Send only the selected document to the configured parser. Use its configured tool name directly. Discovery remains a health check. Do not infer a tool from its name or give a connector a general callback into Gateway.
- For legacy returned file blocks, Manager stages each result in a unique directory. A connector file ID is local to the result. An automatic attachment read requires Trusted on the pinned and current reader policies. Explicit MCP previews are already part of the invoking tool’s result. They grant no file access. A user declining a call closes it without executing the tool or turning the decision into an execution failure.
- [Manager](../../src/backend/Kautuka.Manager.RuntimeContainer/Hosting/ConnectorFileAccess.cs) verifies both read and edit grants at launch and after startup. Reconcile both types on revocation and restart. Treat an unlabelled old file mount as stale. Test with [real isolated containers](../../src/tests/Kautuka.IntegrationTests/WorkspaceContainerConnectorExecutionServiceTests.cs).
- Regression checks include [reader defaults](../../src/tests/Kautuka.IntegrationTests/AgentToolingFingerprintTests.cs), [attachment isolation](../../src/tests/Kautuka.IntegrationTests/ViewFileMaterializerTests.cs), [image handoff](../../src/tests/Kautuka.IntegrationTests/ViewAttachmentReaderTests.cs) and [MCP result handling](../../src/tests/Kautuka.IntegrationTests/McpAgentToolProviderTests.cs). Reject invalid arguments before invocation. Use the canonical root agent for tool replay when known, retaining gap checks and restart discovery.

Preserve native MCP images through the normal and approved tool paths. Bound image sizes and history. Text-only models still need useful feedback. A legacy file receipt must never replace the connector’s entire response. Send the actual tool error back to the model, subject to normal secret handling. A failed operation is not permission for the harness to repair arguments or retry a side effect.

## Run and mobile behaviour

- Use one Android app. The owner sets up the private network once. Member invitations are single use with independent confirmation, including away from home. Preserve pairing across an upgrade. A paired device reconnecting must not be shown the initial pairing flow.
- Group chats by agent, retain identity colours and icons, and remember the last conversation. Ask Kautuka should offer the last conversation, a new one with that agent, or another destination. Never send selected text to a guessed destination.
- Show sending, queue, streaming progress, approvals, completion, cancellation and failure from the same run. Reset displayed turn numbers per run. Render supported progress events. Reconcile missed events after backgrounding. Do not report a disconnect on every transient transport interruption.
- Keep agent settings, agent-as-a-tool visibility, provider and model selection, reasoning overrides and connector controls consistent with the browser. Verify Android keyboard insets, jump to latest, copy, Markdown, timestamps, theming, notifications and biometric lock on real devices where possible.
- Measure queue, credentials, model discovery, container startup, first token and final delivery separately. Reuse clients and connections. Check cache keys, invalidation and permission changes. Distinguish total tool calls across a run from concurrent calls. Measure context growth, tool schemas and repeated results before assigning latency to the provider.

## Checks to run before shipping

| Area | Evidence |
| --- | --- |
| File links and scope | [ConversationAssetFlowTests](../../src/tests/Kautuka.IntegrationTests/ConversationAssetFlowTests.cs) covers edits, missing files, owner and session boundaries. Check a disabled agent and a replaced link. |
| Channel delivery | [ChannelIngressServiceHardeningTests.Files](../../src/tests/Kautuka.IntegrationTests/ChannelIngressServiceHardeningTests.Files.cs) exercises projection, mirrors, retries and transfer. Also exercise a real provider in an authorised test destination before claiming end-to-end delivery. |
| Mounts | [WorkspaceContainerConnectorExecutionServiceTests](../../src/tests/Kautuka.IntegrationTests/WorkspaceContainerConnectorExecutionServiceTests.cs) plus the Linux Podman revocation test. Verify the old writer stops after Manager restarts. |
| UI | [Browser navigation tests](../../src/frontend/web/src/test/AgentPageV2.navigation.test.tsx) and [Android adapter tests](../../src/frontend/mobile/src/adapter.test.ts). Check one live run in both clients, including a long answer and a reconnect. |
| Office | [Office tests](../../mcps/kautuka-office/tests/) and [installation](../../mcps/kautuka-office/INSTALL.md). Test Gemma 4 12B and Gemini Flash Lite with real tools, synthetic documents, an image-only detail and independent native verification. Inspect every revision by name. Models can produce multiple successful but inconsistent edits. |
| Deployment | Compare the running binaries, installed MCPB digest and APK signing identity with the tested builds. A Gateway restart alone does not install a new connector. Check approvals, workflow checkpoints, journal continuity, pairing, credentials and grants before and after. |

See [execution](execution.md), [mobile sessions](mobile-sessions.md), [Android streaming](android-streaming.md) and [runtime](../reference/runtime.md) for implementation details. These checks describe acceptance criteria. Record actual results separately and distinguish fixtures, isolated containers, live providers and phone tests.
