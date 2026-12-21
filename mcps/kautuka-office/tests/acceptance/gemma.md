# Local Office skill benchmark

With Office's development dependencies installed and gemma4:12b served by local Ollama, run from the connector directory:

```sh
python tests/acceptance/gemma.py 1 2 3 0
```

Each line contains the scenario number, action, file type, pass flag, elapsed seconds and trace. No arguments runs the eight-case smoke set. Only synthetic files are used. The workspace is discarded at exit.

The model gets a fresh history for each request, the skill catalogue and load_skill. A successful load reads the actual skill over MCP and adds only its declared tools. The harness uses a local stdio server, text tool results and the Ollama chat API. It stops at the first successful write or after six model turns, including discovery. There are no model retries outside those turns. A transport or tool parsing error counts as a failure.

Each edit starts from a separately created fixture. The expected file must exist and reopen. Edits must create the expected revision without changing the original bytes. Word checks text, PDF checks page count and text placement, PowerPoint checks slide text and native chart labels and values, and Excel checks rows, chart presence, formula and cached total. These checks do not cover every formatting request, visual quality or all chart properties.

The four scenarios vary names and values and reuse some wording. These are development probes, not independent estimates of general reliability. This does not measure Gateway orchestration, chat delivery, image feedback or the phone UI. The first write metric counts verified passes with one call to the requested write tool, excluding discovery and inspection.

## Development results, 2026-12-21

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
