# Runtime reference

## Fixed ports

| Process | Port | Protocol |
|---|---:|---|
| Gateway | 20000 | HTTP by default; remote listen requires configured TLS |
| Manager | 20001 | HTTPS HTTP/2 mTLS gRPC |
| CredentialsHost | 20002 | HTTPS HTTP/2 mTLS gRPC |
| ChannelHost | 20003 | HTTPS HTTP/2 mTLS gRPC |
| UpdateService | 20004 | HTTPS HTTP/2 mTLS gRPC |
| WebHost | 20229 | Loopback HTTP by default; non-loopback requires configured HTTPS |

These values are code-owned by `KautukaHostNetworkPolicy`.

Gateway exposes unauthenticated `GET /api/runtime/system-health` so first-boot and the installer can see Manager reachability (`lifecycle.coreReady`, JSON field `workspace`) before any admin exists. The fallback authorization policy still requires a bearer token for every other `/api/runtime/*` route. Authenticated `GET /api/runtime/execution-readiness` is the canonical preflight view for agent execution. It probes Manager reachability, Manager-reported Podman availability, and CredentialsHost in parallel. Manager reachability is the status RPC itself; Podman availability is Manager's last-known sample, kept warm by a background loop rather than a live `podman info` on each status or chat call. Desired-state reconciliation is not a dependency outage. Podman failures are returned as the distinct `container_runtime` dependency. New runs and approved continuations fail before runtime construction when a required dependency is unavailable; terminal deny, cancel, and stop decisions bypass the execution preflight.

The development stack launcher waits for each service's listener. On Linux it connects to the Manager Unix socket, so a stale socket file left by a crashed process is not considered ready. Manager initializes the NAC topology before that listener is bound; if NAC initialization leaves the startup gate closed, the Manager host aborts in Development and the launcher fails instead of reporting a running stack. Production retains its fail-closed workload gate while Manager stays available for diagnosis and recovery. This check covers Manager's NAC startup gate and listener only; it does not wait for workspace reconciliation or sidecar readiness.

## Runtime image pins

The runtime image manifest is the source for the egress boundary, Envoy, and CoreDNS pins. Envoy and CoreDNS have separate x64 and ARM64 image references; the existing release archives contain the x64 images. Manager embeds the manifest at build time, and release tooling reads the same source file.

## Container network

Agent sandboxes, connector containers, package builders, and the package proxy join `kautuka-workload`; the egress pod connects that network to `kautuka-outside`. Other sidecars use their configured sidecar networks. Managed workload traffic goes through the NAC boundary and Envoy, with Manager deciding access. Isolation remains a private container plus optional read-only agent-file mounts; it is not `--network none`. MCPB language-package installation runs in a temporary proxy-only workload and is committed to an image; its package-proxy hostname maps to the NAC service address. System-layer `podman build` is a separate build path outside that workload network. Install CLIs pin `--registry` / `--index-url` so a bundle `.npmrc` or `pip.conf` cannot retarget public indexes. Runtime `npx`/`npm`/`uv`/`uvx` connector launches pin those same flags from Gateway index environment. Gateway strips `PIP_EXTRA_INDEX_URL`, `UV_EXTRA_INDEX_URL`, and `UV_INDEX`, and skill exec cannot overlay package-index keys. `uv` may still download a managed CPython from GitHub when a bundle requires a Python the Fedora image does not ship; that is an interpreter bootstrap, not an npm/PyPI package. The agent sandbox base Dockerfile includes a checksum-pinned `uv` binary and sets `USER node`; Manager builds it directly without a separate package-proxy install. `ManagerProxy:Mode=upstream` and public package-index hosts (`registry.npmjs.org`, `pypi.org`) are refused for managed package configuration. Gateway connector tests do not `GET` the public npm registry from the host. RPM/microdnf and `nodejs.org` tarball fetches stay out of pkgs-proxy. Host/dev pnpm, NuGet, and OCI pulls are not pkgs-proxy traffic.

The native development launcher stages the built-in `kautuka-web-tools` MCPB before service startup using the platform-native build script. If staging fails, it warns and continues with any last-known-good artifact. In Development, Gateway checks the repository's versioned MCPB artifact before bundles copied into the app output, so a fresh bundle is imported on the next startup; production bundle precedence is unchanged.

If a connector test times out while its MCPB image is being built, the build continues and a later test can reuse the completed image. The timed-out test does not start the connector after the build completes. Manager shutdown or closure of workload launch admission can cancel the build.

