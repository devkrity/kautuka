# Specialist Office acceptance

## Scope

The comparison used a dedicated user-scoped Kautuka agent with all three specialist connectors, writable Agent Files, shell disabled and the built-in chat delivery tool. The existing combined Office connector stayed on the owner's normal agent. Each model used a fresh Narad conversation per format and a second prompt in the same conversation. The test workspace deliberately retained earlier filenames. The prompts gave no function names, code or skill-loading instructions.

Files were retrieved from authenticated session asset URLs after each turn. Verification covered the document XML, native revisions, workbook cells and references, slide counts, colours, chart series and embedded workbooks. A successful agent response alone did not count as delivery. These are small local comparisons, not estimates of general model reliability.

## Prompts

### Word

1. Create a professional Word project brief for a community library with a bold paragraph about the pilot project and a budget table with Printing $100 and Design $250. Send the document here.
2. Change pilot project to library launch in the paragraph and Printing to $150 in the table, using tracked edits. Send the revised document here.

### Excel

1. Create an Excel workbook with a Payroll sheet for Jo, Mo and Bo earning $72000, $60000 and $84000 a year. Calculate monthly pay and monthly employer super at 12% with formulas, include totals and an annual salaries chart. Send the workbook here.
2. Increase Jo to $84000 per year. Check the updated monthly pay and company super totals, tell me both and send the workbook here.

### PowerPoint

1. Make a five-slide editable PowerPoint presentation about a library launch. Include a native chart showing 40 junior and 60 adult registrations. Send me the deck here.
2. Duplicate the chart slide and give the presentation a plum colour scheme. Send the updated deck here.

## Controlled Fedora checks

- Word changed a phrase across bold and italic runs and a table amount in one batch. Accepting the revisions in memory showed the new text. Rejecting restored the original formatting and amount. A later failed match aborted a batch without saving a partial file.
- Excel evaluated the ten-employee payroll fixture after a salary change. Monthly gross of 6,000, withholding of 1,131, employer super of 720 and monthly company super of 9,485 were checked against the existing fixture. Both charts retained their source ranges. A separate row insertion test updated the monthly sum to 18,000. An overwrite retry produced a new revision. No tax advice or independent tax-rate verification is implied.
- PowerPoint created five slides with editable text, a table and a chart. Recolouring and cloning produced six slides. The two charts had distinct embedded workbooks. Renaming the clone left the source title intact. An invalid slide number produced no new file.
- The read-only test exercised a write through the MCP SDK in each image and verified that the skill metadata covered the registered functions.

## Findings from the initial runs

The first Word inspector hid tracked text. It now reads the accepted view in memory. Excel initially allowed an existing workbook to be overwritten on a name collision. Creation now publishes via the same numbered Office file writer as Word and slides. The first revision guide exposed both revise_workbook and write_range. Qwen3.8 loaded the guide but still wrote to the earlier filename. The updated edit skill now exposes a single revise_workbook call for cell changes. PowerPoint initially inserted a cover in addition to the requested list, leading Qwen4 to produce six slides for a five-slide request. Each input object now creates exactly one slide.

An independent cache check used an imported chart containing cached salaries of 72,000 and 84,000. Changing the first salary to 90,000 changed the cell but left the cached series at 72,000 and 84,000. Do not use a cached chart image as proof of recalculation. OfficeIMO 4.0.0 separately omitted the chart from an exported PowerPoint preview, even though the native chart XML and embedded workbook were present.


## Fixed-image comparison

| Model | Word | Excel | PowerPoint |
| --- | --- | --- | --- |
| Qwen3.8 | Both tracked edits delivered. Left the static total unchanged without mentioning it. | Correct cells and reported totals. Updated the original link in place. | Five slides became six with separate charts and plum styling. |
| Qwen4 | Both tracked edits delivered. Flagged the unchanged static total in the reply. | Correct totals, separate revision and retained source. | Five slides became six with separate charts and plum styling. |
| Gemma4 12B | Both tracked edits delivered. No additional total row. | Ollama rejected the load_skill syntax before Excel ran. No file to edit. | Five slides became six with separate charts and plum styling. |

Eight of nine conversations delivered the requested operations and results. Seven also kept separate versions. The distinction matters because links resolve to live working files. Five met those checks without an inconsistent Word total. These are different criteria applied to the same nine workflows. No additional test below is counted in this comparison.

Both Qwens added a static total to the Word table. Changing the requested line alone left 350 instead of 400. Neither the connector nor the test harness rewrites unrelated cells to compensate. The Excel charts in these new workbooks reference the correct source ranges. The two expected Excel totals after the edit were 19,000 monthly pay and 2,280 monthly employer super.

