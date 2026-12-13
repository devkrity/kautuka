# Deployed connector fidelity verification

Test the canonical 0.1.0 bundle with SHA-256 `3a226358e5ee46cfba16ccbab75d0fbe2fa2257380a32ff32e5911b7fa35aa82` in the disposable Kautuka environment. A package installed with the expected digest and advertised tools is a prerequisite.

## Cases and grading criteria

Submit the [frozen ordinary creation and major edit prompts](prompts.json) separately for each format and model. Attach the actual creation output to its edit. If no usable output is available, identify and hash the substitute source; that edit cannot demonstrate a complete generated-file chain. Count a separate edit of an external mixed-format PowerPoint as a targeted regression.

For each submission record the original brief, the tool operations actually sent, which writes succeeded, the number of output cards, verified download digest, terminal state and elapsed time. Grade the file against the accepted operations. List any difference between those operations and the original brief separately. A rejected call or missing download is observable but cannot establish rendering fidelity.

Open delivered files independently. For Word compare visible text, editable table rows, headings, styles, document flow and untouched material. For Excel verify sheet and table data, formulas, calculated results and the editable chart in Excel. For PowerPoint check slide order, slide text, speaker notes, chart data and styling. For PDF check page content, order and readability; when appending, compare the original pages visually before and after. A bona fide edit must preserve original file bytes and unaffected content. Distinguish changes to metadata or format bookkeeping from changes to user-visible material.

Keep the normal Office connector, existing helper settings and live stack unchanged during testing. Use no draft reviewer. Restore the test environment to a stopped state after evidence collection.

## First attempts on the isolated deployment

The active Gateway SHA-256 was `cfcb1b7baf73aa71552d8193f048d58e9587cb7fa17c0fb3d9374b748932d68b`. Manager imported the expected connector and advertised its inspection tool and four write tools. Each model ran locally at 32,768-token context with existing helper settings.

All 13 files delivered across the 16 initial turns matched the accepted operations in the independent reader checks. All eight major edits preserved the unaffected content examined, and all eight original uploads remained byte-identical. Qwen created and revised its own file in all four formats. Gemma completed that chain for Word. Its first deck, workbook and PDF creations produced no file after invalid arguments. Those three major edits therefore used externally authored sources.

| Format | Creation evidence | Edit evidence |
|---|---|---|
| Word | Both files matched the supplied native text blocks, styles and role tables. Gemma’s layout was sparse. Qwen’s accepted call included an unsupported 9:15 start and a noon equipment-return instruction. | Kim and the conditional bad-weather call were added. Word kept the old paragraphs and table rows. The Qwen document reflowed to two pages with the new heading and paragraph together; the Gemma edit fit on one page. |
| Excel | Qwen’s data, table, working formula and editable chart matched its write. The three starting values summed to 285. Gemma’s first call supplied an unsupported sheet field and produced no workbook. | Both revisions had February 110, March 95 and April 150. Excel calculated 355. Increasing February by one changed the total to 356 and the chart point to 111. Cell styles and unaffected material survived, including the external workbook’s Record sheet. |
| PowerPoint | Qwen’s three-slide deck opened in PowerPoint with editable chart and embedded values 22 and 35, violet and amber, and matching notes. Gemma’s first call supplied an object where a body string was required. | Both decks gained July 41 and a new slide. Prior notes and geometry survived. Qwen’s opening and closing slides rendered identically to their sources. Its new material included unsupplied logistics in the call. Gemma’s fallback edit produced the title-only slide it requested. |
| PDF | Qwen’s selectable text and enforced palette matched. The documented PDF font mapping used Helvetica/Bold for the configured Arial family. Gemma’s first creation repeated an invalid section-text list and produced no file. | Qwen appended the requested page with the first page’s content stream and pixels intact. On Gemma’s external source all three original pages retained their streams and pixels, and the Volunteer field remained writable. The repeated heading on its fourth page came from the accepted operation. |

The [per-turn ledger](deployed-fidelity-results.json) includes case names, file hashes, source provenance, tool outcomes, arguments digests, timings, access checks and independent reader grades. The overall result also scores the original brief and visual quality, so a file can match the tool call and still fail that broader grade.

## Targeted regression and separate retries

The cross-run PowerPoint edit passed in 24.10 seconds. Changing North Pier to East Pier preserved the bold teal first word, italic magenta second word and 38-point Calibri. PowerPoint rendered the second slide identically and both sets of speaker notes remained intact.

Gemma received one additional fresh ordinary creation request for each of its three initial no-file cases. The deck retry again supplied invalid body entries, reached the six-minute limit and delivered nothing. Excel creation succeeded in 22.59 seconds; the submitted chart title contained a literal `</h5>`, which Excel displayed. Its major edit on that generated workbook issued the same successful write twice in one 38.93-second turn. Both downloads individually matched the edit, recalculated and retained the native chart. Their ZIP containers have different hashes but all 15 extracted parts match byte-for-byte. This is a duplicate delivery, not a successful single-file turn.

The PDF retry succeeded in 70.45 seconds on the seventh write and produced the requested sections. Its major edit in 28.36 seconds used the generated PDF, appended the packing list and preserved the original page stream and raster exactly. The retries are not part of the original 16-turn results.

Across the 16 initial turns, one targeted regression and five supplemental turns, 18 of 22 conversations delivered 19 files. All 19 were checked against the accepted writes. All 11 edit turns preserved their original uploads and the unaffected material checked in the revisions. Live card, session and reloaded downloads matched the verified file digest throughout; anonymous and other-user requests were denied. Four turns without an output cannot be scored for rendering. Eleven of the 22 turns passed every criterion including the brief, design and delivery. These figures describe this set of test cases.

No changes to the connector or helper settings were needed to perform the comparison. The tested archive remains the rebuilt candidate identified above.

In a second fresh-login check after the whole suite, ten outputs in the ten retained sessions were still downloadable. Twelve older sessions returned HTTP 404, consistent with the existing five-session retention setting on each helper. Each delivered file had already passed its immediate authenticated reload check. This later sweep verifies continued access only for retained sessions.
