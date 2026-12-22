---
name: edit-docx
description: Load for each follow-up edit. Revise Word text, formatting, tables and citations.
metadata:
  kautuka-tools: "inspect_document edit_docx render_document"
---

Inspect first. Use edit_docx with source and ordered operations. Match exact text with replace_text or replace_all. A unique paragraph_text can select a paragraph. heading inserts a new heading. To style existing text use format_paragraph with paragraph_text or index.

```json
{"source":"Market.docx","operations":[{"op":"replace_text","old":"Monday","new":"Tuesday"}]}
```

A successful write returns the saved filename. Use that name for the next revision or send_file_to_chat when sharing. The preview shows the saved result.

[Insert, format, remove or restyle](references/content.md)
