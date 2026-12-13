# Recovery after invalid Office calls

The [original timing study](gemma-timeouts.md) found that invalid write calls preceded two long Gemma continuations. These checks isolate what the model receives and whether the connector can offer a more useful correction. They leave the historical [managed results](managed-results.json) unchanged.

## Where the diagnostic travels

1. The Office stdio server returns an MCP tool error with a text block. It returns no view or files. The [connector](../../src/kautuka_office/server.py) preserves the schema path and [adds hints](../../src/kautuka_office/diagnostics.py) for related fields. The [workbook hints](../../src/kautuka_office/sheet_recovery.py) describe the required operation fields. The validator rejects malformed calls without rewriting the intended content.
2. The Manager's [contract codec](../../../../src/backend/Kautuka.Manager.RuntimeContainer/Hosting/McpToolContractCodec.cs) serializes `is_error` and `content`. The [container proxy](../../../../src/backend/Kautuka.Gateway/Infrastructure/Agents/McpAgentToolProvider.Proxy.cs) returns that object. The model receives the diagnostic in a tool message under `Result.content[0].text`.
3. The [Gateway chat event](../../../../src/backend/Kautuka.Gateway/Domain/Execution/AgentChatService.ToolOutput.cs) separately reports `tool_execution_failed`. The user-facing event omits the sensitive details of the call. The original generic chat error alone could not establish what the model had received.

## Controlled next-request checks

A scripted Ollama endpoint received the **next actual model request** in a disposable Linux deployment using the normal Gateway, Manager, installed connector, upload and delivery paths. The script supplied two invalid writes followed by one valid write per session. The script chose the corrected calls in advance. Each exchange produced two error events, a successful final write, exactly one file card and one session asset. A synthetic private marker in malformed arguments was absent from the returned errors. These checks establish transport and error handling. They do not measure a model's ability to repair its own calls.

| Package | Test | First diagnostic reached the model | Second diagnostic reached the model | Seconds |
| --- | --- | --- | --- | ---: |
| `9d91b97b` | PPTX | `operations[0].body[0]` expected a string | A chart requires categories and series | 12.34 |
| `314598e3` | PPTX | Same path, plus plain strings for every slide and a correction for the separate chart in `operations[1]` | Field location, placement and one number per category label | 12.81 |
| `314598e3` | XLSX | `operations[0]` requires headers, rows and sheet | Move source to the top level. Supply sheet, table, key (column header) and equals (matching value) for remove_record | 12.09 |

The PowerPoint fixture combined slide-body objects and missing chart categories in its first call, then corrected the slide body alone. The workbook fixture omitted the required creation fields, then attempted a record edit with nested source and missing matching fields. Its final operation created a valid workbook. The [stdio regressions](../test_input_errors.py) exercise these failures, administrator theme enforcement, data masking and successful repair. The [workbook tests](../test_sheet_recovery.py) check a corrected multi-operation edit against native worksheet and chart data.

Office package SHA-256 `314598e3470155ce0d5a2c67db3cd266a0ad9fe056986018d893a4aa0f74ab36`. The full connector suite passed 162 tests and 18 subtests, with one opt-in skip.

## Ordinary Gemma follow-up

One fresh branded PowerPoint conversation used Gateway `f9939ae7517ef7f82d18d06608b5fe143ac881ec13d44b2bdbb6f128c9930842` and Office `314598e3`. The [prompt](pptx-retry.json) and [brand attachment](Brand.json) hashes matched the earlier Gemma study. It used the same helper, administrator default, Gemma 4 12B model digest, 32,768-token context, temperature 0, and top_p 0.95. Both the connector guidance and the Gateway stream handling had changed. This was an instrumented diagnostic outside the formal sample.

The relay measured each last Ollama response byte and compared it to the Gateway journal's server-side tool start. All timestamps below use seconds since submission. The first model request carrying Office tools returned 710 chunks. The journal recorded 120 deltas before dispatch, all by the end of the upstream stream. The comparable earlier session C received 712 chunks and took 21.287 s from the end of the upstream stream to dispatch. One comparison does not predict the distribution of future runtimes.

| Write | Last upstream byte | Tool start | Gap | Outcome |
| --- | ---: | ---: | ---: | --- |
| First | 26.8930 | 27.3815 | 0.4885 | Invalid slide-body objects |
| Second | 42.3556 | 43.1164 | 0.7607 | Corrected body, missing chart categories |
| Third | 60.3426 | 60.8785 | 0.5359 | Valid three-slide write |

The second and third actual model requests each included the expected correction. The SHA-256 digests below matched the exact expected text, independent of tool call IDs.

* The first error identified `operations[2].body[0]` and required plain strings on every slide. The 129-character message hashed to `cbcff3065f32f98fb1dd350d958b4e634e14b2d19cdf45ff47dcd61d0bfb8bc4`.
* The second identified `operations[1]` and the categories and series required together, including one number per label. The 197-character message hashed to `4f74223240aa3aad75937937ae5a320975797aef0c58fe59651737030c926dd7`.

The file card opened at 63.773 s, the run finished at 66.734 s and download verification completed at 68.264 s. The live card, session asset and fresh history replay matched SHA-256 `82d38dce9f6238b5c78276fe66e88537f7f7c7f96b55ddfd3251eeb5104bea10` (44,752 bytes). Anonymous access returned 401 and another account received 403. The brand file hash remained unchanged.

**Recovery and delivery passed. Overall factual fidelity failed.** Desktop PowerPoint opened and exported all three slides. The native chart retained May 22 and June 35. The deck used Georgia and the attached violet, amber and white palette. It contained notes on all slides. The text was legible without clipping, though the chart lacked exact numeric labels and the closing slide repeated the meeting point. The closing speaker note added a direction to bring supplies that the user had never supplied.
