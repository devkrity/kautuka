---
name: edit-docx
description: Edit an existing Word document.
metadata:
  kautuka-tools: "inspect_document edit_docx render_document"
---

# Edit an existing Word document

Use edit_docx. Inspect the document with inspect_document first. Supply the exact source and ordered operations. Omit filename for automatic revision numbering. Use the returned filename for the saved file. Review the preview before sharing.

Use replace_text for a unique match or replace_all for every match. Paragraph and table indexes start at zero and shift during sequential edits.

Use format_paragraph with index and format, or format_cell with table, row, column and format. To append a table row use append_row with table and values.

Example for edit_docx

```json
{
  "source": "Market.docx",
  "operations": [
    {
      "op": "replace_text",
      "old": "Monday",
      "new": "Tuesday"
    }
  ]
}
```
