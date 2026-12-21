---
name: edit-pdf
description: Edit an existing PDF document.
metadata:
  kautuka-tools: "inspect_document edit_pdf render_document"
---

Inspect the PDF first. Use the exact source filename once for the entire revision. Page numbers start at 1. Match the complete, unique phrase in old and supply its replacement in new. The new text must fit the original width.

```json
{"source":"Market.pdf","operations":[{"op":"replace_text","page":1,"old":"Open Monday","new":"Open Friday"}]}
```
