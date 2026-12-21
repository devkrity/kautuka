# Tables and text formatting

Table, row, column and paragraph indices start at zero. A header occupies the first table row.

```json
{"filename":"Prices.docx","operations":[{"op":"paragraph","text":"Rates"},
  {"op":"format_paragraph","index":0,"format":{"bold":true}},
  {"op":"table","headers":["Item","Price"],"rows":[["Pen","2"],["Ink","3"]]},
  {"op":"format_cell","table":0,"row":1,"column":0,"format":{"bold":true}}]}
```
