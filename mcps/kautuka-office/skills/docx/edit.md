# Edit DOCX

```python
from docx import Document
doc = Document("Report.docx")
paragraph = doc.paragraphs[1]
paragraph.runs[0].text = "Updated paragraph"
doc.save("Edited.docx")
```

Inspect the source before choosing the target. The example uses the sample file from create.md.

Python has `zipfile`, `lxml` and `defusedxml`. For ordinary edits use python-docx (from docx import Document). Change the target run text to preserve formatting. For more complex edits use XML. Read `word/document.xml` from the ZIP. Use a safe XML parser with external entities and network access disabled. The Word namespace is `http://schemas.openxmlformats.org/wordprocessingml/2006/main`. Locate the requested paragraph or table cell before changing its w:t nodes. Word can split a phrase across several runs. Preserve styles, fields, relationships, comments and all other parts. Copy unchanged entries to a new ZIP with their original names. Check the resulting XML, intended text and archive integrity.


**Tracked changes:** when redlining, validate with `--author "<the name you redlined under>"` (needs `--original`) — it reports any text you changed without a `<w:ins>`/`<w:del>` around it, which is easy to do by accident and invisible in the accepted view. Wrap runs in `<w:ins>`/`<w:del>` with `w:id`, `w:author`, `w:date` attributes. Inside `<w:del>`, the text element is `<w:delText>`, not `<w:t>`. A deleted paragraph mark (`<w:pPr><w:rPr><w:del w:id=".." w:author=".." w:date=".."/></w:rPr></w:pPr>`) means "merge this paragraph into the next" — so deleting a paragraph outright is that plus a `<w:del>` around every run. The `<w:del/>` must come before the rPr's other children; their order is schema-enforced.

Use `os.environ['SKILLS_DIR'] + '/docx/scripts'` for bundled scripts including merge_runs.py and office/validate.py. For a layout check when soffice is present, convert a copy with headless LibreOffice to PDF in a temporary directory and rasterize with pdf2image.
