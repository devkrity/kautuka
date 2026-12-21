---
name: create-pptx
description: Create PowerPoint slides with create_pptx. Includes a native chart example with categories and series.
---

Use one slide operation per slide. Layouts include cover, brief, image and chart. Supply body as strings. For a chart, pair categories with one value per label in each series.

```json
{
  "filename": "Market.pptx",
  "operations": [
    {"op":"slide","layout":"cover","title":"Market"},
    {"op":"slide","title":"Opening","body":["Open Monday"]},
    {"op":"slide","layout":"chart","title":"Visitors","categories":["May","June"],
     "series":[{"name":"Visits","values":[80,95]}]}
  ]
}
```
