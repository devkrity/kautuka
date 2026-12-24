---
name: create-pdf
description: Create a new PDF handout, report or poster.
metadata:
  kautuka-tools: "create_pdf render_document"
---

Use create_pdf with one page operation per page in reading order. Each page needs a title. Use plain strings for paragraphs or heading and text pairs for sections. Section headings use the accent colour.

```json
{"filename":"Market.pdf","operations":[{"op":"page","title":"Market","body":[{"heading":"Hours","text":"Open Monday"}]}]}
```

A successful write returns the saved filename. Use that name for delivery or further edits. The preview shows the saved result.

[Image and text layout](references/layout.md)
