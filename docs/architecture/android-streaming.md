# Android streaming acceptance

The goal is a responsive first view of a long conversation, continuous display during a run and correct replay when the phone returns. Narad remains authoritative for run and session events. Browser and Android use SSE for the live feed and HTTP for commands.

## Fast open and recovery

Android requests `GET /api/narad/v1/sessions/{sessionId}/snapshot?agentId=…&limit=40`. The route is an optional Kautuka extension carrying the existing Narad `messages.snapshot` record. The response includes public display details, a revision, a continuation cursor for older messages and the active root. The revision identifies the journal head. The snapshot covers only completed history through the boundary before the oldest open root. Android applies any newer events in sequence and attaches with `hydrate=false` after the last applied event. An unsupported or oversized projection falls back to authority replay. The browser retains its full graph hydrate path.

A transcript page may include up to 100 rows. Gateway bounds work to 20,000 selected events, 8 Mi characters of event JSON and 1 MiB of response JSON. To read earlier turns, send the exclusive `beforeSessionSequence` from the previous page and the matching `revision`. Gateway rejects a changed revision with HTTP 409. Redactions apply to cached rows and live messages. A reducer lifecycle failure discards the invalid view and reconstructs it from authority. A sequence gap reconnects before the out-of-order record can mutate the reducer.

The Android cache holds at most eight encrypted public snapshots, each at most 512 KiB. It uses an Android Keystore key, app-private storage excluded from backups and authenticated scope including the paired installation, account, agent and session. The app requires a fresh authorized `ifRevision` response before displaying a cache hit. This intentionally requires network access. The cache cannot authorize an action or provide offline access.

During live delivery, Gateway sends the first fragment immediately and groups adjacent fragments at 40 ms intervals, flushing at segment boundaries. Android applies every event and limits presentation updates to approximately one per frame. A burst can reveal words over 64 ms. Terminal events and replacements bypass the animation. Completed Markdown paragraphs can be reused during streaming. Links and copy actions become available when a reply finishes.

## Diagnostics

The .NET meter `Kautuka.Narad.Delivery` reports fragment counts, provider gaps, journal append duration, outbox dispatch duration and SSE flush duration. Measurements have no prompt, user, session or event tags. Dispatch includes observer and outbox work. These timings can overlap and should not be added to estimate latency. Only the isolated emulator package logs numeric Narad receipt, reducer and view measurements. Browser mutation and Android draw observations approximate presentation. They do not establish the precise time a pixel becomes visible.

## Reproduce a simultaneous provider comparison

