# Page structure, headers and images

Use section_break for a change of columns and page_break to start a new page. Images use an existing asset filename.

```json
{"filename":"Brief.docx","operations":[{"op":"header","text":"Market news"},
  {"op":"footer","text":"Field team"},
  {"op":"title","text":"Market"},
  {"op":"subtitle","text":"Spring"},
  {"op":"bullet","text":"Open weekdays"},
  {"op":"callout","text":"Free entry"},
  {"op":"image","asset":"Farm.png"},
  {"op":"page_break"},
  {"op":"heading","text":"Dates"},
  {"op":"section_break","start":"continuous","columns":2},
  {"op":"paragraph","text":"May"}]}
```
