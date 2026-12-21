# PowerPoint edit

Slide indexes start at zero for edits. Use the inspected shape ID to narrow a replacement. Preview pages start at one.

Use update_chart with slide, shape, categories and series. For speaker notes use notes with slide and text. Use move_slide with slide and to, or remove_slide with slide.

Example for write_pptx

```json
{
  "source": "Market.pptx",
  "filename": "Market.pptx",
  "operations": [
    {
      "op": "replace_text",
      "slide": 1,
      "old": "Monday",
      "new": "Tuesday"
    }
  ]
}
```
