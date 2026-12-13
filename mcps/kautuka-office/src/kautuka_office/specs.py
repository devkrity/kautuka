"""Short model-facing instructions. Typed operations supply the full field vocabulary."""

DOCX = """Build a Word document from ordered text blocks and tables. Table rows include the header first, or supply headers separately with data rows. Give headings text (or title); append_row needs table and values. Use callout for key supplied logistics. Inspect before editing. replace_text needs one match; replace_all changes all plain matches, including headers/footers. Indexes start at 0."""

XLSX = """Create an Excel workbook in one call, one sheet operation per worksheet. Example: {"filename":"Sales.xlsx","operations":[{"op":"sheet","sheet":"Sales","headers":["Item","Units"],"rows":[["Pen",3]],"totals":["Units"],"chart":{"category":"Item","series":["Units"]}}]}. For edits inspect first. Submit all requested changes in one operations list, with source beside filename. Repeat sheet and table on each record operation. remove_record uses key and equals; append_rows takes rows such as [["Pencil",4]]. update_record also takes column and value. Totals and charts update automatically when records change. remove_rows takes a one-based index and count."""

PPTX = """Create an editable PowerPoint with one slide operation per slide. Use only supplied facts in slides and notes. Use body with plain strings for slide text. For a chart supply categories and series; each series has a name and one numeric value per category. Put speaker notes in notes on each requested slide. Chart example: {"op":"slide","title":"Units","layout":"chart","categories":["Q1","Q2"],"series":[{"name":"Units","values":[2,3]}],"notes":"Introduce the chart."}. For edits inspect first. Slide indexes start at 0; shape is the inspected shape ID for update_chart or replace_text."""

PDF = """Append PDF pages with title and body, or set page to a one-based insertion position. For a flyer use poster layout, with separate body entries for logistics and supplies. Avoid repeating the page title or printing escape sequences as line breaks. Inspect attached PDFs before editing. replace_text needs a unique run; replace_image uses a zero-based image index. Pages start at 1. Use pages with order to reorder or extract, merge with an attached PDF, or split last to return each page separately. For forms use field and value from inspection."""

FRAMES = """ For custom placement use frames in place of layout. Draw shapes first, then place each content part once. Put the image asset filename on the operation."""
PPTX += FRAMES
PDF += FRAMES
