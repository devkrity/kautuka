# Execution model

Kautuka treats a run as a durable event-producing state machine. Browser streams, in-memory hubs, and UI state are delivery/projection mechanisms; they are not the run authority.

## Engineering principle — who decides what

**The model owns reasoning and decisions. Kautuka owns capability delivery, execution integrity, security, state and observability. Connectors own their domain operations and return accurate results and errors.**

The model interprets intent, discovers capabilities, chooses tools and arguments, interprets results, decides whether to retry or ask for help, and determines when the task is complete. Connectors validate their inputs and report what actually happened, including specific error details.

**The Gateway orchestrates. Each connector owns its domain behaviour end to end.** Keep a responsibility in one place unless independent connectors need the same protocol operation. For example, the Office connector chooses which pages to preview, renders the final document, describes changes and reports rendering failures. The Gateway enforces access and resource limits, records the actual saved names and carries the connector's result. Provider adapters encode supported content for their models. Adding another document format should require no Gateway change.

Container MCP tools may return a JPEG or PNG image block alongside text. The provider boundary takes the first supported image per result (up to 240 KiB, four per continuation) and removes its encoded data from the JSON before ordinary history processing. Image delivery is transient. A resumed call can use its text receipt and request another image from the connector. An explicit model `imageInput` setting takes precedence. Otherwise Ollama image delivery requires `vision` in the model’s `/api/show` capabilities. The first connector image triggers discovery once per runtime. Unavailable metadata leaves the text receipt intact. A file receipt may include up to 2,048 characters of connector feedback alongside the committed filenames.

The harness preserves the link between each call and its result, including across approval, checkpoint and resume. It preserves provider-required conversation state, enforces permissions and configured resource limits, and records progress without steering decisions. Cancellation, authorisation, idempotent delivery and safe handling of secrets remain runtime responsibilities.

When a model struggles, verify the request, authorised definitions, actual tool results, original errors, conversation state and effective provider settings before changing execution. Measure repeated calls without adding corrective prompts, behavioural retry rules, prompt-based tool selection or automatic reasoning changes. Keep diagnostics free of message contents and secrets.

Auto-Pilot startup preserves a pending pre-run decision when its request, run and owner match and the deadline is still valid or absent. A pending decision has no interrupted execution to recover. A stale run cannot be launched by approving its old request.

### Checking a model turn

Run usage sums the provider requests in the run. A tool result triggers another request that can include the same historical context, so cumulative input is not a context-window measurement. Compare each agent turn separately. When sending a conversation to Gemini, keep tool pairs, signatures and the current exchange intact. Omit prior unsigned reasoning from this outbound copy. The saved journal is unchanged.

A provider can return HTTP 200 and then fail within its response stream. Treat an Ollama chat error frame as a failure even after reasoning or other progress has arrived. Report malformed tool arguments separately from connector failures. Never echo raw provider diagnostics containing prompts or documents to clients. Never reconstruct a rejected tool call.

Display the public run failure next to the affected turn, including on replay and after partial text. A failure notice is separate from the assistant answer. Channel projections use a fixed description selected by error code to avoid forwarding diagnostic content or nested run failures.

Each sampled Gateway run span can include a `model.turn` event per provider request. It records elapsed milliseconds, input and output token counts when reported, whether the provider reported a length limit, and time to the first reasoning, text and tool content when observed. Offsets start after turn-start publication. They can overlap and include client-side stream consumption. They do not measure private reasoning or split provider queue time from network time. No text, tool arguments or file contents are attached to these events.

Narad still records active and terminal progress for each turn. A provider length stop with no usable answer or file produces `model_length_limit` instead of a generic empty response or tool failure. A length stop alone does not establish whether the provider reached the output cap or its context window.

## Canonical identity

`GatewayRuntimeEvent` carries the run, root run, agent, session, sequence, parent run/tool/session, continuation, checkpoint, resume phase, and optional channel identities needed to reconstruct lineage. Root runtime sequence is positive and strictly increasing.

Canonical event vocabulary includes run start/pause/finish/failure/delivery completion, user and assistant message lifecycle, reasoning, tool lifecycle/results, approval request/resolution, invocation lifecycle, and system/activity facts. The definitions live in `Domain/Models/GatewayModels.cs`. Persistence validates event envelopes and sequences, projection validates supported payload/order, and AAAT continuation separately validates exact relational lineage.

The versioned producer, payload, ordering, privacy, idempotency, and consumer inventory is maintained in the [Narad authority event catalogue](../reference/runtime-events.md) and the normative [Agent Interaction Protocol](../reference/agent-interaction-protocol.md).

The [Agent Interaction Protocol](../reference/agent-interaction-protocol.md) and [Kautuka adoption guide](../reference/agent-interaction-protocol-kautuka-adoption.md) define the current wire mapping, identifiers, replay/reattachment, approval sources, nested sequences, and fail-closed cases.

## Root run lifecycle

