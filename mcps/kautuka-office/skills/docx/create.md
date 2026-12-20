# Create DOCX

```python
from docx import Document
doc = Document()
doc.add_heading("Summary", level=1)
doc.add_paragraph("First paragraph")
doc.save("Report.docx")
```

Use python-docx for headings, paragraphs and tables. Use styles for consistent font, colour and spacing. Use separate paragraphs and keep headings with their following paragraph.
