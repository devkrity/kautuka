---
name: docx
description: "Create, inspect and edit Word documents (.docx), including paragraphs, styles, tables and comments."
license: Complete terms in LICENSE.txt
---

# DOCX in Kautuka Office

Adapted from Anthropic's document skill for Kautuka's container.

Use `office_run_code` with complete code. The working directory is Agent Files. Chat uploads are under `attachments/` and read-only. Use the supplied relative path. Save a new file for edits and keep the source intact. Work with the included libraries. Skip package installation, network downloads and shell setup.

## Create

Use Python with python-docx. A short example with a table:

```python
from docx import Document
doc = Document()
doc.add_heading("Title", level=0)
doc.add_heading("Section", level=1)
doc.add_paragraph("Body")
table = doc.add_table(rows=1, cols=2)
table.style = "Table Grid"
table.cell(0, 0).text = "Item"
table.cell(0, 1).text = "Details"
cells = table.add_row().cells
cells[0].text = "Example"
cells[1].text = "Description"
path = "Report.docx"
doc.save(path)
print(path, len(Document(path).tables))
```

Use built-in headings for the table of contents and real List Bullet or List Number styles. Set paper size and margins on the section. Keep column widths within the usable page width. Use styles for consistent font, colour and spacing. Use separate paragraphs and keep headings with their following paragraph.

## Read and edit

Python has `zipfile`, `lxml` and `defusedxml`. For ordinary edits use python-docx (from docx import Document). Change the target run text to preserve formatting. For more complex edits use XML. Read `word/document.xml` from the ZIP. Use a safe XML parser with external entities and network access disabled. The Word namespace is `http://schemas.openxmlformats.org/wordprocessingml/2006/main`. Locate the requested paragraph or table cell before changing its w:t nodes. Word can split a phrase across several runs. Preserve styles, fields, relationships, comments and all other parts. Copy unchanged entries to a new ZIP with their original names. Check the resulting XML, intended text and archive integrity.


**Tracked changes:** when redlining, validate with `--author "<the name you redlined under>"` (needs `--original`) — it reports any text you changed without a `<w:ins>`/`<w:del>` around it, which is easy to do by accident and invisible in the accepted view. Wrap runs in `<w:ins>`/`<w:del>` with `w:id`, `w:author`, `w:date` attributes. Inside `<w:del>`, the text element is `<w:delText>`, not `<w:t>`. A deleted paragraph mark (`<w:pPr><w:rPr><w:del w:id=".." w:author=".." w:date=".."/></w:rPr></w:pPr>`) means "merge this paragraph into the next" — so deleting a paragraph outright is that plus a `<w:del>` around every run. The `<w:del/>` must come before the rPr's other children; their order is schema-enforced.

Use `os.environ['SKILLS_DIR'] + '/docx/scripts'` for bundled scripts including merge_runs.py and office/validate.py. For a layout check when soffice is present, convert a copy with headless LibreOffice to PDF in a temporary directory and rasterize with pdf2image.

## Finish

Verify the saved file in the same call where practical. Print its exact relative filename and a short check result. Wait for a successful result before sharing. Never send in parallel with saving. Once verified, use `send_file_to_chat` if available for delivery and finish. A saved working file is not an incoming attachment. Do not search the chat attachment list for it. Report any failed checks accurately.
