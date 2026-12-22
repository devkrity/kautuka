---
name: edit-pdf
description: Load for each follow-up edit. Edit PDF text, images, forms and pages or merge and split PDFs.
metadata:
  kautuka-tools: "inspect_document edit_pdf render_document"
---

Inspect first. Use edit_pdf with source and operations. Pages start at 1. Append sections as heading and text pairs in a new page body. For generated section headings use restyle with theme.accent. Body text uses foreground. Match a unique phrase within one text object. Replacement text must fit the original width. A unique page_text can replace a page number.

```json
{"source":"Market.pdf","operations":[{"op":"replace_text","page":1,"old":"Open Monday","new":"Open Friday"}]}
```

A successful write returns the saved filename. Use that name for the next revision or send_file_to_chat when sharing. The preview shows the saved result.

[Append, reorder, merge and split](references/pages.md)

[Forms, images and colour](references/content.md)
