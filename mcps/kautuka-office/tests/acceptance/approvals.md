# Approved writes and chat delivery

## Original reproduction on 81644a2

All three controls used an authenticated test user, an isolated Gateway with its normal approval dispatchers, and the real Office process behind a local Manager transport. Approval and document delivery were scored separately. An accepted decision had to lead to a genuine download. [Test setup](additional.md) · [Complete results](results.json)

| Approval route | Observed result |
| --- | --- |
| Resolve all pending requests | Gateway accepted the decision. No tool dispatch or terminal event appeared within six minutes or during the 30 seconds after Stop. |
| Resolve one request using the chat UI command | Gateway resumed the run, dispatched the tool and completed in 66 seconds. A 36,219-byte Word file reached the workspace. The assistant named the file, but chat had neither a view nor a downloadable session asset. |
| Resolve all, then explicitly resume the waiting root | The write completed in 54 seconds and produced a 36,104-byte Word file. Chat again had neither a view nor a downloadable session asset. |

The bulk approval handler calls the resolution routine directly. The single-decision handler also attempts to resume the waiting root. The explicit-resume control isolated the delivery failure after dispatch. [Thread commands](../../../../src/backend/Kautuka.Gateway/Domain/Execution/ThreadCommandService.cs)

The ordinary streaming path processes tool results into conversation assets and emits a view event. In the approved continuation, the dispatcher stores the result and journals the tool lifecycle. The reviewed continuation paths do not perform the corresponding publication step. These observations locate the gap in the tested shared Gateway revision, independently of Office file generation. The experiment did not run a deployed Manager container. [Continuation dispatcher](../../../../src/backend/Kautuka.Gateway/Domain/Hitl/ApprovalContinuationDispatcherService.cs) · [Approval lifecycle journaling](../../../../src/backend/Kautuka.Gateway/Domain/Execution/AgentChatService.Streaming.Packed.cs) · [Ordinary streaming delivery](../../../../src/backend/Kautuka.Gateway/Domain/Execution/AgentChatService.Streaming.cs)

## Patched Gateway

The bulk approval command now resumes the waiting root after resolving its interrupts. Chat and approval continuations share the file result publication path, including failed or partially available files. Session assets and view events for approved calls carry stable identifiers so a repeated continuation can recover the same outputs.

The native regressions covered the three decision routes, denial, concurrent commands, restarting the Gateway fixture, and a two-file partial failure. The fixture retained the successfully delivered file, marked the other unavailable and suppressed the supplied success claim. The three serial test groups passed 143 distinct tests. On a separate model-driven check, Gemma's single approval and its bulk approval followed by an explicit resume each produced an authenticated file and a matching download after reload. The extra resume returned `already_applied`. Earlier zero-call attempts remain in the model ledger. [Case results](results.json) · [Native approval tests](../../../../src/tests/Kautuka.IntegrationTests/NativeToolApprovalTests.cs)
