---
name: edit-docx
description: Edit an existing Word document.
metadata:
  kautuka-tools: "inspect_document edit_docx render_document"
---

Inspect the file with inspect_document. Call edit_docx with the inspected source and a list of changes. The original is preserved.

Use exact text for replacements. Use paragraph_text for a unique paragraph or after_heading to insert content.

```json
{"source":"Market.docx","operations":[{"op":"replace_text","old":"Monday","new":"Tuesday"}]}
```
