# Local Office skill benchmark

With Office's development dependencies installed and gemma4:12b served by local Ollama, run from the connector directory:

```sh
python tests/acceptance/gemma.py 1 2 3 0
```

Each line contains the scenario number, action, file type, pass flag, elapsed seconds and trace. No arguments runs the eight-case smoke set. Only synthetic files are used. The workspace is discarded at exit.

The model gets a fresh history for each request, the skill catalogue, load_skill and read_skill_resource. A successful load reads the actual skill over MCP and adds only its declared tools. The harness uses a local stdio server, text tool results and the Ollama chat API. It stops at the first successful write or after six model turns, including discovery. There are no model retries outside those turns. A transport or tool parsing error counts as a failure.

Each edit starts from a separately created fixture. The expected file must exist and reopen. Edits must create the expected revision without changing the original bytes. Word checks text, PDF checks page count and text placement, PowerPoint checks slide text and native chart labels and values, and Excel checks rows, chart presence, formula and cached total. These checks do not cover every formatting request, visual quality or all chart properties.

The four scenarios vary names and values and reuse some wording. These are development probes, not independent estimates of general reliability. This does not measure Gateway orchestration, chat delivery, image feedback or the phone UI. The first write metric counts verified passes with one call to the requested write tool, excluding discovery and inspection.

## Presentation delivery probe

Run from the Office directory with an installed Ollama model. The default sends only text results. Add `--previews` for a vision-capable model to include returned previews as user-role images. Add `--mixed` for simulated history and home-device tools.

```sh
python tests/acceptance/workflow.py gemma4:12b
python tests/acceptance/workflow.py gemma4:12b --previews
python tests/acceptance/workflow.py qwen3.8:latest --mixed
```

Each request has a fresh context with up to ten model turns and shares the previous file through its returned name. The probe continues after saves. It checks that the model sends one saved file once, finishes with text, avoids unrelated calls and preserves the original on edits. The delivery stub records the filename without sending a message. The other stubs have no external effects. Each result line records a zero-based stage and an answer excerpt for manual review. A failed stage stops the dependent sequence.

1. Create a short classroom presentation. Check slide count and topic.
2. Add slides on agents, skills and MCP. Check retained text and keywords.
3. Change the palette and add speaker notes. Check slide count, unchanged text, nonempty notes and a blue-dominant background.

This measures the local Office MCP server and the model's decisions with synthetic prompts. It does not judge visual quality, verify the meaning of the final answer or exercise live Kautuka policy, provider adapters or delivery. A valid result requiring several writes can still fail the single-write criterion.

## Skills with topic references, 2026-12-21

The first complete 32-case run after adding the resource reader and brief guides scored 27/32 within six turns and 13/32 on the first write. The earlier run below used fewer tools and different skill text. This comparison cannot attribute the change to any one factor. Gemma did not request a reference during these short tasks.

The longer presentation probe used a 16K context and a limit of 1,800 generated tokens per model turn. Qwen 3.8 (focused) and Qwen 4 35B A3B (mixed) each completed all three stages once. Both loaded a reference during creation and insertion, and used a single edit for theme and notes. Both requested a render and delivered exactly one file at each stage. No unrelated tool was called. These runs used text feedback. The two Gemma 4 12B attempts (text and preview-enabled) ended with HTTP 500 from Ollama before a successful write. No preview reached Gemma in either case.

### Wording comparison

A separate trial clarifying source placement on edits and adding creation field descriptions scored 26/32. First-write edit passes rose from 6 to 13 of 16, while creation lost an Excel case. Only the edit wording was kept. The final complete run used the same four rounds (1, 2, 3, 0).

| Final probe | First write | Within six turns |
| --- | ---: | ---: |
| DOCX create / edit | 4 + 4 | 4 + 4 |
| XLSX create / edit | 0 + 4 | 4 + 4 |
| PPTX create / edit | 1 + 2 | 3 + 4 |
| PDF create / edit | 3 + 2 | 3 + 2 |
| Total | 20/32 | 28/32 |

Two PDF replacements exceeded the selected text width. One PDF creation failed to parse in Ollama. One presentation chart duplicated measurements inside its labels. No supplementary resources were requested in this short-task run. The longer Gemma presentation probe again failed during creation, with Ollama reporting malformed JSON arguments before execution.

Both Qwen models repeated all three stages successfully with the final wording, including on-demand reference reads in the first two stages. Qwen 4 again left the simulated history and lighting tools unused. These probes do not reproduce the full set of tools, history, or policies of a real agent.

## Earlier development results, 2026-12-21

Windows, local gemma4:12b (4eb23ef187e2), thinking enabled, temperature 0, seed 42, 16K context, 1800 generated tokens per turn. The lab launcher yielded to active Kautuka runs between requests. Elapsed times include waits.

| Probe | First write | Within six turns |
| --- | ---: | ---: |
| DOCX create / edit | 4 + 4 | 4 + 4 |
| XLSX create / edit | 2 + 2 | 3 + 4 |
| PPTX create / edit | 0 + 3 | 2 + 4 |
| PDF create / edit | 4 + 2 | 4 + 2 |
| Total | 21/32 | 27/32 |

The preceding complete run scored 23/32 on the first write and 26/32 overall. Short exploratory runs are excluded. The final full run used an earlier PDF example cached at startup. Repeating all four PDF edits with the packaged example reproduced the same two passes and two misses. An alternative chart guide also scored 2/4 on presentation creation and was discarded.

One Excel creation produced invalid tool arguments in Ollama. One presentation omitted the chart and one duplicated values in the labels. Two PDF edits could not fit the replacement text in the selected span. All count as failures. A one-case difference is insufficient evidence of a reliable improvement.