```mermaid
flowchart LR
    Start[run.started or run.resumed] --> Running
    Running -->|run.paused| Paused
    Running -->|run.finished| Finished
    Running -->|run.failed / stopped / aborted| Failed
    Paused --> DeliveryCompleted[run.delivery.completed]
    Finished --> DeliveryCompleted
    Failed --> DeliveryCompleted
    Paused -->|decision committed and continuation begins| Resumed[run.resumed under the same root]
```

A normal delivery records or resumes the user context, streams assistant/reasoning/tool events, commits one paused/finished/failed event, and then commits delivery completion. A continuation is a new delivery under the same root lineage. Stop is a durable server command against the exact agent/session/run. Browser abort is only a local delivery wake-up after the stop command is accepted.

A streamed turn can finish with a visible answer, a delivered file or a nonempty view. If the model ends with only reasoning, whitespace or a tool call that produced no deliverable, the Gateway emits `run.error` with code `empty_response`. A provider request deadline produces `run.error` with code `timed_out`.

When Narad reports a failed run, Gateway saves the failure for both initial and resumed runs and skips memory extraction. An Ollama 404 that identifies the configured model as missing prompts the user to install it or change the agent model. Other 404 responses point to the provider endpoint without exposing its response body.

### HITL durable commands

`trustThisRun` and `stopRun` share one authority across `POST /api/narad/v1/commands/resolve-interrupt`, thread commands, channel callbacks, and Narad resume:

- **Bypass (`trustThisRun`)** — staged in the same `GatewayApprovalStore.Resolve` transaction as the approval decision inside `approval_resolution_events` (`trust_this_run`, `bypass_user_id`). The resolution dispatcher applies the durable bypass upsert before publishing the canonical event or allowing continuation. Cleared when the root run reaches a terminal boundary (streaming finally and startup reconciliation). An optional in-process cache may exist; SQLite is authoritative.
- **Stop (`stopRun`, `stop-active-root`)** — staged in the same resolve transaction (`stop_run`, `stop_thread_id`, `stop_channel`, `actor`). The resolution dispatcher applies `IRunStopCommandService` (canonical `run.stop.requested` append) before marking side effects applied, publishing the canonical resolution event, or allowing continuation. The stop body carries audit fields only (`threadId`, `agentId`, `actor`, `channel`, `reason`, …); `runId` / `rootRunId` stay on the Narad envelope — putting reserved envelope keys in the body fails journal validation and blocks stop. `IRunStopRegistry` is a best-effort in-process wake only after the durable journal append; it is not replayed when no in-process execution exists to wake.

There is no process-local bypass registry or direct `RegisterStop` authority on resolution surfaces.

**Continuation gating** — `approval_continuation_jobs` are not leased while the matching `approval_resolution_events` row is unsafe: `status = dead_letter`, `published_at IS NULL`, or (when `stop_run` / `trust_this_run`) `side_effects_applied_at IS NULL`. Continuation proceeds only after canonical `ToolApprovalResolved` publish completes (`published_at` set; dispatcher marks `status = published`). Publish-only and side-effect dead letters block until operator recovery succeeds.

**Operator recovery (forward-only)** — dead-lettered resolution events are listed at `GET /api/runtime/approval-resolution-dead-letters` (AdminDiagnostics). `POST /api/runtime/approval-resolution-dead-letters/{eventId}/retry` resets a dead-letter row to `pending` (clears lease, error, and attempt state) while preserving `side_effects_applied_at` and any other already-applied markers, then synchronously wakes the resolution dispatcher. Retry is idempotent: already-published rows return conflict (`already_published`); already-pending rows return conflict (`already_pending`). This is forward-only recovery — it does not rewrite approval decisions or bypass durable side effects.

## Persistence and delivery

The root agent store allocates run and root sequences, inserts the runtime event, and inserts its outbox record in one transaction. `RuntimeEventPublisher` claims committed outbox records, mirrors nested events to the source/child agent store when required, publishes to the in-process stream hub, and marks delivery. Startup/background recovery discovers pending outbox work.

The live writer subscribes to the root stream, replays committed history, merges live and replayed events, deduplicates by event identity, buffers by root sequence, and rejects cross-root or duplicate-sequence input. Delivery ends only at the projected Narad terminal or canonical `run.delivery.completed` boundary.

### Files delivered to linked channels

A generated file belongs to its Kautuka session. The web download and channel deliveries use the same saved asset. The prompt can originate in web chat, Telegram or Slack. Gateway applies the session and owner checks and sends a file action to each authorized destination under the existing mirroring rules.

An explicit delivery request uses the same file-delivery service as automatic mirroring. The endpoint checks session ownership, the saved asset and the selected destination before queuing the transfer.

ChannelHost supplies the destination address and routing capabilities for each registration. Its adapters render the file action as a Telegram document or a Slack file upload and report the delivery outcome. A completed model run confirms creation of the asset. A provider receipt confirms delivery to that destination.