MCPB import validation runs with the identity of the user importing the connector.
MCPB inspection reads any tool names declared in the bundle manifest; the bundled Web Tools manifest includes its tool name.
Built-in bundle registration uses supplied tool metadata and does not run userless connector discovery at startup.
On a fresh installation the bundled connectors start disabled. An administrator enables each connector, which runs the existing image build and tool discovery during save; existing enabled or disabled choices survive a restart or upgrade.
When an administrator signs in, the open application checks for enabled bundled connectors whose saved tools are missing or outdated and refreshes them in the background using the administrator's identity. It retries once; if refresh still fails, Test connection remains available on the connector.
Local connector tool definitions are cached when the connector is saved or tested; an agent run uses those definitions rather than listing the local connector tools again.

Connector reconciliation reuses the Podman inventory from orphan cleanup and inspects only the retained instances it found. A healthy isolated connector can keep its container across unrelated desired-state revisions when its fingerprint and live specification still match. Manager checks the current publication when promoting a verified connector. Idle cooldown starts after the last overlapping call finishes. Accepting desired state records removed connectors as deleted, and reconciliation cleans up their inactive containers.

Built-in mail connectors are available systemwide and use the invoking user's network permissions. A denied Gmail or Microsoft Graph request can therefore appear as a network access request for approval.

Mail sign-in checks access to the configured sign-in service and asks the user before allowing it for that connector. After sign-in, it asks separately about the mail provider's API when needed. Declining the second request leaves the mailbox signed in but the provider connection blocked.

For a failed MCP tool call, Gateway passes the connector’s error text and any structured error details back to the model with `is_error` set to true. A JSON-RPC error returned by `tools/call` also counts as a failed invocation. Connection setup failures and cancellation keep their separate handling. Connector authors should keep secrets out of exception messages because the model can receive them.

After an approved tool call runs, its journal records an error when the returned result reports a tool failure, including MCP's `is_error` result; approval itself does not imply that execution succeeded.

Packed approvals produce one journal record after every member has a decision. The record carries each member’s decision. Gateway waits for delivery of that record before it releases the pack’s continuation. A publication outage leaves the continuation paused while Gateway retries.

A run can retry unreadable tool arguments up to the configured limit, which defaults to three. Approval pauses save the number of retries already used. The resumed run applies the current limit to that saved count.

When memory search ranks notes for a helper, the prompt keeps that order as it applies the note count and token limits. Recency breaks ties between equally relevant notes.

Child events that belong in a parent conversation and their parent records are saved in one journal transaction. Gateway repairs missing parent records on startup and renders recovered child activity in its original order.

Administrators can load live package-proxy cache inventory on demand at `GET /api/runtime/diagnostics/pkgs-proxy/stats` (`AdminDiagnostics`). Gateway asks Manager to `podman exec kautuka-pkgs-proxy proxy stats -json`; Kautuka does not persist that payload. The host port stays unpublished.

## State roots

`KautukaHostPathPolicy` selects a user-scoped development root and `/var/lib/kautuka` in production, then derives service state directories. Do not construct service paths independently.

Sidecar catalogs use `/var/lib/kautuka` as the production host-volume root. On Linux development, Manager maps volumes beneath that root into the configured shared data root; paths outside it remain unchanged. Linux production keeps catalog paths as configured, including when `ContainerStateRoot` overrides the shared data root. Windows retains its existing override remapping behavior.

Important files include:

- shared `kautuka.db`;
- `gateway-auth.key` beside Gateway state;
- `agents/<storage-locator>/agent.db` per agent;
- `kautuka-usage.db`;
- CredentialsHost `kautuka.credentials.db`, key ring, recovery/transport material;
- ChannelHost `channelhost.db`;
- Manager `manager-desired-state.json`;
- UpdateService state/catalog/history JSON, written by unique same-directory temporary files, flushed to stable storage, and atomically replaced;
- workspace directories and attachment files.

Linux update recovery snapshots only the supported SQLite databases and matching authentication/certificate keys after their host writers stop. A durable maintenance fence blocks application requests, dispatch, channel polling, workflow execution, and Manager reconciliation until target readiness is verified and UpdateService commits. An uncommitted failure restores those databases, keys, and service pointers from the operation-bound verified snapshot; a reboot repeats that recovery safely. Once committed, updates are repaired forward. There is no user-facing release rollback path. Workspace files, attachments, container state, images, and other file stores are outside the snapshot and are never restored by update recovery. Legacy helpers and unsupported custom production roots fail closed and require a current signed installer bootstrap.

