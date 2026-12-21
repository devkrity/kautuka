---
name: edit-pdf
description: Edit an existing PDF document.
metadata:
  kautuka-tools: "inspect_document edit_pdf render_document"
---

# Edit an existing PDF document

Use edit_pdf. Inspect the document with inspect_document first. Supply the exact source and ordered operations. Omit filename for automatic revision numbering. Use the returned filename for the saved file. Review the preview before sharing.

Pages start at one. Replace a unique text run with text that fits the space. Use merge with the second PDF as asset or pages with order to reorder pages.

Use replace_image with page, image index and asset. Use form with field and value. Use split as the final operation for individual page files.

Example for edit_pdf

```json
{
  "source": "Market.pdf",
  "operations": [
    {
      "op": "replace_text",
      "page": 1,
      "old": "Monday",
      "new": "Friday"
    }
  ]
}
```
