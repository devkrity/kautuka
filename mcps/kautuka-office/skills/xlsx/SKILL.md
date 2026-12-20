---
name: xlsx
description: "Create, inspect and edit Excel workbooks (.xlsx), cells, formulas, charts and tables."
license: Complete terms in LICENSE.txt
---

# XLSX in Kautuka Office

Adapted from Anthropic's document skill for Kautuka's container.

Use `office_run_code` with complete code. The working directory is Agent Files. Chat uploads are under `attachments/` and read-only. Use the supplied relative path. Save a new file for edits and keep the source intact. Work with the included libraries. Skip package installation, network downloads and shell setup.

Use Python with openpyxl for formatted workbooks and edits. Use pandas for tabular analysis. Load existing files with `load_workbook(path, data_only=False)` to retain formulas. For macro-enabled files preserve VBA. Save under the appropriate extension.

## Requirements for every output

- **Professional font** (Arial, Times New Roman) throughout, unless the user says otherwise.
- **Use formulas, never hardcoded results.** Write `sheet['B10'] = '=SUM(B2:B9)'`, not the Python-computed total. The sheet must recalculate when its inputs change.
- **Follow the user's spec literally.** Exact tab names, exact column headers, and the formula they spelled out. A redesign that computes something else fails, however elegant.
- **Document every assumption and hardcoded number** where the reader will see it — a cell comment, or an adjacent cell at a table's end. Cite a real source when one exists (`Source: Company 10-K, FY2024, Page 45, Revenue Note, [SEC EDGAR URL]`); when the number came from the user, say so plainly.
- **A workbook *you create* for someone to fill in** needs a short legend naming which cells to edit, and one example row of realistic values showing the expected format. Never add such a row to a file you were asked to edit.
- **Editing an existing file: match its conventions exactly.** They override every guideline here. Find its designated input cells first — a distinct font color, fill, or shading marks them — write only there, and leave every existing formula untouched.

## Verify formulas

Use numbers for numeric inputs. Keep formulas live and set recalculation on open. Reopen the saved file with data_only=False. Check sheet names, cell types, formulas and affected references. Independently check expected values with Python where practical. openpyxl stores formulas but cannot calculate them. To check computed values when soffice is available, convert a temporary copy to xlsx in a separate temporary output directory using headless LibreOffice. Read that copy with data_only=True. Keep the original formula workbook. Report any unverified calculation.

## openpyxl gotchas

- **Reading a model takes two loads.** `data_only=True` yields cached values with the formulas gone; the default yields formula strings with no values. One pass cannot give you both.
- **`data_only=True` is destructive if you save.** That workbook has no formulas left, so saving replaces every one with a literal — permanently.
- **`data_only=True` on a file openpyxl just wrote returns `None` everywhere** — check the formula expression instead. (A formula whose result is `""` also reads back as `None`.)
- **Merged cells: write the top-left anchor only.** Every other cell in the range is a `MergedCell` whose `.value` is read-only.
- **`.xlsm` loses its macros unless you pass `keep_vba=True`** to `load_workbook`.
- **A sheet name containing a space must be quoted** in a cross-sheet reference: `='Assumptions Inputs'!$B$5`. Unquoted, it evaluates to `#VALUE!`.
- **Saving an upload drops its text boxes, shapes and slicers.** First search `xl/drawings/` for `<xdr:sp ` (with the space) and look for an `xl/slicers/` part; if found, tell the user or edit the sheet XML directly.
- **Nothing mends a malformed workbook**: an unclosed quote in a number format (`'0.00 "USD'`), a defined name starting with `=`, or duplicate or empty table headers are saved as written, and Excel may offer to repair the file.
- **Partly bold or italic cell text is flattened** unless `load_workbook(rich_text=True)`; such a `.value` is then a `CellRichText`, not a `str`.
- **Every new formula needs its own `number_format`** (date, %, currency): nothing infers it, so a date shows as `45337` and 30% as `0.3`.

## Finish

Verify the saved file in the same call where practical. Print its exact relative filename and a short check result. Wait for a successful result before sharing. Never send in parallel with saving. Once verified, use `send_file_to_chat` if available for delivery and finish. A saved working file is not an incoming attachment. Do not search the chat attachment list for it. Report any failed checks accurately.