Gateway retries a temporary staging interruption once. After a confirmed temporary provider rejection, the outbox can make up to ten delivery attempts in total. If staging or delivery fails before publication, **Retry delivery** lets the same owner resend the saved file to that conversation and thread. Each button expires after two days and works once. If the provider might have published the file but returned no receipt, the channel reports that delivery is unconfirmed and directs the owner to Kautuka. Unsupported channels also direct the owner to the saved file.

## Narad projection

Stop requests identify the target run explicitly. When reading older journals, the public projection can recover a missing stop target from the run envelope and map the internal failed tool status to an error. The stored journal remains unchanged.

History replay removes exact duplicate assistant messages with the same ID, plaintext reasoning echoes and embedded file bytes. Automatic compaction accounts for the upcoming input and summary budget. It preserves the latest user request when the response alone exceeds the remaining space and avoids splitting open tool calls.

Gateway exposes capabilities, session watch/stream/history, workspace watch, run intents, and thread commands under `/api/narad/v1`.

`GET /api/narad/v1/workspace/watch` and session watch are peer projectors of the same canonical journal plus durable session messages. They preserve contiguous `rootRunId` boundaries in session-history order. `rootRuntimeSequence` orders events only inside one root; it must never be used as a session-wide sort key, because each subsequent root restarts that counter at 1. Pending approvals and interrupts are scoped to their owning root so a finished root cannot hide or block a newer live root on the same session.

Attach validates authentication, agent access, and session ownership before projecting canonical session history. Unresolved approvals are reconstructed only when their request and root pause are both committed. Approvals whose root has already recorded `run.finished` / `run.failed` are dropped so attach can follow a newer live root.

Root assistant content becomes standard Narad message events. Nested child assistant content is inspectable workflow/progress data rather than a second top-level assistant answer. Nested tools retain parent tool-call identity.

Tool completion is accepted only for an exact open tool call that already emitted `tool.call.started`. Framework results with a missing, unknown, or already-completed call ID are logged and discarded at the write boundary; Gateway never manufactures an empty-name system tool to accommodate them. Canonical replay remains strict and rejects orphan or duplicate terminal tool results.

Tool execution failure is a first-class terminal outcome, not a successful result containing error text. A failed framework `FunctionResultContent` becomes a typed `GatewayChatToolFailure` and is persisted as canonical `tool.call.failed` for the exact open call. The public code is `tool_execution_failed`. For explicit MCP error results the journal shows the first nonempty text block, limited to 2,048 characters. This may include connector-supplied file names or diagnostics. Connectors must keep secrets out of error text. The model retains the original result. Framework exceptions and failures without MCP text retain the generic message. Projection emits Narad `tool.call.finished` with a failure outcome and a versioned JSON content envelope:

```json
{
  "type": "kautuka.tool_failure",
  "version": 1,
  "code": "tool_execution_failed",
  "message": "Tool execution failed."
}
```

The same envelope shape represents other projected failures with their sanitized public code and message. Consumers may format the envelope, but the canonical event remains authoritative.

Cancellation and stop are not failures and are not projected as successful result text. Canonical `tool.call.cancelled` remains the authority and projects as Narad `tool.call.finished` with a strict `kautuka.tool_cancellation` envelope whose code is `cancelled` or `stopped`. The chat renderer treats only that exact versioned envelope as cancelled or stopped; ordinary and lookalike tool results remain ordinary completions.

Before a delivery terminal is committed, Gateway reduces attempts by logical tool name and causal attempt order. If any tool failure is unresolved, the root terminal is `run.failed` with code `tool_execution_failed`; assistant apology or fallback text cannot turn that run into success. Only a successful attempt that started after the failure terminalized is explicit recovery. Completion of a same-name call that was already running concurrently cannot mask the failure. Causal ordinals are reducer state and are not part of session or Narad transport; persisted continuation falls back to recorded start/completion times and requires a strictly later start, failing closed on missing or tied times.

A failed tool does not imply that the provider has stopped working. Continue streaming provider-supplied reasoning progress on its existing Narad channel while the next model turn is running. Keep the existing terminal and answer checks for unresolved failures. Never inject a retry, choose a replacement tool or convert an explanation into proof of delivery.

MEAI can return a missing-function diagnostic as a string. Classify it as a failed call only when the exact diagnostic names the attempted function and that function is absent from the current request. Do not infer failure from arbitrary text or change what the provider receives.

### Connector file permissions

Manager runs each container connector separately. Skills choose between isolation and the agent sandbox. Only isolated skills have an independent file grant. Existing explicit isolated skill file grants migrate to edit. Connector read grants stay read-only. Remote HTTP connectors have no local mounts.

| Agent Files | Working files | Chat attachments |
| --- | --- | --- |
| No access | No mount | No mount |
| Can read | Read-only | Read-only |
| Can edit | Read and write | Read-only |

