---
name: create-pptx
description: Create a new PowerPoint presentation with slides, charts or speaker notes.
metadata:
  kautuka-tools: "create_pptx render_document"
---

Use create_pptx with one slide per operation. Match the language to the audience. Vary the layout to suit the idea. Keep a single message on each slide and put narration in notes. For a native chart, put the category name in label and its number in value.

```json
{"filename":"Market.pptx","operations":[{"op":"slide","layout":"cover","title":"Market"},
  {"op":"slide","title":"Opening","body":["Open Monday"]},
  {"op":"slide","layout":"chart","title":"Visitors","points":[{"label":"May","value":80},{"label":"June","value":95}]}]}
```

A successful write returns the saved filename. Use that name for delivery or further edits. The preview shows the saved result.

[Themes, images and custom layouts](references/design.md)

[Compare several chart series](references/charts.md)
