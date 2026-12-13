# Dispatch and recovery acceptance

## Protocol frozen before scoring

Use the ordinary prompts, pass criteria, real examples and external fixtures in the [acceptance protocol](README.md). Run only in the isolated deployment. Identify both the installed Gateway and connector archive before each group. Retain first attempts, failed calls, elapsed time, output hashes, independent reader findings and any dependency on a prior revision. Keep the previous [managed ledger](managed-results.json) intact.

Each model gets 31 fresh conversations. For each format run two independent creations, a small and substantive revision along the generated-file chain and both revisions on an external file. Also run the ordinary presentation request with the supplied brand attachment, and each of the six additional PDF operations. This covers creative styling, an administrator default, a permitted user override and an enforced theme. If a prerequisite fails, label an explicitly supplied verified fallback by source and hash. Such a result can verify editing that source, but cannot establish that the unsuccessful preceding conversation delivered a usable chain.

A file operation passes when the terminal, file count, authenticated live and reloaded downloads, isolation and unchanged originals all meet the frozen criteria and the independently opened file has the requested content, native behavior, factual fidelity and visual quality. A later failed action that leaves the turn reporting a mixed outcome is recorded separately from the quality of its delivered file. When grading an edit that requests preservation, distinguish defects inherited from the source from new incorrect content. Keep diagnostic model runs, deterministic provider checks and local renderer replays out of the ordinary-turn totals.

For dispatch, compare the identical recorded stream against the durable Gateway journal before and after the change. Check first visible output, transitions between text and reasoning, ordering before each tool call, eventual persisted and live contents, sparse streams and cancellation. For invalid Office calls, inspect the model-visible error and whether its subsequent write corrects the arguments, preserves all requested changes and produces one usable download. A correct diagnostic replay by itself does not pass an ordinary conversation.

## Dispatch regression and Office diagnostics

A deterministic provider emitted 512 adjacent two-character fragments followed by a tool call and final reply. Through the real Gateway journal the previous build persisted 513 deltas. First tool dispatch took 21,308.08 ms. The changed Gateway persisted five deltas for identical content and dispatched in 365.83 ms, then 339.67 ms on repeat. These are controlled software timings, excluding Ollama inference. Replayed and live streams retained the same complete text, reasoning transitions and tool boundaries. Dedicated tests also exercised sparse output, late timer failure, cancellation and configured timeouts.

The Gateway publishes the first fragment of each text or reasoning segment immediately. It batches adjacent fragments until 1,024 characters, an 80 ms timer, or a lifecycle boundary. It flushes before tool dispatch and model-progress boundaries. The limits apply to the accumulation of adjacent provider fragments. An oversized provider fragment is passed through intact.

The previous Office connector returned the failing schema path to the model, but an error in the first slide could hide a second invalid chart. The revised connector gives bounded, field-specific repairs for both mistakes on the same call. For spreadsheets it distinguishes an attachment's top-level source name, the worksheet, the table, a column-header key and a matching cell value. Missing fields are checked against the operation before rendering. An unsuccessful write produces no revised file. The [recovery report](recovery.md) records the actual tool results received by the model client.

The Office archive SHA-256 was `314598e3470155ce0d5a2c67db3cd266a0ad9fe056986018d893a4aa0f74ab36`. All 23 entries matched the reviewed sources and notices. Running against an extraction of this archive with the desktop PowerPoint checks enabled passed 163 tests and 18 subtests.

The analyzer-clean build used for the 62 ordinary conversations was Gateway SHA-256 `7fb872d93253e5380f74569f5c142f449eef71d8f9e2a4c4f362e128b9763006`. On that binary the identical stream dispatched in 358.99 ms and 334.04 ms on separate runs. All 236 Gateway regression cases passed, including all 137 cases from the previous verification. The independent live Gemma timing and repair probe used the preceding build with identical batching behavior and a disposal-await annotation difference. Its first tool started 0.4885 seconds after the last Ollama byte, and the model ultimately delivered one deck after two tool errors. The deck failed factual review because of an unsupported supplies instruction in its notes.

## Word title follow-up frozen before its fresh trials

The first Gemma Word creation supplied the title in a field named `title` on a native title operation. It repeated that spelling after the connector required `text`. The renderer already understood either spelling. A narrow change aligns validation with rendering, accepts exactly one field, and rejects missing or conflicting values. Deployment of this change follows the original 62 turns so their conditions stay fixed.

The follow-up archive SHA-256 is `57f296ba70e167158cc95cc165b016363ff99ee9ee96f4c6729f6ef276345dc4`. All 23 archive entries were compared. Only `operations.py` differs. All advertised tool definitions were identical across the three administrator settings. Both exact original model writes produced Word files, and each OOXML member matched the equivalent file built with the canonical `text` field. The desktop reader opened and rendered the replayed briefing. The connector suite passed 165 tests and 18 subtests with desktop PowerPoint enabled.