See [agent run decisions and regression checks](agent-run-decisions.md) for the full file lifecycle. Manager masks the internal `.kautuka` directory. An edit grant requires an enabled connector scoped to the caller and the exact agent workspace in desired state. Manager verifies the mounts and rechecks running writers on revocation and restart. Gateway pins file permissions to the run and rejects changes during approval. An old sandbox selection migrates to no access with an owner notice.

Gmail and Outlook message listings support an inclusive `receivedAfter` and an exclusive `receivedBefore`. Both bounds accept ISO 8601 timestamps with an offset. The connector rejects invalid windows before contacting the provider.

### Connector launch and reconciliation

A persistent connector can appear in Podman before its initial probe has completed and before an import has entered desired state. Manager reserves its container name before launch. Orphan cleanup respects that reservation while startup and verification run. A verified container becomes tracked under its runtime key before the reservation is released. Failure releases the temporary reservation without granting network access or discarding quarantine.

## HITL pause boundary

Channel workflow review cards are built by Gateway from the saved workflow step and its changed output fields. ChannelHost renders the title, bounded fields, and the review actions for each provider. The card omits the user's run message and raw workflow arguments; open Kautuka's Approvals page for full details. Approving continues to the next step, requesting changes reruns the step, and stopping ends the workflow.

Workflow review cards are updated in place after approval, change request, stop, or expiry. The resolution uses the same versioned channel message contract as the original card, preserves the workflow and step title, and removes the action buttons. A callback against an already-resolved review projects the workflow-specific resolution text. Startup recovery isolates failures per workflow instance and continues with the remaining instances, so one malformed or unavailable run does not prevent other instances from recovering.

Workflow run diagrams number steps in path order, following checks in their saved order and placing Otherwise after them. This display numbering does not change saved step order or runtime execution.

When a tool requires approval, Gateway:

1. persists the approval request;
2. emits `tool.approval.requested`;
3. serializes the MAF session state, effective behavior, and artifact manifest;
4. creates a durable wait keyed to the continuation run, request, tool, and root event;
5. terminalizes the current delivery as `run.paused` and an Narad interrupt.

Approval resolution is first-valid-write-wins and commits the decision. An Narad response invokes continuation on that response path; an out-of-band source atomically attaches durable continuation work. Resolution itself does not mean resumed or completed. The continuation loads the durable wait and snapshots, preserves the original root identity, and leaves the old wait active until the resumed execution pauses again or reaches a terminal outcome.

**Packed tool calls in one model turn** share one Narad `interrupt.requested` / `run.paused` (pack head). Cards and individual decisions live in the approval store. Independent calls wait until the human decisions in their pack are complete. Before an approved call runs, Gateway durably claims its approval and verifies the saved call and connector configuration. Each result is saved against its approval before it is copied into the wait envelope and supplied to the resumed model. Known pre-invocation validation failures, such as a missing agent or changed pinned definitions, are saved as failures. If Gateway restarts after a claim but before its result is saved, it reports an unknown outcome and does not repeat the call. Agent-as-tool calls remain deferred until resume. Network authorization is checked independently for each connection.

Approval responses match the saved request and tool-call IDs. A continuation ID helps locate a wait, and the saved membership determines which requests can use it. Each answer leaves any undecided sibling waiting. A live delegated helper also stays paused until every member of its pack has a decision. Gateway checks the model adapter's parse error before saving the reply because [the pinned Microsoft.Extensions.AI implementation marks `FunctionCallContent.Exception` with `JsonIgnore`](https://github.com/dotnet/extensions/blob/25f07afa51034e37b334210642d7dc5f191c142d/src/Libraries/Microsoft.Extensions.AI.Abstractions/Contents/FunctionCallContent.cs#L39-L48). Gateway assigns an ID to one unambiguously identifiable call with a blank ID before MAF receives it. The OpenAI-compatible adapter maps omitted IDs to blanks before MEAI constructs the calls and preserves IDs that arrive in later stream updates. Ambiguous calls are refused before execution. A card without an approval request ID can stop its own paused root run. Tasks and approvals settings cap consecutive automatic retries for unreadable arguments, with a default of three. A malformed call never creates an approval. Its tool-call ID follows a bounded error result back to the model, including through an existing packed wait when the turn also has valid approvals.

For independent approved calls, Gateway publishes `run.resumed` and `tool.call.started` before invocation, then publishes `tool.call.finished` after the call returns. The journal therefore includes Gateway setup and the actual tool call in the tool duration. Event IDs remain stable across recovery so a retry does not create duplicate lifecycle events.

Local connector tools are listed and saved when the connector is saved or tested; a run uses those saved definitions and their image and package digests. Older local connectors without complete saved definitions need Test connection before their tools can be used. Remote connectors are discovered in parallel at the start of a run with a timeout per connector; a failed connector is unavailable for that run. The run stores its definitions and a hash, and an approval resumes the selected saved tool without rediscovering it. A changed execution configuration or endpoint requires a new run. A remote server can still change its behavior without changing its endpoint.

