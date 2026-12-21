---
name: create-pdf
description: Create a new PDF document.
metadata:
  kautuka-tools: "create_pdf render_document"
---

# Create a new PDF document

Use create_pdf. Supply filename and ordered operations. Use the returned filename for the saved file. Review the preview before sharing.

Use one page per operation. Choose brief or poster. Use body for supporting text and asset for an image filename.

The default brief layout fits lists. Poster uses larger type. For custom placement supply frames instead of layout. Each frame takes part and box [left, top, width, height] in page percentages.

Example for create_pdf

```json
{
  "filename": "Market.pdf",
  "operations": [
    {
      "op": "page",
      "title": "Market",
      "body": [
        "Open Monday"
      ]
    }
  ]
}
```
