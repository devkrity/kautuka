---
name: edit-pptx
description: Edit an existing PowerPoint presentation.
metadata:
  kautuka-tools: "inspect_document edit_pptx render_document"
---

# Edit an existing PowerPoint presentation

Use edit_pptx. Inspect the document with inspect_document first. Supply the exact source and ordered operations. Omit filename for automatic revision numbering. Use the returned filename for the saved file. Review the preview before sharing.

Slide indexes start at zero for edits. Use the inspected shape ID to narrow a replacement. Preview pages start at one.

Use update_chart with slide, shape, categories and series. For speaker notes use notes with slide and text. Use move_slide with slide and to, or remove_slide with slide.

Example for edit_pptx

```json
{
  "source": "Market.pptx",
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