Platform **Allow concurrent invocation** applies to MAF on an unpaused turn (HITL-gated tools still pause first). **Max parallel tools** (0 unlimited, 1 serial, N in-flight) also caps packed independent invokes in the dispatcher WhenAll and leftover journal WhenAll, even when concurrent invocation is off.

Deny, cancel, stop, timeout, failure, pause, and success remain distinct outcomes. HITL expiry stores `expired` (not `denied`) and then applies the resolved on-expiry action: `inform` resumes with an explicit expired tool result, `retry` creates one replacement interrupt (a second expiry aborts), and `abort` stops the run. Abort still journals `interrupt.resolved{decision: expired}`; `stop_run` is only a human Stop. Expiry is policy; deny is a human decision.

**Approval stats** are computed on read from `tool_approval_requests` (human `approved`/`denied` only; excludes `auto_approved`, `expired`, `stopped`, and Autopilot pre-run `autopilot_prerun`). Resource-owned routes live under `/api/agents/{id}/stats`, `/api/connectors/{id}/stats`, and `/api/skills/{id}/stats` (plus `/denied` drilldown). Optional `days=7|30|all` (`0` also means all-time; default 30). Connector stats also match legacy rows with null `mcp_server_id` when the tool name is in that connector’s discovered `tool_names`. Rows stamp `agent_definition_revision` at create when known so agent workspace can group by config version; older rows stay ungrouped. Aggregation uses ADO.NET readers so Native AOT Gateway does not fall back to Dapper runtime IL.

## Named run clocks

Platform defaults live on Advanced Runtime. Agents may override them on the Agent Runtime tab (`null` inherits, `0` is infinite for max-run and HITL).

| Clock            | Scope                                                                 | Counts                                                                                                         | Default      | On fire                                                                                       |
| ---------------- | --------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------- | ------------ | --------------------------------------------------------------------------------------------- |
| Model timeout    | System only. Seeds provider HTTP when `http_timeout_seconds` is unset | One provider HTTP/stream call                                                                                  | 300s         | Fail that call. Never `MarkFailed` AAAT. Never `StopHost`                                     |
| Max run duration | Platform default + agent override                                     | **Active** time only (model + tools while `running`). Pauses on outer `run.paused` and nested AAAT `WaitAsync` | 0 = infinite | Terminalize that run as timed out                                                             |
| HITL expiry      | Platform default + agent override                                     | Time an interrupt may sit. Does not consume max-run                                                            | 0 = never    | Store `expired`, journal `decision=expired`, then apply on-expiry action (`abort` by default) |

A run and every tool call (including AAAT) stay open until they finish unless an explicit setting says otherwise. Nested HITL is the same in-process tool wait: the max-run budget pauses around `WaitAsync`. Provider `http_timeout_seconds` still wins when set.

## Model-turn usage

Each inner chat-client generation publishes public `progress.recorded` (`category=agent.turn`) with optional `usage` on completion. `progressId` is `agent-turn:{runId}:{ordinal}`. The ordinal is monotonic for that Narad `runId` across `Begin()` scopes so HITL resume does not reuse `:1`. Those events are journaled and also written onto the produce channel so `ChatGatewayService` can enqueue one usage fact per turn. Chat bubble and run-trace headers sum those completed turns; elapsed on the bubble is root wall clock (`run.started` → `run.finished`), including HITL wait. OpenObserve **chat** spans are the same addends; do not add `invoke_agent` on top. Nested AAAT turns land on the child session in `kautuka-usage.db`. `run.finished.usage` remains last-invoke-only and is not the run total when turn usage exists. Narad stores the counter per run and recovers it from journal entries on restart. Each new run starts at turn 1.

**One clock per run.** Active elapsed is checkpointed on the wait-state row beside effective behavior (`RunClockEnvelope`) when the run parks on HITL. Continuation (`StreamChatWithApprovalAsync`) restores that elapsed so remaining max-run survives process death. Outer runs and AAAT children share this checkpoint. The in-process AAAT orchestrator also holds a budget so a live child stream can be cancelled; after nested HITL it rebinds remaining from the same wait-state checkpoint, taking the larger elapsed so in-process drift cannot grant extra time. Crash-resume of a nested child does not re-enter `InvokeAsync` — `ContinueChildAsync` loads the wait-state envelope into Produce. There is no second elapsed column on `agent_tool_invocations`.

## Auto-Pilot launch HITL

Auto-Pilot targets may be owned agents or workflows. Workflow schedules validate their JSON start values against both input and working schemas at save and launch, then use the shared workflow instance launcher with `autopilot:{scheduleId}` as correlation key. The run stores the instance id in `runtime_run_id`; the scheduler reconciles instance running, in-run approval, terminal, and recovery states rather than expiring a live instance as stale. Workflow approval reminders are matched by the instance id or a non-empty step attempt run id, session id, or outer session id for child approvals, never by tool type alone. At the next due occurrence, the scheduler re-sends a pending approval card; it sends the plain waiting reminder only when no pending approval was found. A still-running instance without a pending decision suppresses the occurrence without a notification. Workflow pre-run approvals carry the definition name and revision plus start values. Files are authorized against the first step agent and are passed only to that step on every attempt. A workflow declaring `receivedAfter` requires the first step agent to have enabled Outlook or Gmail; if omitted from a workflow schedule, it is filled from the latest Completed or NoOp occurrence's scheduled time or schedule creation time. Finished workflow instances without output or with an empty string output produce a `no_op` scheduled run.

