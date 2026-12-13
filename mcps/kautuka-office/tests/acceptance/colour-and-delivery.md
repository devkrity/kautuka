# Colour prompts, mixed file outcomes and Gemma timing

The Office connector archive remained at SHA-256 `9d91b97bf29417b6250e7f6addafa4106f6da04b5731cf0e0e88f308b68ca5b1`. The following follow-up checks use fresh sessions in the separate Linux deployment. The original [managed acceptance ledger](managed-results.json) retains its original scores.

## Reproductions and fixes

* On the baseline Gateway, the original PowerPoint prompt containing `#582C83` and `#FFB000` failed before a tool call in 1.91 seconds. The Gateway and Auto-Pilot now leave complete 3-, 4-, 6- and 8-digit CSS hex colours in the prompt. The picker can select a literal workspace file named `abc` as `#/abc`. File paths such as `#abc.txt` and explicit file selections still resolve. Eight Gateway parser tests and fifteen frontend tests exercised parsing, completions and scheduling.
* A controlled replay of the original PDF tool sequence reproduced three successes followed by a failed action. The baseline delivered a correct file and ended with `run.error` in 18.06 seconds. The fixed Gateway records its own receipt only when the entire file-producing call succeeds. If the model subsequently ends the turn with an unresolved tool error, the chat reports the available file and the failed action. The failed tool event remains in history. This message makes no judgment about the content of the delivered file.
* A tool's claim of delivery, an upload from the user, and an incompletely materialized tool result cannot establish that receipt. Restarting for approval preserves the receipt on the same run. A genuine provider failure still terminates in error and reports a prior confirmed delivery. Explicit Stop still terminates as cancellation.
* A separate regression identified during the timeout review showed that exhausting a configured active-run budget could end with `run.finished`. A controlled two-second budget reproduced this in the Gateway fixture, while explicit Stop correctly cancelled. The timeout result now has code `timed_out`. The historical six-minute Gemma test used an external observation deadline and requested Stop, which followed a different path.

## Separating Gateway and Ollama time

A loopback relay in the disposable deployment measured managed traffic and replayed the first effective request directly to the same local Ollama instance. It kept request bodies in memory and recorded aggregate timings and hashes. The matched user prompt, brand attachment, connector, five tools, 32,768-token model context and temperature-zero settings were retained. These instrumented diagnostic turns are separate from the frozen acceptance sample.

* In the first trial, the complete managed conversation delivered a file in 76.09 seconds. On its first tool-bearing model call, the managed request took 14.79 seconds, versus 14.04 seconds for a direct replay of the same request bytes. Both processed 3,693 input tokens and returned a tool call. These numbers compare one model call, not a whole chat to one model call.
* In a second fresh conversation, the first Ollama response ended 28.48 seconds into the turn. Kautuka continued persisting streamed events for roughly 30.44 seconds, and its first tool started at 59.44 seconds. The observer saw that event another 0.29 seconds later. On the third request, Ollama itself continuously sent 16,721 chunks over 285.33 seconds with no visible reply or tool call. The six-minute observer requested Stop at 360.42 seconds, and the Gateway recorded cancellation at 360.74 seconds. There was no download.
* The Gateway therefore contributed measurable delay before dispatch. The longest measured interval in this timeout occurred while Ollama was still generating a response. The original 363.60-second acceptance failure did not capture a per-hop trace, so it cannot be attributed with the same certainty.

## Final managed verification

Gateway SHA-256 `e4328c2b741a3b9b4a0d459462cf600cdb74af04bfd59866da17c5b07841c917` passed all five controlled checks on the separate Kautuka stack. Real Gateway, Manager, rootless connector, file storage and authenticated download routes were used with predetermined model responses. Times cover the whole observation, including setup within the turn and artifact collection.

| Check | Seconds | Observed outcome |
| --- | ---: | --- |
| Literal colour prompt | 9.42 | Finished with one deck. Desktop PowerPoint showed the requested violet and amber, three slides with notes and an editable chart with May 22 and June 35. |
| Correct file followed by a tool error | 43.72 | Finished with one PDF and an explicit mixed-outcome message. History retained three successful tool calls and the final failed call. East Pier replaced North Pier, the form was preserved and unaffected pages matched the source in rendered pixels and text. |
| Missing source file | 19.69 | Errored with code `tool_execution_failed`, with zero output files or file cards. |
| Correct file followed by an upstream HTTP 502 | 21.61 | Errored with code `run_failed` and the message “Run failed. A file was delivered before this error.” The earlier correct PDF remained downloadable. |
| Configured active budget expires | 9.22 | The private helper with a two-second budget returned `run.error` and code `timed_out`. It produced no file. |

The returned files matched their authenticated session and replay downloads. Anonymous and other-user downloads were rejected and originals stayed unchanged. An additional Linux integration test group covered approved and denied calls, including a partially materialized multi-file result. See the [Gemma instrumentation, request hashes and direct comparisons](gemma-timeouts.md).

The final Windows build completed with zero warnings and errors. All 137 focused Gateway tests passed, as did 15 frontend tests. A strengthened assertion that partial multi-file delivery must end in error was rerun across all seven approval cases and passed. Diagnostic timings are individual runs on this host. Compilation and other isolated checks also ran during parts of the investigation.

A third managed turn on the final Gateway reproduced both delays. The first tool started about 21.29 seconds after Ollama finished its first response. After that tool call failed validation, a continuation streamed 18,687 chunks over 307.20 seconds without producing a tool call or visible answer. A direct replay of the identical 20,985-byte continuation returned a proposed tool call in 10.52 seconds. The direct replay did not execute the proposal. This difference prevents attributing the timeouts solely to either the model or the Gateway. Full timing and configuration details appear in the [instrumentation appendix](gemma-timeouts.md).

## Fresh ordinary prompts on the final Gateway

Qwen received the original literal-colour PowerPoint prompt in a fresh conversation. It delivered one authenticated deck in 65.39 seconds. Desktop PowerPoint confirmed both literal RGB colours, an editable May/June chart with values 22/35, three slides and speaker notes. The parser regression passed. The deck failed the separate factual criterion because the helper added supplies, kits and an instruction to arrive 15 minutes early.

The original external PDF edit prompt and original source bytes produced one revision in 29.76 seconds. Qwen completed two successful calls and the turn finished. The authenticated file matched on reload and had SHA-256 `47ecbfd649554e2acfef63861e19ce41092505b75e459a8303f69bb0f5577e42`. PDFium confirmed the East Pier replacement and an intact form, and pages two and three matched the source in pixels and text. The shorter replacement left a slightly wider space with no clipping. This ordinary turn completed without a trailing error. The separate controlled replay above verifies the exact mixed-outcome sequence.
