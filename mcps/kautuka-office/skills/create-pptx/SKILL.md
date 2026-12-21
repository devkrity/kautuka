---
name: create-pptx
description: Create a new PowerPoint presentation.
metadata:
  kautuka-tools: "create_pptx render_document"
---

One slide per operation, in presentation order. Use points for an editable chart with one series. For multiple series, use categories and series instead.

```json
{"filename":"Market.pptx","operations":[
  {"op":"slide","layout":"cover","title":"Market"},
  {"op":"slide","title":"Opening","body":["Open Monday"]},
  {"op":"slide","layout":"chart","title":"Visitors","points":[{"label":"May","value":80},{"label":"June","value":95}]}
]}
```
