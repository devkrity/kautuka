---
name: edit-pptx
description: Revise a PowerPoint deck, change its theme, update charts or add speaker notes.
metadata:
  kautuka-tools: "inspect_document edit_pptx render_document"
---

Inspect the presentation first. Use edit_pptx with the exact source. Slide indices start at zero. A unique slide_text can replace a slide index. Preview pages start at one.

For a deck made here, put theme beside source. Restyle once, alone or with notes. Each notes operation replaces one slide's speaker notes. Omit theme when an administrator enforces it.

```json
{"source":"Market.pptx","operations":[{"op":"replace_text","slide":1,"old":"Monday","new":"Tuesday"}]}
```

Change colours and speaker notes in one revision.

```json
{"source":"Market.pptx","theme":{"background":"103970","foreground":"FFFFFF","accent":"409EFF","font":"Aptos"},"operations":[{"op":"restyle"},
  {"op":"notes","slide":0,"text":"Ask about local markets."}]}
```

A successful write returns the saved filename. Use that name for delivery or further edits. The preview shows the saved result.

[Insert, move or remove slides](references/slides.md)

[Update a native chart](references/charts.md)