The email attachment template stores each result object as a JSON string in its `items` array because the current workflow schema subset permits arrays of scalar items, not arrays of objects.

Cron and run-now share one launch gate (`AutopilotRunLaunchService`). A schedule in `needs_approval` mode must persist an `autopilot_prerun` approval and park the scheduled run as `awaiting_pre_run_approval` before chat execution starts. Session-less pre-run HITL still publishes `HitlApprovalRequested` for channel cards and a Watch doorbell (`hitl.invalidation`) onto `GET /api/approvals/changes` for external clients. The web Approvals list refreshes without a chat session. Auto-Pilot pre-run has no session by design and does not append `interrupt.requested`.

When the next occurrence is due while a run is already `pending_approval` (`awaiting_pre_run_approval` or `waiting_for_in_run_approval`), the scheduler republishes the outstanding approval instead of inserting skip rows and sending “occurrence skipped” text. Channel notify retries when a pending interaction has no transport message id. Channel approval recovery repeats on an interval for the same undelivered case. An orphaned pending-approval run with no approval row is marked stale so a new occurrence can launch.

## Agent as a tool

AAAT is a normal child agent run consumed through a parent tool call. Leaf mode prevents deeper AAAT nesting, but the child may use ordinary tools and request repeated approvals. Nested child HITL is awaited inside the AAAT invoke like any long-running tool: the parent tool does not complete until the child finishes, and only the real child result is returned into the outer session (never a `pending_approval` sentinel). Max run duration bounds **active** child work only (model turns and tools). Remaining active time lives on the wait-state clock checkpoint when the child parks; crash-resume and in-process nested HITL both continue from that elapsed. It must not cancel a parked nested interrupt. Cancel while `waiting_on_child` leaves the durable invocation open for later resume; it must not mark the parent tool failed. Max-run `0` (the platform default) applies no AAAT kill clock.

Approval resume for `invoke_agent_*` uses the **live MAF session**, same as any other approval-required tool (no wait-state session override). That keeps MAF 1.19 approval-response binding able to match `_pendingApprovalRequests` so FICC actually invokes the AAAT function after approve.

The parent `invoke_agent_*` call creates a child session and durable invocation aggregate keyed by the exact parent run, parent tool call, root run, and continuation. Child events retain caller lineage. A child approval creates an exact invocation link and pauses both child progress and parent completion. On resume, Gateway appends the child result to the open call in the live session. If the call needs to be recreated, Gateway restores the saved checkpoint through MAF and uses the history provider exposed by `GetService` to recover the arguments by exact call ID.

After a child terminal outcome, continuation persists child completion before claiming the parent-completion lease. It publishes `agent.invocation.completed` with the deterministic ID `aaat:{invocationId}:invocation-completed` while that lease is held, using a non-cancellable commit boundary, and marks the invocation completed only after publication succeeds. Repeating that publication after an uncertain commit is idempotent. The invariant is one durable invocation, zero or more child approval cycles, and exactly one terminal parent tool result. When a durable continuation job finds an AAAT approval link but no parent `waiting_on_child` pause, resume is owned by the live in-process awaiter: the durable worker must complete the job without retrying into an empty stream or a “no active wait state” storm.

AAAT applies the same unresolved-failure rule to the live child stream and to durable continuation after HITL. `tool.call.failed` or `tool.call.cancelled` leaves the child invocation failed unless a successful attempt of the same logical tool started after that terminal event. A concurrent same-name completion is not recovery. A child `run.finished` carrying apology or speculative answer text therefore cannot complete the parent `invoke_agent_*` call successfully. Deliberate deny/cancel resolution remains an explicit negative HITL outcome rather than an unexpected execution failure.

## Reconnect and out-of-band approvals

Approving from another tab or the Approvals page has no original browser response stream to continue. The committed resolution can emit an immediate session revision, and later nested pause or root terminal boundaries can emit further revisions. Each revision-only Narad invalidation asks the workspace to attach and replay instead of merging a second transcript projection. The browser refreshes approval data every five seconds while visible and immediately invalidates local queries after a decision. The nav badge uses user scope; the Approvals page also supports admin `scope=all`. External clients can still subscribe to `GET /api/approvals/changes`.

## Recovery guarantees

