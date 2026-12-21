---
name: create-xlsx
description: Create a new Excel workbook.
metadata:
  kautuka-tools: "create_xlsx render_document"
---

Use one sheet operation per worksheet. Headers start at A5, data at A6 and totals on row 3. Use {"formula":"=B6*C6"} for a formula. Strings stay text. Supported functions include SUM, COUNT, AVERAGE, MIN and MAX, for example =MIN(B6,Inputs!$C$6).

```json
{
  "filename":"Sales.xlsx",
  "operations":[
    {"op":"sheet","sheet":"Sales","headers":["Item","Units"],"rows":[["Pen",3]],
     "totals":["Units"],"chart":{"type":"column","category":"Item","series":["Units"]}}
  ]
}
```
