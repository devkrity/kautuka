# Office 4.1.0 split create and edit experiment

Disposable Fedora 44 Kautuka, managed container connector, synthetic agents, Windows Ollama through the lab relay. Same prompts as [4.0.0](fedora-office-4.0.0.md), fresh session for each format and follow-up edit in the same session. Context 16,384. Gemma4:12b reasoning on, Qwen3.8:latest reasoning off. One sample per task, different models and reasoning settings. These results cannot isolate a causal effect of the split.

## First build

Registered image `localhost/office-split@sha256:1012f9ec7f7db0652c5cfabaedc827d6ab4b8ba752790926dcf8c9f16b1f05c2`. Eight skills and ten functions. Timings in seconds for create / edit, including chat delivery when attempted.

| Format | Gemma | Qwen |
| --- | --- | --- |
| DOCX | 33.2 / 26.1. Original sent. Friday revision saved but missing from chat. | 51.6 / 24.0. Both sent. |
| XLSX | 136.9. Loaded skill, failed chart arguments, no edit possible. | 22.3 / 23.4. Both sent. Formula totals 25 and 28. |
| PPTX | 142.3. Skipped skill, eight failed calls including missing chart categories and an unknown tool name. No edit possible. | 28.8 / 18.7. Both sent. Native North 12 and South 18 chart preserved after safety edit. |
| PDF | 21.0 / 25.2. Original sent, revision saved only. Literal newline escapes in extracted text. | 26.4 / 16.8. Both sent. Friday revision preserved page two. |

Qwen loaded a skill for each of eight requests. Checked the actual session downloads separately from the model's final answer and checked saved files when delivery was missing. A finished run alone does not prove delivery.

## Follow-up build

Registered image `localhost/office-split412@sha256:76731c306c1c00b04a1b9c66fef5cdd881bd20e04a59b4e3e4f1eddfb7242011`. Shorter spreadsheet and presentation guidance, a native slide chart example, clearer tool descriptions and validation feedback. Only the two chart tasks were repeated through Kautuka on this build.

The relay recorded the initial Ollama requests before forwarding. Both contained 15 tools, including create_pptx and create_xlsx alongside load_skill, with both skill summaries and the chart field description already visible. The PowerPoint request took 10,530 prompt tokens for Qwen and 7,521 for Gemma. These counts include the full system prompt, all tools and the user request. After Qwen loaded its skill, the tool count stayed at 15.

Qwen delivered both originals and revisions. Verified chart labels, values and slide text, the worksheet formula, cached values and presence of the worksheet chart. Gemma called create_pptx directly again. Its next provider request included the validation feedback about categories and series.

After two failed calls, Ollama rejected malformed create_pptx arguments (62.5 s elapsed). In the spreadsheet run, Gemma tried to load the correct skill but Ollama rejected the call syntax before execution (32.4 s). Neither produced a file. These are distinct failures. Deferring schemas would address premature tool visibility but would still require a valid skill call.

The Office test suite passed 201 tests and 26 subtests with one skip. The archive validator and offline container example checks passed. This is an experiment, with no change to the personal stack, Gateway, Manager or file permissions.
