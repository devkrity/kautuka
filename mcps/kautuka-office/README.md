# Kautuka Office

Ask a helper for a Word document, Excel workbook, PowerPoint presentation or PDF. To revise a file, attach it and describe the change. Ask the helper to link the file in chat when you want to download it. Office saves a new working file using the requested filename. If that name is taken, Office adds a number such as `Plan (1).docx`. The supplied document stays intact.

Examples of ordinary requests include “Turn these notes into a committee briefing”, “Add the new figures to the attached workbook and update its chart”, and “Move the appendix to the end of this PDF”. Include any facts or figures the helper needs. Attach the previous download to continue in a fresh conversation.

Administrators install and bind one MCP bundle. They can leave the design open, set a default theme, or enforce a palette and font policy. With overrides enabled, users can ask for particular colours and typography or attach a theme JSON file. Font availability and layout options depend on the format. [Installation and theme settings](INSTALL.md)

## Preview and formatting

Each write returns the saved filename and a compact description of the operation and final structure. The connector renders a low-resolution JPEG from the output bytes in a disposable offline worker. For targeted slide and PDF edits the preview focuses on changed pages when their positions remain stable. The preview shows up to six numbered pages from the first output, at most 960 pixels per side and 120 KiB before MCP encoding. Layout and font substitutions can differ from the desktop application. A failed preview leaves the working file available and reports the failure. Models without image support can use the text result.

Use `render_document` with an exact source and optional one-based page numbers, including for slides. For a workbook, select a visible sheet and optionally an A1 range. The range view shows cell content only. A preview can include sensitive content anywhere on a selected page and goes to the configured model.

Word supports `format_paragraph` with an optional run index and `format_cell` for table cells. Excel supports `format_range` for existing cells. Text frames in PowerPoint and PDF support colours, fills, type size, font, bold, italic and alignment. PDF frames use Helvetica, Times-Roman or Courier. PowerPoint and Excel chart definitions accept one colour per data series in series_colors. Use theme roles or six-digit RGB colours. Enforced themes restrict colours to roles and fix the font.

## Editing support

Set source to the exact attachment name and supply only the changes. In Word, after_heading selects an exact heading for an insertion, and paragraph_text identifies a paragraph by a unique excerpt for a citation, bookmark, cross-reference or removal. PowerPoint accepts slide_text and PDF replacements accept page_text. Text selectors are case sensitive and fail on missing or ambiguous targets. For a named Excel table, use update_record with a unique key. Inspect the source before changing it.

| Format | Native content and revisions | Boundaries |
| --- | --- | --- |
| Word | Flowing paragraphs, headings, tables, pictures, a highlighted paragraph, headers and footers. Insert or remove paragraphs, append or remove table rows and add section breaks. Change one unique body or table phrase, or replace every occurrence across the body, tables and defined headers and footers. | Replacement requires plain paragraphs. A match in a field, link, drawing or other complex paragraph stops the edit. Linked sections keep sharing their original headers and footers. Word applies pagination when it opens or prints the file. |
| Excel | Worksheet tables, formulas with calculated values, number formats and native charts. Update a cell or record, append or remove records and resize matching totals and chart series. | The engine calculates a documented subset of Excel formulas. Unsupported dependencies can prevent an edit. Inspect the source table and chart before changing data. |
| PowerPoint | Editable slides, speaker notes, category charts with embedded data, and attached images. Insert, move or remove slides, edit a phrase, update notes or replace chart data. | Chart revision supports single-plot category charts. Text changes require a unique formatted run. A new slide can use the neighbouring master. Imported decks may contain unsupported layouts, animations or embedded objects. |
| PDF | Selectable text, editable text fields, checkboxes, simple choices, illustrated pages, image replacement, page reordering, extraction, merging and splitting. | Native text editing supports a unique phrase in compatible text objects. Scanned pages need a separate OCR workflow. Replacement images must be independent image objects. Signed, encrypted and complex forms require separate handling. |

Word supports paragraph typography and continuous sections with up to three columns. A workbook can place multiple editable charts beside or below its table and include an attached picture. PowerPoint and PDF can position the title, text, artwork and theme-coloured shapes independently. An image can show the whole photograph or fill its frame with a centred crop. Both options retain the original image. The helper can also use ready-made layouts for simpler requests.

New worksheets start table headers at A5 and data at A6. Requested totals appear on row 3. Formula cells use objects such as `{"formula":"=B6*C6"}`. Plain strings stay text. The connector recalculates numeric cell references, one arithmetic operation per formula and `SUM`, `COUNT`, `AVERAGE`, `MIN` or `MAX` on a single column range or table column. `MIN` and `MAX` can also compare separate cells and numbers across sheets, as in `=MIN(B6,Inputs!$C$6)`. Use intermediate columns for longer calculations.

An explicit restyle can change the palette and typeface of supported connector-generated slide decks and PDFs. Those formats keep layout information with the generated material. Imported, mixed and older files may require individual edits. A PDF restyle checks that every line fits its original region before returning a revision.

A PDF page has fixed geometry. Replacing a phrase cannot make surrounding paragraphs reflow as they do in Word. Generated PDF text uses standard PDF typefaces, with a serif, sans-serif or monospace face selected from the theme family. Word, Excel and PowerPoint use font-family references. The bundle supplies no standalone font files.

## Implementation

The server runs locally over stdio. It exposes one inspection tool and a write tool per format, and loads each format engine on first use. Word uses python-docx, presentations use python-pptx, and spreadsheet creation uses XlsxWriter. Spreadsheet changes update specific OOXML parts using lxml. PDF objects and form fields use pypdf, with Pillow for image replacement. Runtime requests require no outbound network connection.

Select **Can read** to inspect or render existing files. **Can edit** also lets Office save new working files and revisions. Chat attachments stay read-only. Office returns the actual saved name, change summary and a small preview produced from the saved document. If rendering fails, the result reports the failure separately. To link the working file in the conversation, the agent calls the built-in `send_file_to_chat` tool with that name. The agent’s normal tool permissions apply. [Upstream licenses and notices](THIRD_PARTY.md)

## Verification

In a source checkout, run `uv sync --locked` and `uv run --locked pytest` from this directory. Build the local MCP bundle using `uv run --locked python build_mcpb.py`. The conversational acceptance protocol defines the ordinary prompts, required readers, reference files, access checks and quality criteria separately from unit tests. [Acceptance protocol](tests/acceptance/README.md)

### Native Word fields

For an edit, supply the exact attachment name as `source` and choose a new output `filename`. Inspect the file for paragraph indexes, bookmark names and citation tags. Indexes start at zero and follow changes made by earlier operations.

- `table_of_contents` uses Heading 1 through Heading 3 and includes cached clickable entries. Use `after` to position it.
- `bookmark` marks a paragraph by `index` and `tag`. A `cross_reference` appends a linked REF field to a paragraph using the tag and visible `text`.
- `register_source` adds a Word source with a tag, author display string, title and year. It stores a literal author and a miscellaneous source type. It does not look up or verify references.
- `citation` appends a CITATION field using a registered tag, paragraph index and display text. `bibliography` inserts a BIBLIOGRAPHY field with cached entries. Existing plain text references are left in place unless explicitly edited.

New fields are marked dirty. In desktop Word select the document and press F9 to refresh page numbers and citation formatting. The connector does not enable a document-wide automatic update of unrelated fields.
