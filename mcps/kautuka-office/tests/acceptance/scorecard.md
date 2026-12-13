# Kautuka Office acceptance scorecard

The subsequent [dispatch and recovery evaluation](dispatch-and-recovery.md) covers the Gateway batching fix, Office validation changes and fresh two-model trials.

## Package and deployment

The candidate is `kautuka-office-0.1.0.mcpb`, SHA-256 `9d91b97bf29417b6250e7f6addafa4106f6da04b5731cf0e0e88f308b68ca5b1`. The isolated Linux Manager imported it in 27.23 seconds. Its catalog returned the same digest and all five tools. All 21 archive members matched the reviewed source and notices. The local Python suite passed 155 tests and 18 subtests, including the desktop PowerPoint tests. A separate extraction passed all 47 server and inspection tests.

The [frozen prompts and criteria](README.md) require an independently readable file, faithful content, preserved originals, correct native behavior, authenticated delivery and a successful turn. The [managed model ledger](managed-results.json) records each ordinary chat submission, its exact archive, input provenance, model, elapsed time, download hashes, access checks and assessment. It retains failed attempts, including usable files from a cancelled or duplicate-producing turn. The [separate Gateway fixture ledger](results.json) uses another transport and must be evaluated separately.

## Native editing and platform controls

| Area | Verified behavior |
| --- | --- |
| Word | A downloaded external briefing retained its header, footer, native table and unrelated paragraphs. Desktop Word rendered the corrected actual Gemma edit as a single page with Kim on First Aid and a Bad weather section. [Matched inspection trial](inspection-replay.md) |
| Excel | Desktop Excel recalculated an edited native table from 365 to 366 after increasing a source value, and its chart immediately changed. The unrelated sheet and original styles were preserved. [Native workbook and round-trip checks](manager-deployment.md#independent-file-checks) |
| PowerPoint | Desktop PowerPoint reopened the external deck, preserved the IDs and original notes, and rendered the newly inserted slide before the closing slide. The native chart and its embedded workbook agreed on 22, 35 and 41 bags. [Native presentation checks](manager-deployment.md#independent-file-checks) |
| PDF | Scripted managed edits covered text fields, actual image replacement, page reordering and deletion, extraction, merging and splitting. Poppler rendered unchanged pages identically and the updated form field remained editable. [Native PDF checks](manager-deployment.md#independent-file-checks) |
| Approvals and Stop | Approved files survived resume and reload. An accepted stop suppressed late output and closed a silent model stream. A managed control observed a single cancellation terminal within 2.837 seconds. [Approval evidence](approvals.md) and [cancellation evidence](cancellation.md) |
| Access and concurrency | Session, file-card and replay downloads matched for their owner. Anonymous and other-user requests were rejected. Two users revised different same-named documents concurrently with 3.399 seconds of overlap and preserved both originals. [Managed isolation controls](manager-deployment.md#downloads-and-concurrent-operations) |
| Chat display | The ordinary download control works in Chromium with authenticated file responses. The managed deployment checks also exercised the download APIs before and after reload. [Chat display evidence](chat-downloads.md) |

These checks span several explicitly identified builds. The ledger records the installed digest for each model result. An offline replay demonstrates a renderer correction without giving a failed conversation a passing grade.

## Final-package Qwen trials

Qwen passed 18 of 23 ordinary chat attempts on this package. Four workbook revisions ran before the archive switch and are listed below the table. The four creation attempts used fresh conversations. The PowerPoint row also includes one retry using the supplied brand file after the ordinary colour-code prompt failed before any tool call.

| Format | Passes / attempts | Download inspection |
| --- | --- | --- |
| DOCX | 5 / 5 | Creation, small and substantial edits on both generated and external files passed. The generated major revision flowed onto two pages, retained all existing content and kept the new heading with its paragraph. |
| XLSX | 1 / 1 | The newly created workbook showed January 80, February 110, March 95 and total 285. Desktop Excel recalculated to 286 on changing January to 81. The native chart updated with the table. |
| PPTX | 3 / 6 | Both small revisions and the external major revision passed. The generated-source major kept all native slides, notes and chart points but invented bag drop-off instructions. The fresh creation retry had correct branding and data but inferred volunteer growth from bags collected and added supplies. |
| PDF | 9 / 11 | The generated small edit and both major edits passed. The external small edit changed the right phrase and delivered a readable file, then the turn ended in error. The fresh flyer added an unsupported eligibility statement. All six additional PDF operations passed, including a 307.92-second merge. |

On the preceding package (`42e0fa92`), Qwen passed both small spreadsheet edits. The authored major edit timed out without a file. The external major edit delivered a workbook before cancellation, with January removed but April missing and a total of 215. The source remained unchanged. Publication occurred before the stop request. These four revisions belong to their original package in the ledger.

## Final-package Gemma trials

The matched external Word major passed in 21.79 seconds with one authenticated download. The table contains Jo, Mel and Kim with their assigned roles. The new Bad weather heading and paragraph say Jo will call everyone by 8 am if the cleanup is postponed. The matched branded presentation creation at temperature zero reached the six-minute deadline and was cancelled at 363.60 seconds without a download. The prior PowerPoint replay demonstrated the title-layout and chart-label corrections, but this fresh chat attempt failed.

Across the final package there were 19 strict passes in 25 submissions (Qwen 18/23, Gemma 1/2). The final Gemma pair targeted two specific regressions. It is too small to estimate general reliability. Across all managed packages the ledger contains 83 submissions (33 pass, 50 fail), plus two separate unsuccessful inspection-guide experiments. Counts include controlled retries and temperature variations. They do not estimate the probability of success for a random user.

**Release acceptance remains open.** The tests establish native file editing, delivery and two working Gateway fixes. Ordinary helpers still sometimes invent details, leave an edit incomplete, issue redundant writes or time out. A returned file can also survive a later failure in the same turn. Each outcome keeps its original grade. The final connector imports and runs, but the stated two-model conversational acceptance threshold has not been achieved.

The subsequent [Gateway fixes and Gemma timing investigation](colour-and-delivery.md) retested literal colour prompts and file delivery followed by an error. The results above retain the grades earned on the original Gateway.