Use the [isolated emulator exercise](../../src/frontend/mobile/README.md#private-emulator-exercise) with a fresh fixture directory on Linux. Never point this harness at an installation. Use an installed Chromium from the web workspace's Playwright dependency and a locally available Ollama model. The comparison uses the production delta writer, Gateway stream delivery, browser transport and Markdown renderer, and Android client. It feeds the model output into the explicit test's in-memory store. It omits agent tools, real channel delivery, the full web application shell and production SQLite write contention.

Before starting the explicit Gateway fixture, in the same Linux shell prepare a second disposable TLS identity and an input pipe.

```sh
export KAUTUKA_COMPARE_STREAM=1
# Optional additional 7,440 authority records
export KAUTUKA_LONG_HISTORY=1
d="$KAUTUKA_EMULATOR_FIXTURE"
umask 077
mkfifo "$d/provider"
openssl req -new -newkey ec -pkeyopt ec_paramgen_curve:prime256v1 -x509 -days 1 -nodes -keyout "$d/key" -out "$d/cert" -subj /CN=browser-test
cat "$d/key" "$d/cert" > "$d/browser.pem"
openssl x509 -in "$d/cert" -noout -fingerprint -sha256 | cut -d= -f2 | tr -d : > "$d/fingerprint"
```

Launch the emulator's `dev.devkrity.kautuka.fixture/dev.devkrity.kautuka.ProbeActivity`, complete the fixture confirmation and open Thread. Wait for the fixture's `ready` file. From the web workspace run `node scripts/stream-comparison/compare.mjs /tmp/kautuka-emulator.XXXXXXXX` with the actual fixture path. On Windows set `KAUTUKA_TEST_DISTRO` if the Linux distribution is not Ubuntu-26.04. Wait for browser event 7 or 7447 and confirm that Android attached after that boundary in the fixture log.

```sh
touch "$d/start"
curl -fsSN -H 'Content-Type: application/json' --data-binary '{"model":"phi4-mini:latest","prompt":"Write one single paragraph of 250 words explaining how orbits work for a young science reader. Start with the exact word Orbit. Use plain English. No headings or formatting.","stream":true,"options":{"temperature":0,"num_predict":380}}' http://127.0.0.1:11434/api/generate > "$d/provider"
```

On WSL with Ollama on the host use the Windows curl executable with the same options. Compare the `timings` sequence numbers against Chromium and `adb -e logcat -s NaradProbe:I`. Use differences within each device clock. Do not subtract wall clocks across the emulator, Linux and Windows. Check the actual screen when a model changes format. After completion create `compared`, then follow the revoke, finish and cleanup steps in the emulator exercise.

## Evidence from the local preview

The 2026-12-19 comparison used Ollama phi4-mini, Chromium, an API 35 x86-64 Android emulator, isolated Tailscale control and DERP, Envoy, RemoteHost and a private Gateway socket. The browser harness used a separate fixture TLS identity. Both observers received each response from a single model invocation. The mobile branch previously used 80 ms grouping. The Windows development preview previously wrote each fragment directly, so the 80 ms setting cannot explain earlier observations on that installation.

| Scenario | Authority events observed on each client | Chromium text updates | Android text updates | Largest observed Android text gap |
| --- | ---: | ---: | ---: | ---: |
| Short history | 61 | 57 | 54 | 114 ms |
| Long history after repeated opens | 52 | 42 | 20 | 1,050 ms |
| Long history, separate repeat | 57 | 53 | 53 | 84 ms |

All three comparisons ended with the same 1,755-character visible length on both clients. That is a length check, not a byte equality assertion. The short run had median and p95 Android receive-to-reducer times of 1 and 3 ms. The first text draw followed local receipt by 19 ms on Android and 46 ms on Chromium. In the slow long-history run, Android continued receiving events while reduction fell behind for up to about a second. A second long run did not reproduce the stall. Other tests were running concurrently. No causal attribution to load has been established.

With the seven seed events plus 7,440 synthetic events, the first Android snapshot was 44,533 bytes. A fresh check of the cached revision returned 57 bytes. Three warm opens took 232, 287 and 274 ms from starting the ADB tap command to Gateway observing the stream request. No authority history pages were fetched. This is a different measurement from the original 6.44 seconds between the first history request and the stream request on the sequential 15-page fixture. In a separate SQLite-backed TestServer benchmark, 7,440 events produced a 43,790-byte snapshot. The first HTTP request including startup took 674 ms, an unchanged check 56 ms and a non-hydrating attach to the first capability frame 92 ms.

During a separate background test Android suspended delivery after sequence 7476. The model completed while the app was away. Android resumed from 7476 and applied every sequence from 7448 through 7504 once, including the terminal event. Both clients reached a displayed length of 1,755. Revoking the disposable phone and opening the conversation again showed Access unavailable.

The first probe counted only selectable TextViews and missed intermediate updates that were visible in screenshots. The final emulator fixture uses a native view marker for streaming prefix length. Exclude earlier incomplete probe counts from comparisons.

### Remaining acceptance checks

Measure p95 receive-to-visible latency on physical hardware, including sustained long replies, mobile network changes and recovery after process death. The warm-open target below 200 ms remains unverified. Investigate occasional JavaScript scheduling stalls after repeated navigation. No changes to the public transport or browser graph hydration are required for the Android projection.

## Gateway preparation measurements

For a chat, measure from the journal timestamp of `run.started` to the first active `progress.recorded` event in the `agent.turn` category. This interval includes preparation, scheduling and publishing the turn marker. It does not measure client display or the provider's first token. A notice may produce an earlier text delta. Keep reasoning, tool completion, approval pauses and terminal events separate.

The December 2026 Windows investigation found repeated platform configuration reads in memory assembly, session budgeting, agent runtime construction and tool discovery. Each read opened every registered agent store, loaded sqlite-vec and wrote validation metadata. On an activated store, definition lookups now use pooled read-only connections and query the current revision. Deleting a store releases its pooled readers. Schema validation reuses only the embedded reference schema and still compares it with the live registry.

To reproduce the storage comparison, use an isolated stopped copy of the runtime. Point `Kautuka:ContainerStateRoot` at the copy and time `SqlitePlatformConfigurationProvider.GetCurrent()` with a monotonic stopwatch. Verify the agent count each time. Run seven reads per process, discarding the first for startup. Alternate the old and new Gateway builds in A/B/B/A order. In one 21-agent copy, the 12 warm calls per build had medians of 124.5 ms before and 3.5 ms after. These are configuration read times, not complete request timings. The regression test `AgentDefinitionReadTests` checks database writes, revision freshness and store recreation without a wall-clock assertion.

A local browser check used real providers with the same agent assignments before and after the change. The first model turn began at 8.74 s and then 0.37 s with MedGemma, and at 6.31 s and then 0.27 s with a Gemma skill agent. Both skill runs called load_skill. The first run paused for script approval and was stopped. The second requested only the skill instructions. For a Gemini agent with connectors, a fresh chat went from 13.16 s to 3.18 s and a warm follow-up went from 10.68 s to 0.54 s. Another Gemini agent took 1.38 s after the change. One local connector was unavailable in both builds. These are individual development runs with different process load, cache state and provider responses. They do not establish a latency guarantee or measure the phone.

### Narad journal and outbox cost

The publisher drains one event at a time per agent. Once the agent schema has been activated, history and journal reads reuse read-only connections. Appends, claims, mirror bookkeeping and delivery updates use pooled writers with the normal WAL, foreign key and timeout settings. These operations do not need the vector extension. The first access still activates the store. No message, permission or delivery decision is cached.

For an isolated storage measurement, start a new temporary agent store per process. Append a unique synthetic `session.revision` event to the same session, claim it, mark it published, verify delivery and check that a second claim returns nothing. Time the complete cycle, discard five warmups and measure 100 cycles. Run the two builds in A/B/B/A order. On the Windows development stack the two baseline medians were 77.66 and 76.25 ms. With pooled connections they were 1.34 and 1.46 ms. The measurement excludes the stream hub, channel observers, provider and client. The regression test `WarmJournalAndOutboxOperationsDoNotRewriteVectorValidationMetadata` checks the avoided writes without depending on machine speed.

## Run ownership and reconnects

A nested agent can mirror events into another store. Gateway locates the authoritative journal using a row whose run ID matches the root ID. Only a root start can trigger interruption recovery. Recovery rechecks terminal events and continuation leases under the stop decision lock. Earlier journal entries remain immutable.

The session watch subscribes before reading its revision and keeps that bounded reader through replay and live delivery. A slow subscriber reconnects from its cursor. Disposing a run reader cancels and joins its producer before releasing the provider client. Only Manager host status and CredentialsHost health opt into automatic retries on unavailable responses. Tool execution and credential mutations can have taken effect even when the reply was lost.

## Admission and history reads

The queue sends a coalesced wake-up after the pending row commits and after completion. The 500 ms fallback still covers other writers and recovery. An empty scan for pre-start interruptions delays only the next empty sweep for five minutes. Active candidates, approvals and waits continue to be checked every cycle.

A validated agent database uses the pooled journal reader for transcript snapshots. Tool replay verifies continuity against the unique canonical sequence index and loads just the selected run’s tool boundaries. Usage timing comes from matching progress IDs on the same run and the first observed text or reasoning delta. Older completion-only records retain their previous timing fallback.

CredentialsHost reads the vault schema on every health check. A successful integrity scan is shared for 30 seconds per database instance. An I/O failure still fails the request. Corruption outside pages touched by readiness may take until the next scan to detect.

## Tool discovery and approval resumption

Each remote connector discovery opens its own authorized client. Only a successful tool listing can be shared for up to 15 seconds across matching connector configuration, effective endpoint, agent, caller and credential revision. Each consumer gets its own copies. The cache holds at most 64 keys. Empty, oversized and failed lists are not retained. A cache hit still requires fresh initialization. Tool invocation rechecks current permissions, credentials and network access.

Container tools use previously tested local metadata. Each call retains its own MCP protocol session and grant. The durable approval queue permits two consumers and excludes every session with an unexpired lease in the claim transaction. Each consumer owns a distinct lease identity. Other queue implementations default to one consumer.

## Long sessions and local acceptance

Gateway retries an oversized compact snapshot with successively smaller complete pages. Each attempt checks the revision and preserves the older-message cursor. A single oversized message still falls back to durable replay. The session stream uses the ordered session cursor for deduplication and disconnects on a gap. A process-wide window of 32,768 event IDs bounds the live duplicate filter, including notifications without a root. The journal remains authoritative beyond that window.

The integration test method `NativeToolApprovalTests.LocalProviderPersistsStreamAndTerminal` is explicit. Run it with the xUnit executable and `-explicit only` on a host with local Gemma and MedGemma. It uses a disposable Gateway and a loopback-only network checker. Gemma must return the result of one read-only marker call. MedGemma must answer a simple arithmetic question. Both must save a successful terminal. The two packed-call tests that generate live Qwen responses are also explicit to avoid displacing local models during a normal suite run.

Use a non-root Linux account for the synthetic Podman fixtures. They intercept the rootless Podman commands. Running as root selects direct namespace checks against synthetic process IDs.

## Workflow shutdown

Gateway tracks scheduled workflow executions. Host shutdown cancels their work and drains those tasks before disposing shared services. A host cancellation leaves the durable checkpoint available for recovery. A user stop still records a stop. Test hosts should call StopAsync before disposal so they exercise this path.

## Nested runs and concurrent completion

An agent-as-a-tool session writes its original events to the root agent store. Selected records also appear in the parent session as projections. The projection envelope carries child lineage, but both database run IDs are empty. Only a nonempty run ID equal to the root ID can close the root or announce its terminal transition to a watcher. The live hub records first completion order under the same lock as duplicate detection. A queue bounds retention without sorting a changing collection.

Two explicit integration tests cover these paths. NativeToolApprovalTests.LocalProviderDelegatesToExposedAgent uses a disposable Helper and Roller on loopback Gemma and checks both original and projected records. RuntimeEventStreamHubTests.ConcurrentSessionSoakKeepsLiveReadersOrderedAndDisconnectsOnlyStalledReaders runs eight independent sessions with duplicate publications, per-run subscribers, live session subscribers and deliberately stalled readers.

## Repeated approval failures

Before starting another tool call or requesting approval after a tool error, Gateway checks the journal for this run. Three consecutive failed calls with the same tool name and equivalent JSON arguments end the run with `repeated_tool_failure`. Gateway checks the entire proposed batch before registering a request or automatically approving a sibling. A changed input, another run, an intervening success or an ambiguous sequence of parallel calls does not meet this condition. The check leaves prior decisions and the connector policy intact.
