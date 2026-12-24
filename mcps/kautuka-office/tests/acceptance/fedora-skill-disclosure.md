# Skill-scoped Office tools through Kautuka on Fedora

This follow-up uses the [same prompts](fedora-office-4.0.0.md) and compares against the [eager split implementation](fedora-office-4.1.0.md). The registration on the disposable Fedora 44 stack reported ten native MCP tools and eight skills. The study image `localhost/office-split420@sha256:e8ed02a744dc6848b0e2b3a4925bf2dc2e8b44ccb4eef4f737a74dbc41a3d8b3` layers only the changed skill files over the previous split image. The ordinary offline rebuild could not download locked Python wheels. There were no changes to the image base, execution command, tool implementations, file grants or Manager.

Used the real Gateway, Manager, Narad, session asset downloads and Office container with Windows Ollama via the lab relay, context 16,384, Qwen3.8:latest reasoning off, Gemma4:12b reasoning on. No names of skills or tools in the prompts. The study uses one sample per task and has variable host load. Timings include cold starts and are unsuitable for speed claims.

## Model requests

| First PowerPoint request | Before | Skill scoped |
| --- | ---: | ---: |
| Office schemas | 10 | 0 |
| All tools | 15 | 5 |
| Qwen prompt tokens | 10,530 | 1,448 |
| Gemma prompt tokens | 7,521 | 1,186 |

Both models loaded the creation skill and received create_pptx and render_document on the next request. Qwen's follow-up prompt began with zero Office schemas. After edit-pptx it received inspect_document, edit_pptx and render_document. Shared functions appeared once. Each new skill was additive within its run.

## Downloads and journal evidence

Qwen delivered eight files in chat with zero tool errors. The original and revised slides contained an editable chart with North 12 and South 18. The safety slide changed to waterproof gloves. Stock.xlsx retained its chart and SUM formula, with the cached total changing from 25 to 28. The Word briefing kept the equipment table and safety tips during the Monday to Friday edit. The two-page PDF kept the packing list on page two. Extraction showed an extra space after Friday.

Gemma saved only a title slide to Agent Files, loaded the editing skill, tried edit_ppx and timed out under the 150-second test limit. There was no usable deck for a follow-up edit. The lab relay drained an outstanding Ollama generation after cancellation, delaying the next task. Gemma delivered an initial spreadsheet containing the SUM formula, total 25 and one chart. The follow-up edit repeatedly failed validation even though connector feedback reached the provider.

Gemma's Word original and Friday revision both arrived through chat, preserving the table and safety tips. Gemma delivered the two-page invitation PDF. After two rejected edits it filled the context (5,108 prompt and 11,276 completion tokens), and no PDF revision arrived. Four of eight requested files reached chat. The presentation follow-up was not attempted after cancellation. Each of the three incomplete runs was cancelled at the lab limit.

## Final build checks

The full matrix preceded a prompt-size accounting correction, a guard for skills lacking metadata and removal of an early return when the loader is unavailable. On the final build, repeated the two delayed create requests alone in fresh sessions. Gemma delivered the Excel workbook in 32.5 seconds and Word briefing in 16.2 seconds. Verified both downloads including the formula, chart presence, safety tips and equipment assignments.

A new Qwen agent with Office approval required loaded create-pdf, paused and produced a pending request for Check.pdf. Narad recorded approval, resume, exactly one create_pdf and a successful send_file_to_chat. The downloaded PDF contained the requested Friday tea invitation. This tested live approval resumption within the same Gateway process. Process restart with an outstanding approval was not exercised.

Targeted Gateway tests passed 99 with one skip for the missing sandbox base image. The Office suite passed 201 with one skip and 26 subtests. No personal installation was upgraded.
