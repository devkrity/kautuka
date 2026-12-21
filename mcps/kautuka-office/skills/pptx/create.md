# PowerPoint create

Use one slide per operation. Choose cover, brief, image or chart. Use plain strings in body and put speaker notes in notes. A chart needs categories and series with name and values. Keep one idea per slide.

Place theme beside filename with accent, background, foreground and font. For custom placement supply frames instead of layout, with part and box [left, top, width, height] in slide percentages. Each series has one numeric value per category.

Example for write_pptx

```json
{
  "filename": "Market.pptx",
  "operations": [
    {
      "op": "slide",
      "layout": "cover",
      "title": "Market"
    },
    {
      "op": "slide",
      "title": "Opening",
      "body": [
        "Open Monday"
      ]
    }
  ]
}
```
