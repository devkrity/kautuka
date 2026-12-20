# Check DOCX

```python
from docx import Document
doc = Document("Edited.docx")
print([p.text for p in doc.paragraphs], len(doc.tables))
```

Check headings, paragraph text, table cells and any requested changes in the saved document.
