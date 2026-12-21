---
name: create-docx
description: Create a new Word document.
metadata:
  kautuka-tools: "create_docx render_document"
---

# Create a new Word document

Use create_docx. Supply filename and ordered operations. Use the returned filename for the saved file. Review the preview before sharing.

Use heading, paragraph and bullet blocks in reading order. For a table supply headers and rows of cells. Use format for typography and colour.

A format can specify font, size, bold, italic, underline, align, color and fill. Use header or footer with text. Place theme beside filename.

Example for create_docx

```json
{
  "filename": "Market.docx",
  "operations": [
    {
      "op": "heading",
      "text": "Market"
    },
    {
      "op": "paragraph",
      "text": "Open Monday"
    }
  ]
}
```
