# PDF create

Use one page per operation. Choose brief or poster. Use body for supporting text and asset for an image filename.

The default brief layout fits lists. Poster uses larger type. For custom placement supply frames instead of layout. Each frame takes part and box [left, top, width, height] in page percentages.

Example for write_pdf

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