Accepting connector desired state does not build connector images. Manager materializes the required runtime and sandbox images when a connector is used, reusing content-addressed local images and serializing concurrent builds. A failed first-use build is reported to that operation; it does not prevent Gateway from starting.

## Conversation and workflow persistence

Gateway allocates a conversation’s model turn number in the same SQLite transaction that records the turn start. On upgrade, the first allocation uses the saved start events to continue numbering across restarts. The activity ledger and run trace use those saved numbers to label turns starting at one in each reply. Saved conversation cleanup removes MAF approval content by type and preserves ordinary text and tool results.

Gateway waits up to `Kautuka:StartupMaintenance:StartupWaitMilliseconds` for the session-context backfill and parent-conversation repair at startup. The default is 1,000 milliseconds and zero starts immediately. The same worker continues after Gateway becomes ready and retries incomplete passes after `Kautuka:StartupMaintenance:RetryDelaySeconds`, which defaults to 30 seconds. Successful passes record completion in the registry so later starts skip the history scans. Context figures for sessions the worker has yet to reach may be temporarily unavailable. Configure these host settings with `Kautuka__StartupMaintenance__StartupWaitMilliseconds` and `Kautuka__StartupMaintenance__RetryDelaySeconds`.

Workflow checkpoints append an index entry and its value in one update. Gateway logs a warning and fails the checkpoint save if the workflow instance is missing. Memory recall orders scored facts by similarity and uses recency to break ties.

## Provider types

Gateway registrations currently expose Ollama, Gemini, OpenAI, OpenAI Compatible (Responses), Azure OpenAI, Foundry, Anthropic, Groq, Mistral, and OpenRouter. The provider type catalog controls default URLs and credential requirements. Provider credentials are resolved separately from catalog configuration.

Raw message capture is off by default. Saving the observability setting applies it to the next reply without restarting Gateway. When enabled, the agent and model traces can include prompts, model outputs, tool arguments, tool results, and attached content. Gateway failure logs and traces identify the operation, code location, and exception type or status code. They include full error messages only when raw capture is enabled. The former binary-content setting is ignored on upgrade. Queued memory jobs capture full errors only when the originating reply opted in and raw capture is still enabled. Jobs saved before this setting was recorded use redacted diagnostics.

Queued memory extraction can include full error messages when capture was enabled for the originating reply and is still enabled when the job starts. Jobs saved before the capture choice was stored use metadata-only diagnostics.

The Gateway minimum log level applies to Gateway console and exported logs as soon as the setting is saved. Gateway restores that level when the database is ready at startup. Provider and category rules can set stricter thresholds. The legacy `NOTSET` value uses Gateway’s `DEBUG` default. The local stack launcher also uses the saved level for the service logs displayed in its shared terminal and picks up changes while running. Each service still controls what it exports to OpenObserve.

Appliance observability readiness requires successful OTLP log, metric, and trace requests through the same authenticated route as the appliance services. The probe sends empty requests. If the route fails while the rest of the appliance is ready, the dashboard identifies telemetry intake as the cause and points to the collector and its route.

For a paired Slack owner's direct message, ChannelHost acknowledges delivery after it saves either the message or a failure notice. Gateway queues the notice to the owner in Slack and can resume delivery after a restart. If neither can be saved, ChannelHost leaves the envelope open for Slack to retry. Deliberate filtering follows the existing channel policy.

Ollama runs through OllamaSharp against the native `/api/chat` endpoint (not the OpenAI `/v1` shim) so thinking maps to MEAI `TextReasoningContent` and tool results serialize under OllamaSharp’s AOT JSON context. Gemini uses `Google.GenAI` against the Gemini Developer API (not `/v1beta/openai/`) so thought signatures stay on MEAI `IChatClient` for tool follow-up turns. Saved OpenAI-compat Gemini base URLs are ignored. Google.GenAI has no parallel-tool FunctionCallingConfig flag (only AUTO/ANY/NONE); when `AllowMultipleToolCalls` is on, Gateway appends one system-context sentence so Gemini will emit independent calls in one turn. The Developer API rejects blob `displayName`; Gateway strips MEAI `DataContent.Name` / `HostedFileContent.Name` on the Gemini chat client so image parts keep bytes and mime type. Before MAF session serialize, Gateway clears ephemeral `AgentRequestMessageSourceAttribution` tags that are missing from MAF’s source-gen context under Native AOT.