Durable leases and conditional transitions protect approval continuation, invocation completion, run waits, and outbox delivery. Restart may delay work but must not change lineage or create a second parent completion. Provider `HttpClient` timeouts surface as `TaskCanceledException` and must retry or log inside background workers (`ApprovalContinuationDispatcherService`, `NaradIntentExecutionDispatcherService`, memory extraction) rather than escaping `ExecuteAsync` and stopping the Gateway host. Crash-point and aggregate tests under `Kautuka.IntegrationTests` exercise event ordering, repeated child approvals, expired leases, negative outcomes, and restart recovery.

## Helper instructions and regional context

`HelperPromptComposer` builds stable instructions from the helper identity, owner, optional company and industry, voice, exact owner text, actual tool catalogue, approval and network boundaries, external-information rules, honesty and available skills. Category is an organizational label and has no sampling or permission effect. Sampling remains an explicit response-variety setting. A helper with no tools receives no workspace, connector or network section. Files intended to persist belong in `/workspace`; the prompt does not claim the sandbox has no writable temporary directories.

The stable part is passed through MAF `ChatOptions.Instructions`. One agent-level `AIContextProvider` adds saved personal notes, the current person's name and role, language and region, and the exact time once per invocation. It does not refresh during a tool loop. Execution source is retained in the existing effective-behavior snapshot, so workflows, Autopilot and delegated invocations describe acting on behalf of the person. Channel rendering continues to own channel formatting. Approval continuations retain the run's saved instructions, skills and notes while rebuilding person details and time. The existing effective-behavior record carries these snapshots; no new audit store is introduced.

Advanced has a separate Helper instructions tab explaining shared behaviour in plain language. Wording customization is optional and shows one passage at a time. It participates in the same Save All Changes and Discard Changes flow as other advanced settings, including note formatting. Defaults and named fields are defined once in `HelperSetupTemplates`. Substitution is single-pass, and malformed or unknown fields return a page error. Reset restores those defaults for review before Save. Each helper's own instructions remain plain text; when present, they are followed by a fixed boundary explaining that they cannot change approvals or network rules. Prompt wording is guidance; existing code and Envoy continue to enforce permissions.

Organization holds the language/region and time-zone choices alongside company and industry. The shared regional resolver accepts supported language tags and IANA names, and recognizes Windows zone names and underscore/case variants of language tags. Recognized existing organization values are canonicalized idempotently on startup. Unrecognized values remain exactly stored and visible for correction. Locale lookup falls back to US English; zone lookup falls back to UTC with an explicit explanation in the time line. Personal zones start unset and affect only the authenticated person's chats and new schedule defaults. Browser suggestions require confirmation and Save.

Time-zone lookup uses the host's installed data. Historical aliases such as `US/Eastern` remain selectable when the host supports them; they are not guaranteed on every installation. Tests check both retention with the correct seasonal offset when an alias is available and the explicit UTC fallback when it is unavailable. Canonical zones such as `America/New_York` remain covered independently.

New Autopilot schedules persist the personal zone when set, otherwise the organization zone, otherwise UTC. Existing schedules keep their stored zone on edit and execution. An unrecognized zone prevents execution and creates one durable owner inbox notice per unresolved episode, independently of result-notification preferences. Repair resolves the warning. These notices use the existing notification table without inventing a scheduled run.

Note injection uses the configured maximum count and token budget, including its introduction. The newest eligible notes that fit are rendered as dated, cleaned, bounded lines using the editable category list. Storage and extraction are unchanged. Owner filtering occurs before the vector search limit, preventing another member's notes from occupying the candidate set. A paused run keeps its saved notes even if notes are edited later.

After a connector skill loads successfully, its ID stays in the conversation’s MAF state bag across follow-ups, compaction and restarts. New conversations start with no disclosed connector skills. On each run, Gateway intersects those IDs with the current skill manifest and the connector’s authorised tools. Approval continuations still use their checkpoint. No grants or executable functions are stored in the session.

Before each model request, including follow-up requests inside the tool loop, Gateway checks the prepared messages, instructions and advertised tools against the model’s existing context threshold. The estimate includes transient connector previews. It reserves output space, allows a third extra on the first estimate and newly disclosed tools, and adjusts for observed provider input usage. Under pressure the outgoing view omits earlier user image bytes, then uses MAF to reduce completed tool exchanges and finally to drop older turns if needed. The newest group stays intact, and unresolved tool calls or a session pause block this reduction. The full session history and approval evidence remain unchanged. The first reduction in a run scope produces a Narad progress entry. Successful automatic session compaction uses the same notice as manual compaction. This check makes no summary model calls. If the remaining estimate exceeds the input budget it reports `context_budget_exceeded` before dispatch. Pending approvals, continuation recovery and paused compaction retain their existing pass-through behavior.

