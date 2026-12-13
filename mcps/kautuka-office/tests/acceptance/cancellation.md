# Gateway cancellation checks

## Reproduction before the fix

**Release blocker at the tested Gateway revision `81644a2`.** In two isolated chat runs the Gateway acknowledged the authenticated Stop command, then published a downloadable Word document and a successful terminal event. Both runs used Qwen through the Gateway. The fixture substituted the Manager RPC and called the real Office MCP process over stdio.

| Case | Observed outcome |
| --- | --- |
| Stop immediately after run start | The command returned accepted/stopped roughly 0.35 seconds after submission. Tool dispatch began about 32 seconds after the acknowledgement. The file was downloadable. |
| Stop during an in-flight write | The fixture held the real file result before materialization. The Gateway accepted Stop. The call token stayed active for the remaining 29.4 seconds of the hold. The Gateway published the file and finished the run. |

The second case exercises the interval in which the Manager could still discard a completed file before delivery. The held result received no cancellation signal. This distinguishes a Gateway propagation failure from an Office renderer writing a partial file. The experiment did not use the live development stack.

At the tested revision, the stop service recorded the request and signalled its registry by root run ID. The producer built its execution budget solely from the caller token, so a user stop did not reach the running tool. The Office process receives only the MCP request and the cancellation its caller forwards. It cannot see the user's chat stop command. [Stop command](../../../../src/backend/Kautuka.Gateway/Domain/Execution/RunStopCommandService.cs) · [Stop registry](../../../../src/backend/Kautuka.Gateway/Domain/Hitl/RunStopRegistry.cs) · [Streaming execution and result publication](../../../../src/backend/Kautuka.Gateway/Domain/Execution/AgentChatService.Streaming.cs)

The original failure remains in the [case ledger](results.json).

## Gateway changes in the Office worktree

The [stop command](../../../../src/backend/Kautuka.Gateway/Domain/Execution/RunStopCommandService.cs) resolves the target's root before taking the same per-root decision lock as [result publication](../../../../src/backend/Kautuka.Gateway/Domain/Execution/AgentChatService.ToolOutput.cs) and stream finalization. It checks the latest journal under that lock. A completed run rejects a late stop. When Stop wins, pending publication observes cancellation and the producer drains a cancellation terminal. This does not retract a file already delivered before Stop or undo an external action already executed by a tool.

The [stream producer](../../../../src/backend/Kautuka.Gateway/Domain/Execution/AgentChatService.Streaming.cs) and [approval dispatcher](../../../../src/backend/Kautuka.Gateway/Domain/Hitl/ApprovalContinuationDispatcherService.cs) both observe the root signal. A child can also be cancelled independently by a graph command. The dispatcher links the signal to tool work that can happen before the model resumes. The reader remains available to drain the terminal. Resumed runs observe persisted stop requests even after the in-process registry has been lost.

## Regression checks on the patched source

On 13 December 2026 the Gateway and integration test assembly built with zero warnings and errors. Two serial xUnit runs passed all 35 cases with no skips.

- Fourteen cases in [RunStopCommandServiceTests](../../../../src/tests/Kautuka.IntegrationTests/RunStopCommandServiceTests.cs) and the new stop cases in [AgentExecutionReadinessTests](../../../../src/tests/Kautuka.IntegrationTests/AgentExecutionReadinessTests.cs) and [ApprovalContinuationDispatcherServiceTests](../../../../src/tests/Kautuka.IntegrationTests/ApprovalContinuationDispatcherServiceTests.cs) passed in 0.242 seconds. They exercised stop at startup and during initialization, one cancellation terminal and signal cleanup, a blocked approved tool, prevention of dispatch after stop, root and child terminal races, cancelled acquisition of the publication lock, session isolation, and stop restoration from history into a fresh registry.
- The 21 existing [reconciliation](../../../../src/tests/Kautuka.IntegrationTests/ExecutionReconciliationNaradTests.cs) and [workflow](../../../../src/tests/Kautuka.IntegrationTests/WorkflowSliceTests.cs) tests passed in 2.231 seconds. These include recovery of paused and interrupted runs and independent child cancellation.

These are service tests using isolated collaborators. Restoring a fresh registry simulates loss of the signal and does not exercise an operating system crash. The publication lock test checks the cancellation decision directly. Testing the complete file path requires the separate chat controls.

The Manager now passes the tool cancellation token into file materialization and checks it again before each file write. A pre-cancelled valid tool result raised cancellation and left the workspace empty in the regression test. The integration project built with zero warnings and errors. The materializer suite passed 12 tests on Windows, with its Linux user-namespace test skipped. This check covers the storage boundary. It does not claim that cancellation can undo a write already completed.

## Model and managed controls

The isolated Gemma 4 12B fixture using package `30d841ba` recorded an accepted stop while a successful connector response was held before publication. The substituted Manager observed cancellation, the journal ended in `run.cancelled`, and neither download route returned a file. The elapsed time was 17.619 seconds, including model generation. This was a matched retry. The first attempt never called a writer and therefore did not exercise the hold.

[Managed controls](manager-deployment.md) also cover a real Manager with a scripted provider. One early stop during approval notification initially produced duplicate cancellation terminals on replay. The pause now commits under the same decision lock used by stop. Once committed, the approval continuation owns cancellation. The regression exercises both an in-process resume and a resume after reopening the fixture state.

## Delayed cancellation with a silent provider body

On 13 December 2026 the deployed development Gateway `728e357d` ran Gemma 4 12B through its native Ollama provider. In the six-minute PDF creation case, the last streamed progress event arrived at 04:56:11 UTC. The journal recorded a stop request at 05:01:25.971 UTC. The client reached its 410.26-second deadline with no terminal. A later authenticated replay showed `run.cancelled` at 05:02:59.542 UTC. No tool started or file view appeared. The request had taken **93.571 seconds** to terminate after the stop. The corresponding provider call closed at 05:02:59 UTC with HTTP 200 and elapsed time 7m20s. The model request had already opened a streaming HTTP response, so this status describes the transport and does not establish successful document generation.

The pinned OllamaSharp 5.5.2 stream reader accepts cancellation for the initial HTTP request. Once response headers arrive it reads the next line without the original token. A silent response can therefore outlive an accepted stop. A local Kestrel regression sent one line on each of two concurrent native chat streams and held both bodies open. Before the change the stop did not complete within the four-second bound. The independent server and models were untouched during this regression.

The [provider fix](../../../../src/backend/Kautuka.Gateway/Infrastructure/AI/OllamaAiClientProvider.cs) keeps the invocation token attached to its HTTP response until enumeration ends. Cancelling closes that response while preserving the shared client and the network policy handler. The [loopback regression](../../../../src/tests/Kautuka.IntegrationTests/OllamaAiClientProviderTests.cs) verified the stopped stream and the other chat's complete output on Windows and Linux. The provider, routing and CONNECT transport suites passed all 18 cases on Linux. On Windows 17 passed and the Linux-only transport test skipped.

A separate live control ran on the isolated deployment after installing Gateway `0770711b294678f505d4783431000f8957bfa8cefe1626ca3eef80b0dae3720c`. Its registered loopback provider sent one line and held the stream open for up to 30 seconds. The helper received the line before Stop. The command returned accepted and stopped after 0.635 seconds. The upstream server observed the socket disconnect after 2.628 seconds and the client saw `run.cancelled` after 2.837 seconds. Fresh authentication and event replay confirmed one cancellation, zero session assets and no tool invocation, file card or success terminal. This case checks live transport behavior with a controlled provider. It does not establish why Gemma had stopped emitting new chunks.