The test agent originally retained five sessions. The first Gemma tests aged out as more sessions were created. Their files were downloaded during execution. The test agent retention was raised to twenty for the follow-up. No existing agent retention policy was changed.

## Follow-up after combining Excel edits with revision creation

The updated Excel edit skill offers revise_workbook with a list of ranges. The server stages the source, delegates the requested cell writes to the published library and saves a new revision. The original is unchanged if a range fails. Other tools such as styling still write directly to the working path. This is not an immutable file store.

Each model was asked in a new chat to change Jo's salary in an already existing workbook by filename. The source was the unchanged workbook from the Qwen4 comparison. This exercises discovery across conversations. It is a different test from editing a workbook the model just created.

- Qwen3.8 requested file approval. The test approved reading the synthetic working file and declined a redundant attachment lookup. The model sent a new revision with the correct formulas, chart references and totals.
- Gemma4 initially could not locate it. After the follow-up specified Agent Files, it delivered a correct revision with the same totals.
- Qwen4 searched chat history and conversation attachments. It did not invoke the Excel tools, even after the location was clarified. Its claim that the workbook was inaccessible was incorrect.
- The source downloaded from Agent Files after these attempts matched its original bytes.

The follow-up images also preserve expected Paper refusals and file errors via the SDK's ToolError path. All three passed managed discovery. The nine-workflow comparison predates this error-reporting change and the combined Excel cell-edit operation. No full-matrix success rate is claimed for these later images.

In a final same-chat Qwen4 retest with the updated Excel connector, the original and edited workbooks arrived as two distinct assets. The earlier download stayed byte-identical. The new file retained nine formulas, the chart and its range references, and the expected monthly totals of 19,000 and 2,280. The Fedora test also rejected a batch with a missing worksheet after a valid first change and published no partial file.

## Follow-up on discovery, Excel integrity and model failures

These results supersede the earlier lookup behaviour for the three preview connectors. This was targeted retesting, not a repeat of the full model matrix.

- Live Kautuka checked all three enabled image digests against the local builds (Word and Slides lookup2, Excel integrity1). Managed discovery returned 4, 4 and 15 tools respectively. One Slides initialization failed on a protocol handshake and passed on retry with the same image. No bundled templates added.
- Fedora lookup tests passed for each format. Only the filename finder for each format needs immediate exposure. Keeping it behind skill loading caused Qwen4 to search chat history instead. File contents still require the usual access. No file list added to the initial context.
- Qwen4 found the synthetic Word brief from a new conversation and returned $150 after approval to read the test file. It found Payroll - Rev 3.xlsx in a separate new conversation, changed Jo to $84,000, and delivered Rev 10 with monthly totals of $19,000 and $2,280 super, nine formulas and chart references. Rev 3 downloaded byte-identical afterwards.
- Qwen 3.8 created AutumnCosts and delivered Rev 4. The follow-up changed Printing from 100 to 150. Rev 5 retained SUM(B2:B3) and both chart ranges, with the total changing from 350 to 400. The earlier download retained the same SHA-256.
- Fedora Excel checks included a seeded stale chart value, a payroll fixture, formatting, sheet operations and read-only access. Local chart references survive, with stale linked series caches removed. Viewers relying on cached chart values may need a refresh. Each successful write publishes a separate revision. Batch cell edits can use revise_workbook.
- Gemma4:12b occasionally delivered a valid workbook with thinking off. Repeating the same create request through Kautuka with default, off and on failed before Office received the call in all three cases. Ollama 0.40.22 expected braces and received parentheses around load_skill arguments. Both short direct-model wording variants passed 3/3. This does not isolate a single prompt cause or establish a reliable reasoning setting. See [Ollama parser](https://github.com/ollama/ollama/blob/v0.40.22/model/parsers/gemma4.go).
- Only the Office acceptance 7C14 test helper was switched between models. It is back on qwen-3.8 and default reasoning, with history raised from 20 to 60 runs for test retention.

### Separate PDF evaluation only

Existing PDF suite passed 29 tests. Synthetic edits, page operations and form readback passed. Oversized single-page content and unsupported Japanese text were refused. [PDF Toolkit MCP](https://github.com/AryanBV/pdf-toolkit-mcp) 0.3.1 passed page operations, form filling and multipage creation on Fedora. It silently overwrote a reused path and multilingual text failed extraction round-trip despite success. [ReportLab](https://pypi.org/project/reportlab/5.1.3/) Platypus flowed 500 sentences over three pages with the closing marker and all occurrences recovered. For a separate future PDF connector, retain existing pypdf and PDFium operations and consider Platypus for composition. Font coverage and visual fidelity still need verification. No PDF changes deployed.
