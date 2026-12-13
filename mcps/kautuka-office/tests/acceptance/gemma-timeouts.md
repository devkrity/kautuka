# Gemma timing comparison

These diagnostics accompany [the Gateway follow-up](colour-and-delivery.md). The original `gemma-final-zero-pptx-create` timeout (363.60 s) had no per-request trace. It remains a failure in the [managed ledger](managed-results.json). We started three fresh conversations with the same prompt and attachment. Gateway builds changed between sessions. Each direct replay used the exact request bytes from the corresponding managed conversation.

## Setup

* [pptxBrand.create](pptx-retry.json) UTF-8 SHA-256 `d2cd7b615f733fe7c0d5ac2dbe69ba7f1d9b7d9410469d8800841b5b6dddc29f` and [Brand.json](Brand.json) SHA-256 `7cffd1ff72ff9f350fc2ef4de80f014b6561c8401675b73ef98295661a4a367c` with an administrator default allowing user overrides.
* Managed Office package SHA-256 `9d91b97bf29417b6250e7f6addafa4106f6da04b5731cf0e0e88f308b68ca5b1`. Ollama 0.40.21, `gemma4:12b` digest `4eb23ef187e2c5462566d6a1d3bbbc2f1346d0b4327cbb66d58fffbcc9b2b05c`, resident at 32,768 tokens. Streaming, five Office tools, temperature 0, top_p 0.95, no explicit think flag, seed or generation limit.
* A loopback relay in the disposable Linux deployment timed upstream HTTP responses. It kept request bodies in RAM for the duration of each test. Replays posted the selected body to the same Ollama `/api/chat` route after restoring the provider. They retained tool definitions and message history. The direct Ollama replays stopped at tool proposals. Raw model responses are excluded from this report.
* Numbering counts only requests carrying all five tools. The table measures each request through its last received chunk. They exclude provider readiness checks, dispatch, tool execution and chat completion. Prompt caching and runtime state can differ between calls.

## Timings and effective request digests

| Session and request | Managed seconds | Direct seconds | SHA-256 of request body |
| --- | ---: | ---: | --- |
| A initial | 14.787 | 14.036 | `ceac673cf62484d1bea07bf848dddae8de1e42aa4d290c84cc99fd62a384c78f` |
| B initial | 19.456 | 15.715, 15.475 | `fce9ed641225497cc186d5f3eebf01693316cd996607d5955f65ba9617a7b445` |
| B third, after two errors | 285.333 until disconnect | No replay | `24283cb86ecca8cc419bef1081c02e669ab01e7aa9aeb6a8925cda605d4b679d` |
| C second, after one error | 307.199 until disconnect | 10.521 | `5d62e2de71995f9486d5fef1b5a39d696936e96de637d0bd3ddcba2b894766f1` |

**A** reached a file card at 69.413 s and finished in 76.094 s including download checks. The first two writes failed. The third succeeded. The three requests following the initial call took 6.389, 9.051 and 2.001 s respectively. This diagnostic established delivery only.

**B** produced a tool call on the initial managed request and both direct replays. They used 3,693 prompt tokens and generated 1,114, 962 and 1,004 tokens respectively. The first response ended at 28.481 s into the turn. The Gateway journal recorded another 543 streaming deltas until 58.923 s. The server recorded the first tool start at 59.435 s and the observer saw it at 59.729 s. This places 30.442 s of delay in the stream-processing interval before dispatch. The first tool finished at 61.897 s. The second provider request took 11.968 s. Both writes failed.

The third provider call began at 77.100 s. Ollama returned 16,721 streamed chunks, zero visible characters and zero tool calls before disconnection. GPU use was 90–96% across 28 samples during generation. The observer received Stop acceptance at 360.416 s and the server recorded cancellation at 360.739 s with no file. The provider connection closed just afterward. The earlier dispatch lag and this sustained provider activity are separate observations.

**C** on Gateway build `e4328c2b` also showed a delay before the first tool start. The initial request took 17.141 s. Between the last upstream chunk at 29.128 s and the first server-side tool start at 50.415 s, the journal recorded another 332 deltas. The write failed at 54.205 s. The next provider call began at 55.349 s. It returned 18,687 streamed chunks without a tool call or visible content. GPU use was 92–96% across 30 samples. The observer received Stop acceptance at 360.480 s. The server recorded cancellation at 360.581 s and delivered no file. The relay saw the connection close at 362.548 s.

The direct replay of C's 20,985-byte continuation produced one `write_pptx` call in 10.521 s (4,751 prompt tokens and 645 generated). It did not reproduce prolonged generation. A separate direct diagnostic with `think=false` and identical message and tool hashes produced one `write_pptx` call in 4.963 s (4,746 prompt tokens and 208 generated). The variant request SHA-256 was `567e6e369a1decc4ae4c0521c0bd802a309459f7de23dd879ad345a7b327896f`. Neither proposal was tested for validity.

**Interpretation.** The journal shows measurable Gateway delay. Both instrumented timeouts spent most of their wall time receiving non-display output from Ollama after failed tools. Direct token counts varied even at temperature zero. A single fast replay of a slow continuation cannot establish which runtime condition triggered it or predict the effect of changing a default.

## Why the writes failed

Replaying the recorded tool arguments locally with the same brand attachment and administrator theme identified contract errors. This check compared the connector Python source to the archived source after normalizing line endings. The streamed chat errors alone did not identify the offending fields.

* A sent `theme` inside a slide operation and then used `text` on slides. The third write succeeded.
* B provided objects where the slide body required strings. The chart also lacked `categories`, including on the second attempt.
* C also sent objects in the slide body. These schema errors preceded slow continuations. This sample cannot establish that a particular error caused prolonged generation.
