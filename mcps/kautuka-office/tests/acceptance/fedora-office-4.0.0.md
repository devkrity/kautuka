# Office 4.0.0 Fedora acceptance

## Setup

This test used disposable Fedora 44 WSL, the existing Kautuka Gateway and Manager, Narad sessions, and the prepackaged Office connector. Windows Ollama served gemma4:12b and qwen3.8:latest sequentially. A loopback relay set a 16,384-token context and counted provider tokens and incoming images. The test agents had a generic assistant prompt, shell disabled, synthetic workspaces and an editable Office grant. No personal accounts or files were used.

The managed registration reported six tools and four skills. Both the bundle path and source MCPB digest were empty for the container connector.

| Artifact | SHA-256 |
| --- | --- |
| Build input MCPB | 26120b308c5e8ddd31498a8f6392fd73aa0c1c070169fc3464e130f669246202 |
| Local image | c413050584ae74807027bb348751666153949ab62804137914e3329a6fa6493e |
| Image manifest | 48fbf20b4a8501be34eb09cdf80071b4bf1a454546bc21200164cac82e116748 |

## Mount checks

A separate rootless Podman check used the same image, a read-only root, disabled network, an isolated temporary directory and a synthetic workspace. Without a workspace mount the connector could neither inspect nor save. With a read-only mount it inspected the existing DOCX and the kernel rejected creation. With an editable mount both operations succeeded and the Fedora service account could read the result. Writes to the nested read-only attachments mount failed. These checks exercised the mount modes directly. The end-to-end model runs used the real Manager editable grant.

The previous save path hard-linked an owner-only temporary file. The connector now creates its temporary file exclusively using normal workspace permissions and still publishes without replacing existing files. No permission override or new grants are involved.

## Test prompts

Each format starts in a new session. The second request follows the first in that same session. The prompts contain no tool or skill names.

### DOCX

1. Create and send a one-page Word briefing called Harbour.docx for a coastal cleanup. Put the meeting at Pier 6 at 9 am on Monday, include three safety tips and a table assigning Jo to gloves and Kim to bags.
2. Move the meeting from Monday to Friday. Keep everything else unchanged and send the revised Word file.

### XLSX

1. Create and send an Excel workbook called Stock.xlsx with a Supplies sheet showing Item, Units and Unit price. Gloves 12 at 4, Bags 8 at 3, Tongs 5 at 7. Include a total formula for Units and a chart of Units by Item.
2. Change Bags from 8 to 11 units. Keep the formulas and chart and send the revised workbook.

### PPTX

1. Make and send Tide.pptx, a three-slide presentation for volunteers. Include a title slide, a safety slide mentioning gloves, and an editable chart comparing North 12 and South 18 bags. Use a dark blue theme.
2. On the safety slide change gloves to waterproof gloves. Keep the other slides unchanged and send the revised presentation.

### PDF

1. Create and send Fair.pdf, a two-page PDF. Put a community fair invitation for Monday at 9 am at the pier on page one. Put a packing list including water and sunscreen on page two.
2. Change Monday to Friday on the invitation. Preserve the second page and send the revised PDF.

## Earlier runs

- The full tool schemas produced an initial Qwen Word request of 22,322 bytes. The compact version keeps validation inside the connector and supplies examples through skill resources. A first Gemma run with reasoning off included malformed calls that Ollama rejected before dispatch.
- Both models initially wrote private files that could not be sent. With normal creation modes Qwen delivered and revised Word, Excel and PowerPoint. Its PDF attempt was stopped after eight failed writes. A character-count heuristic selected a poster for a ten-line list. The standard page layout is now the default. Poster remains an explicit choice. The error identifies the affected operation and page.
- A compact-schema Gemma run with reasoning off failed before the first Office write on three formats. The PDF was delivered but its revision repeatedly used unsupported argument names and was stopped. Common text and cell edit fields are now explicit. Reasoning and schema changes were not isolated, so differences cannot be attributed to one factor.
- With abbreviated fields and reasoning on, Gemma revised Word correctly but did not send the revision. It nested spreadsheet creation fields inside a cell value. The follow-up failed in the Ollama tool parser. PowerPoint used text where a slide body was required. That trial was stopped and the abbreviated variant was removed. The shipped MCP schema and the connector validator use the same complete set of fields.
## Typed function runs

