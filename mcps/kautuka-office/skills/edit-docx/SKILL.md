---
name: edit-docx
description: Revise Word text, formatting, tables and citations.
metadata:
  kautuka-tools: "inspect_document edit_docx render_document"
---

Inspect first. Use edit_docx with source and ordered operations. Match exact text with replace_text or replace_all. A unique paragraph_text can select a paragraph. Use after_heading to insert beneath a heading.

```json
{"source":"Market.docx","operations":[{"op":"replace_text","old":"Monday","new":"Tuesday"}]}
```

A successful write returns the saved filename. Use that name for delivery or further edits. The preview shows the saved result.

[Insert, format, remove or restyle](references/content.md)