## Conversation filenames

The built-in `list_conversation_files` tool returns up to 20 filenames from the current conversation, newest first. If the response contains `nextOffset`, pass it as `offset` for the next page. The Gateway reads filenames on demand and excludes unsent uploads. New attachments supplied with the current message still appear in that message. Listing files grants no additional file access.

Office 2.0 requests a download using the supplied filename. The Gateway keeps existing files and numbers duplicates, for example `Plan.docx` and `Plan (1).docx`. Use the saved filename for subsequent edits. The file card and the model’s `savedFiles` result use the same name. Internal storage paths and identifiers stay out of the receipt.

## Office file delivery

Listing conversation files reports names only. It grants no filesystem access. The connector tool description reports whether isolated execution includes a read-only Agent Files mount. Old edit permissions remain isolated until the owner explicitly chooses read access.

Office package upgrades keep the connector ID `kautuka-office`. Version 2.1.0 adds native Word contents, bookmarks, cross-references, citations and bibliography. After importing, check that the installed version and digest match the intended package. The five tool names remain the same as in 2.0.0. Version 2.0.0 supersedes both the legacy OfficeCLI releases numbered 1.x and the Python preview numbered 0.1.0. Check the installed archive digest against the intended build and run **Test connection**. Expect `inspect_document`, `write_docx`, `write_xlsx`, `write_pptx` and `write_pdf`. Seeing `officecli` means the old bundle is still active. Back up the original package and configuration before replacing it. Review function-specific approvals before activation because the tool names changed. Legacy editable file bindings fall back to isolation. Grant read access only when the owner wants the helper to revise existing files.

For managed web previews, set `KAUTUKA_OFFICE_SHA256` to the verified public archive digest at browser build time to include the matching first-party archive from `mcps/kautuka-office/artifacts`. An administrator with an existing shared Office connector can then choose **Import**, **MCPB bundle (.mcpb)** and **Select Kautuka Office**. Selection alone makes no changes. The normal import still requires Gateway validation and Manager package access. Leave the variable unset to omit the archive. If the package proxy connection closes during setup, check the Envoy authorization path to Manager before retrying. Keep network enforcement enabled.

The [Office connector](../../mcps/kautuka-office/INSTALL.md) creates DOCX, XLSX, PPTX and PDF downloads through the standard connector file result. Bind it with agent-file access to revise uploads. The chat retains the uploaded original and delivers a separately named revision. Download access is checked against the conversation on each request. A later unsuccessful tool action can leave a valid download alongside a mixed turn outcome. For streaming Ollama calls, the Gateway applies the normal network policy handler before opening the connection. Stopping a turn cancels the response stream as well as pending tool dispatch.

## Configuration

Runtime platform configuration is stored in SQLite normalized tables. Host bootstrap needs a small set of environment/configuration inputs before SQLite can be opened, including data roots, listen/TLS settings, and provisioned update source paths. Do not introduce `appsettings` fallback for domain settings.

## Schema policy

Fresh empty stores receive the current embedded baseline. Non-empty stores must match the current schema exactly and fail otherwise. Removed fields/tables are not maintained for backward compatibility unless an explicit future decision says otherwise.

## Reasoning controls

In the browser or Android, edit a model and choose **Reasoning** to set its default. Open an agent's model settings to override it or choose **Inherit from model**. Changing the selected model in the agent editor clears the override. A run keeps its original selection while awaiting approval. These settings control reasoning effort for agent runs. They do not change journal visibility.

Gateway uses the configured Ollama server's `/api/show` metadata when the editor opens. No inference is needed for this lookup. For selected Gemini and OpenAI model IDs the editor uses documented options. If no reliable choices are known, leave the provider default in place. A saved choice can still be cleared when discovery is unavailable.

## Checking model capabilities

In the browser model editor, **Check Capabilities** tests the provider and model currently shown without saving the draft. It sends synthetic streaming, tool calling and structured response requests to that provider. These requests can incur provider charges. Switching providers refreshes the discovery list. Editing the model name keeps the list available without rediscovering the provider on each change. A late result from an earlier draft is ignored. Saving still checks the selected model and stores its capabilities. The check on the saved model card continues to update that entry directly.