The runs below used the image above. Gemma used reasoning on and Qwen used reasoning off. This is a functionality check with single trials, not a controlled model ranking. Seconds include model, tool and delivery time, rounded to tenths. Failed tools count every failed call recorded by Narad across both requests. The relay recorded one provider-facing image after each successful write.

| Model | Format | Create seconds | Edit seconds | Failed tools | Outcome |
| --- | --- | ---: | ---: | ---: | --- |
| Gemma | Word | 45.0 | 22.8 | 1 | Original sent. Correct revision in Agent Files only. |
| Gemma | Excel | 40.2 | 42.7 | 2 | Original sent. Correct revision in Agent Files only. |
| Gemma | PowerPoint | 44.4 | 24.0 | 2 | Original sent. Correct revision in Agent Files only. |
| Gemma | PDF | 18.1 | 28.9 | 1 | Both sent. |
| Qwen | Word | 48.0 | 66.7 | 10 | Original sent. Stopped repeated failed edits. See retest below. |
| Qwen | Excel | 26.5 | 17.4 | 0 | Both sent. |
| Qwen | PowerPoint | 33.6 | — | 3 | Invalid lab run. The build reused a local tag, making the registered digest unavailable. The digest was restored and the test repeated. |
| Qwen | PDF | 29.5 | 15.0 | 0 | Both sent. |

Downloads used the authenticated conversation asset endpoint. For absent sends the authenticated Agent Files endpoint supplied the independent check. Word inspection used python-docx, including table rows. Excel inspection used openpyxl with formulas and saved values. Both workbooks kept a native chart and SUM(B6:B8), with totals 25 then 28. PowerPoint inspection used python-pptx to check slides, editable chart categories and data. Both PDFs retained the second page while changing Monday to Friday on the first. Extraction showed an extra space after Friday. PDF layout fidelity across arbitrary viewers was not assessed.

Gemma omitted three revision sends despite the explicit request. In the Excel case its final response acknowledged the preview as if it were a new request. For image-bearing turns the Ollama message sequence ended in tool then user. This observation alone does not establish why the model stopped. No workaround, implicit sharing or shared transport change was applied.

## Word correction and retest

The Qwen Word document had location and time in a single paragraph separated by a Word line break. The old guard rejected edits anywhere in that paragraph. The final image matches within each line while preserving native breaks and run formatting. Complex content and ambiguous matches still fail. No other connector behavior changed between these two images.

| Final artifact | SHA-256 |
| --- | --- |
| Build input MCPB | 7d390ccea09883626d367741d20363617c375a0f5ac578ba713d4a55aa414332 |
| Image | 3b9784565d0cdef49c65c2024bc2723d14fd29d46e86fb17fe37635bc1d20c3e |
| Image manifest | c896b6214098d718cfa6cb276f8d6425f3a09e2b5cf5b778378c6093782afcaa |

The final image passed the offline create and edit examples with previews in all four formats, along with the three standalone mount checks. The Office suite passed 201 tests and 26 subtests. The opt-in desktop PowerPoint check was skipped. The MCPB archive validator passed. The image is local to the Fedora lab.

Qwen repeated the three-slide PowerPoint task and delivered both files in 35.5 and 21.0 seconds. The native chart retained North 12 and South 18, and the requested text changed on slide two. The Qwen Word replay through the local connector preserved the break and changed only the day. A fresh session asked to read an attachment that was not in that conversation and paused for approval. The original chat download had succeeded before the retest. Later its session lookup returned 404 even though the Agent Files copy was byte-identical. The synthetic agent was configured for five retained sessions. Gateway logged two session prunes when more sessions were added, and the two oldest test sessions (Word and Excel) became unavailable. Their working files were still present.

A new session naming Harbour.docx in Agent Files loaded the Word skill and edit reference, inspected the existing file, revised it and sent it in 46.2 seconds. The authenticated chat download preserved the location line, the line break, the safety tips and the two assignment rows. The only text change was Monday to Friday. Gemma repeated the Word pair as Port.docx in 26.5 and 36.0 seconds and preserved the original. It again sent the original and omitted sending the revision. This is an outstanding delivery limitation.

The retest covered the changed Word engine and the interrupted presentation case through Kautuka. The Excel and PDF engine code was unchanged and those live trials were not repeated on the last image. No personal installation or client was updated.