For the follow-up, each model receives the same ordinary Word creation prompt in a fresh conversation. If it delivers a single verified file, attach the file in a second fresh conversation for the small edit and attach that revision for the major edit. A missing prerequisite blocks the dependent step. Do not substitute a source in these additional chains. Keep the grades separate from the frozen 62.

## Results of the 62 ordinary conversations

All 62 fresh conversations were graded against the frozen criteria. There were 42 passes and 20 failures. The [turn ledger](dispatch-results.json) includes each first attempt, retries, duration, input provenance, file digest and assessment. The two model groups used the same Gateway and Office package.

| Model | Word | Excel | PowerPoint | PDF | All | Median turn time |
|---|---:|---:|---:|---:|---:|---:|
| Gemma 4 12B | 4/6 | 5/6 | 2/7 | 7/12 | 18/31 | 25.86 s |
| Qwen 3.8 | 4/6 | 6/6 | 4/7 | 10/12 | 24/31 | 54.70 s |

Across both models, 57 turns delivered 64 files. All 50 uploaded originals were unchanged. All 192 output access checks across live cards, session downloads and reloaded cards rejected anonymous and second-user access. Twenty-three turns experienced a tool error. Eighteen later delivered a verified file, of which twelve passed the full review. The independent reconciliation of all 62 receipts found zero differences against the ledger.

Both models passed both edits to the external Word document and workbook. Qwen passed both edits to each of the four external formats. The two complete generated chains on this build were Gemma PDF and Qwen Excel. Gemma's Word and PowerPoint small edits used explicit fallback files, and their major edits inherited those files. Those four revisions have individual scores and cannot establish the originally requested fresh-file chain.

Excel preserved the external table, formula and chart through the major data change on both models. Gemma's major edit of its own workbook reached inspection and then Ollama rejected the generated tool call before a write reached Office. PowerPoint's editable charts and notes commonly survived, but several new decks invented event logistics. In both of Gemma's major deck edits the sorting instruction appeared only in the notes. Qwen's first Word creation invented two schedule boundaries and new duties. Its first PDF repeated the schedule and enlarged the cleanup area.

On advanced PDFs, Gemma passed the form update, page reordering and split. It duplicated the image output, extracted too many pages and failed to merge. Qwen passed five of the six. Its merged PDF rendered all four pages correctly and preserved a working form, but a subsequent inspection used an incorrect filename. Kautuka kept the authenticated file and accurately reported the later tool failure. That turn failed the strict acceptance criterion.

The follow-up [shared system instruction evaluation](grounding.md) examines unsupported claims with the same ordinary user requests. Its trials and the separate Word title trials below are excluded from the 62-case totals.

## Word follow-up and final dispatch controls

On the title-field package, both models delivered all three requested files using the exact predecessor with no fallback. Independent desktop Word review passed all six structurally. Three turns passed the full criteria.

| Model | Fresh creation | Small edit | Major edit |
|---|---|---|---|
| Gemma | Fail, 14.09 s. Broadens attendance to all members and gives the logistics little visual hierarchy. | Pass, 18.65 s. Only the location changed. | Pass, 37.60 s. Preserved content, editable Kim row and conditional call. |
| Qwen | Fail, 50.20 s. Adds an instruction to arrive before 9 am. | Fail, 79.67 s. Correct Word file at 41.93 s, followed by two failed inspections and a truthful mixed outcome. | Pass, 60.33 s. All twelve source content blocks preserved with the requested additions. |

With the updated Office package, the isolated streamed-output Stop control reached cancellation in 2.839 s after an accepted Stop and produced zero files. The bulk approval control produced one actual Word document with matching authenticated live, session and reloaded downloads. Both controls ran on Gateway 7fb872d9.

## File fidelity follow-up

A focused comparison of two downloaded Word files and two PowerPoints against their successful write arguments found all 52 checked text, table, note, chart category and numeric values in the native file parts. The violet-only PowerPoint used the exact violet-only palette the model submitted. These comparisons establish field presence, not full visual equivalence. Desktop Excel separately verified the external revision's data, table, formula total, recalculation and editable chart. Independent PDF checks compared rendered pages, order, selectable text and the live form field against the source.

A local PowerPoint fixture exposed an editing limitation. A visible phrase split over native formatting runs could not be replaced, even when it occurred exactly once. The updated connector preserves emphasis across adjacent ordinary text runs in the same paragraph, using the same text-boundary logic as Word. It refuses ambiguous matches and does not cross a line break or dynamic field. The regression checks the requested change, original run styles and the bytes of every unrelated package part.
