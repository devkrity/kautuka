---
name: create-docx
description: Create a Word document, report, memo or letter.
metadata:
  kautuka-tools: "create_docx render_document"
---

Use create_docx with ordered blocks. Choose heading for sections, paragraph for prose and bullet for a list. Use table for rows and cells. Put theme beside filename and format on the block.

```json
{"filename":"Market.docx","operations":[{"op":"heading","text":"Market"},
  {"op":"paragraph","text":"Open Monday"}]}
```

A successful write returns the saved filename. Use that name for delivery or further edits. The preview shows the saved result.

[Page structure, headers and images](references/structure.md)

[Tables and text formatting](references/tables.md)

[Contents, bookmarks and citations](references/fields.md)
