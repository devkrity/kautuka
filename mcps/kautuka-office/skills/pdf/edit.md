# Edit PDF

```python
from pypdf import PdfReader, PdfWriter
from pypdf.annotations import Text
writer = PdfWriter(clone_from=PdfReader("Guide.pdf"))
note = Text(rect=(70, 700, 90, 720), text="Review")
writer.add_annotation(page_number=0, annotation=note)
writer.write("Edited.pdf")
```

Inspect the source before choosing the target. The example uses the sample file from create.md.

Read text with `pypdf.PdfReader(path)` or tables with pdfplumber. Use PdfWriter for page selection, merging, rotation or form updates. For a requested visible addition, generate an overlay with ReportLab in memory using the original page size, then merge it on the target page. Preserve the other pages. An overlay cannot securely redact underlying text. For forms and advanced cases consult FORMS.md or REFERENCE.md under this skill, using only available APIs.