Manual and threshold-triggered session compaction use MAF’s summarization strategy to make working notes from a text-only view of older exchanges. Each bounded request carries the prior notes forward. Compaction preserves the original history if a summary request fails, and automatic attempts let the reply continue. The context estimate uses prepared text and configurable estimates per image and PDF page. The ring, automatic threshold, and summary requests resolve each model’s configured context window with the same configurable 32,000-token fallback. MAF saves context sizing counters alongside the history, so the ring and transcript writes can read the estimate without opening the history. Automatic attempts default to a 60-second summary deadline and six summary requests, configurable in Advanced settings. A failed attempt pauses automatic compaction until a manual attempt succeeds. The context indicator shows the pause and how to resume. The most recent four user exchanges are kept in full by default, including tool calls and results. Advanced settings control this window, the summary output budget (512 tokens by default), and the optional summarization model. Without an override the helper uses its assigned model. The saved MAF session is replaced in one write before the Gateway records its display summary. A running reply or an outstanding tool approval blocks manual compaction and skips automatic compaction. Legacy sessions with empty MAF history still seed their saved Gateway summary once. The full transcript remains available.

The Gateway registry adds the `maf_session_context` table for token and media counters and the automatic-compaction pause. Startup backfills missing counters one saved MAF session at a time. If a session cannot be measured, Gateway logs a warning and continues startup and backfill. The affected session has no context figure until a later successful reply saves fresh counters. Existing session history and approvals retain their stored formats. The agent-store schema and the MAF 1.28.0 dependency are unchanged from v0.1.27. Upgrade tests retain 100 stored notes, normalize recognized regional settings idempotently, leave unrecognized values unchanged, create no personal zones, and read the old effective-behavior record with the new prompt field absent. This change adds optional settings keys and an optional prompt snapshot inside the existing effective-behavior JSON. Existing notes and chats are retained, and older snapshots without the new field remain readable. Windows x64, Linux x64/arm64 and macOS x64/arm64 retain the same native SQLite assets and CI targets.

The Gateway resolves the live history provider through MAF's `GetService` on the decorated agent. It uses that provider for approval-history checks, history cleanup, and context estimates. The MAF session serialization format remains compatible with saved sessions.

The packed-approval trial with MAF 1.28.0 restored a saved session into a fresh agent and returned the approved, denied, and automatic results under the original tool-call IDs. Replaying that saved checkpoint after an interruption between tool execution and result persistence ran the approved and automatic tool bodies again. Gateway retains its per-member durable execution and result handling for packed approvals.

### Native tools and run setup snapshots

Helpers always use the model client's native function-call protocol. Ordinary text, JSON examples and reasoning are never parsed as tool requests. The old tool compatibility mode and promotion setting are removed from runtime, API and Advanced state. Its retired database column is ignored without a migration. Provider telemetry counts returned native calls and explicit tool-protocol errors; ordinary replies, tool-result answers, network denials and transient server errors are not tool failures. Definitive unsupported-tool errors from OllamaSharp, OpenAI-compatible clients and Google GenAI produce plain model-selection advice immediately. Other repeated protocol failures use the existing minimum-observation and success-rate settings. Advice tells a person who can manage the helper to choose another model; other members are directed to their administrator. `ResponseCompatibilityEnabled` names the remaining structured-output, image and reasoning response controls and retains the existing stored key. Structured-output, vision and reasoning compatibility handling is otherwise unchanged.

MAF and the Gateway handle native tool invocation, approvals and journaling. `NativeToolApprovalTests.NormalChatPersistsNativeApprovalAndExecutesOnlyWhenApproved` uses scripted providers with chat and scheduled sources through the normal chat gateway, persists the approval request and tool journal, and restarts before resuming. It checks zero invocations while approval is pending or after decline, exactly one invocation after approval, and that the model receives the result. It also checks that the original chat or scheduled-run description survives approval continuation. `NativeToolApprovalTests.NativeToolsCannotExecuteBeforeApproval` covers the approval boundary directly through the runtime factory and MAF for streaming and non-streaming calls. These tests use fake model clients, not live providers.

New effective-behavior snapshots keep selected stable instructions and selected notes once in `PromptSnapshot`. Only the person/source/time suffix is recorded in `SystemContextSections`; obsolete full-context and separate note fields are omitted. Old saved approval fields remain readable. The original execution source is stored in `PromptSnapshot.ExecutionSource` and preserved through approvals: chat stays talking with the person, while scheduled, workflow and delegated runs retain their plain descriptions. Only person details and time refresh. Older snapshots without a source use the original user message source in the saved session; approval transport never replaces it. A legacy record with no recoverable source is described as an automated task rather than posing as live chat. No discarded full setup fields are constructed.

An unrecognised schedule time zone produces a schedule problem in the Autopilot inbox with a direct edit action, and correction resolves the warning. Startup checks all schedules once; routine cycles check leased due schedules only. Invalid schedules retain their due time and existing lease so a later due check can discover restored zone support. Recovery restores the normal cron timetable without replaying old missed slots, while preserving the current slot. A cleared legacy due time is restored at startup. Deletion resolves schedule warnings; inbox reads and rendering exclude orphan warnings. Warning text uses a helper/workflow name and a readable timetable, never internal identifiers or raw cron. Any already-created run blocked by its zone ends as failed with a clear reason. These changes add no schema, stores, services or upgrade jobs.
