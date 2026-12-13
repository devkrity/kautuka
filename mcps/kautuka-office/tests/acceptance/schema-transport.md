# Office write-tool schema transport

The Gateway's installed Microsoft.Extensions.AI 10.11.0 and OllamaSharp 5.5.2 serialized all four nested write-tool schemas exactly as discovered from the Office MCP server. An in-memory HTTP handler captured the tools from the native Ollama chat request after the Gateway parsed the discovery response and wrapped the functions for approval. The request used a fixed synthetic message. This experiment made no model calls.

Three Office package SHA-256 digests identify the comparisons.

| Schema | Package SHA-256 |
| --- | --- |
| Original operation name only | `30d841bab4e8aca40c54d07acb6c2c9cc4818b0b1685d03386a356dbfc4fe84a` |
| Typed operation properties | `1c151f8da0a15a7d160f96622d978338d78134214ad69c01841b511793801ea8` |
| Typed nested properties | `ffd7fc5bf2058648185a0f994ff7c6876254740e4db1bc78acf8270fe38d9f4c` |

The original MCP operation object listed only `op` and omitted `additionalProperties`. OllamaSharp supplied `additionalProperties: false` in its HTTP request, making ordinary operation fields invalid. The intermediate schema declared operation fields, but chart details and elements of several arrays remained unspecified. The final capture retained required nested fields, array items, value alternatives, numeric bounds, mutually exclusive fields, the named-or-inline theme, and arbitrary column names in the Excel format map.

## Recorded model calls

Draft 2020-12 validation used the same 115 recorded Gemma and Qwen argument sets for all three schema versions. Of these calls, 78 returned connector success, 31 returned connector errors, and six lacked paired results. Success here describes the tool response. Either file fidelity or delivery may still fail.

| Format | Calls | Connector successes | Original valid | Typed valid | Nested valid | Successes valid under nested schema |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| DOCX | 42 | 30 | 0 | 40 | 38 | 30 |
| XLSX | 14 | 13 | 0 | 14 | 13 | 13 |
| PPTX | 36 | 17 | 1 | 36 | 29 | 17 |
| PDF | 23 | 18 | 2 | 23 | 20 | 18 |
| Total | 115 | 78 | 3 | 113 | 100 | 78 |

The nested schema rejected fourteen recorded connector errors and one unpaired call. Examples included a singular Word row value, an unsupported Word text color, an object in place of an Excel series header, a frame with an out-of-range type size, unexpected image-frame properties, and a slide with both a preset layout and custom frames. Valid JSON shape alone cannot detect repeated equivalent writes, invented text in speaker notes, missing tool calls, or poor visual composition. The captured sample included a duplicate successful Gemma Word edit and a structurally valid Qwen presentation with unsupported claims in its notes. None of the 115 argument objects was empty.

## Serialized function size

Each value measures the compact UTF-8 JSON bytes of the Ollama function object, including name, description and parameters. Token counts depend on the model tokenizer.

| Format | Original bytes | Typed bytes | Nested bytes |
| --- | ---: | ---: | ---: |
| DOCX | 2,795 | 3,512 | 3,903 |
| XLSX | 3,615 | 4,113 | 6,262 |
| PPTX | 3,102 | 3,729 | 4,793 |
| PDF | 3,085 | 3,484 | 4,419 |
| Total | 12,597 | 14,838 | 19,377 |

Isolated offline installation of the final archive returned all five tools through MCP stdio. Packaged smoke checks downloaded and opened a DOCX, XLSX, PPTX and two-page PDF. The connector suite passed 130 tests and 18 subtests with one skip. Those checks cover schema interoperability and direct tool use. Fresh uncoached model results are scored separately.

## Compact description challenger

A managed Gemma XLSX creation using the nested candidate reached the 360-second limit without invoking a tool or producing a download. Stop was accepted. A shorter connector-only package was built for a fresh ordinary-language comparison. Its SHA-256 is `1732e831ba943923c0ea7061b66a18f9faf7722e271ab94957de5cd3f0e908a1`. The five MCP tools and accepted argument shapes are identical. Descriptions were shortened, common alternatives were named in property descriptions and the Excel guide retained one complete creation call. An automated test executes that example and checks its native table, chart and calculated total.

The installed Ollama executable's Go build record identifies version 0.40.21, revision `e0e730131950d51c7a75b4381237212d9d1652e1`. The local gemma4:12b manifest selects the Gemma 4 renderer and parser. Its Go renderer lowers JSON Schema to a model-specific declaration. Complex top-level unions lose their branch definitions, and the property loop skips reserved schema key names, including a nested chart property named `type`. The challenger expresses theme alternatives and supported chart types in parent descriptions that the renderer retains. The underlying schema still validates the full original forms. [Pinned Ollama renderer](https://github.com/ollama/ollama/blob/e0e730131950d51c7a75b4381237212d9d1652e1/model/renderers/gemma4.go#L221-L548) · [Google's Gemma function-calling guide](https://gemma.ai/get-started/capabilities/function-calling/)

The offline comparison fed the real SDK HTTP functions into the publisher's function-declaration macro extracted from the locally installed Gemma GGUF. The measure is the macro output in UTF-8 bytes. Ollama uses its Go implementation of this template during inference, so the measure is a publisher-template proxy. It excludes Kautuka's system prompt, provider framing and chat history.

| Measure | Nested | Compact |
| --- | ---: | ---: |
| Four serialized model-facing functions | 19,377 | 13,171 |
| Four template declarations | 17,881 | 12,248 |
| Four function descriptions | 8,366 | 2,185 |
| Excel declaration | 5,570 | 4,119 |
| Excel function description | 2,419 | 581 |

The rendered challenger retains the theme key names, chart type choices, literal/formula guidance and the full Excel example. Its four MCP schemas reached the actual SDK request unchanged and have the same validation rules as the nested candidate. Offline package installation passed all four writer smoke checks. The connector suite passed 132 tests and 18 subtests, with one skip. These measurements do not establish first-call reliability. That requires fresh managed model turns using the two archive digests with identical prompts and comparable model/runtime conditions.
