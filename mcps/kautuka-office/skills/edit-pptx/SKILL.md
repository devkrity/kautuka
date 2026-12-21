---
name: edit-pptx
description: Edit an existing PowerPoint presentation.
metadata:
  kautuka-tools: "inspect_document edit_pptx render_document"
---

Inspect the file with inspect_document. Call edit_pptx with the inspected source and a list of changes. The original is preserved.

Slides start at zero. Use the slide index and exact text from inspection. Use shape only to disambiguate matches.

```json
{"source":"Market.pptx","operations":[{"op":"replace_text","slide":1,"old":"Monday","new":"Tuesday"}]}
```
