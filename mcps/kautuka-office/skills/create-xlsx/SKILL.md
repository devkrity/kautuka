---
name: create-xlsx
description: Create a new Excel workbook.
metadata:
  kautuka-tools: "create_xlsx render_document"
---

Use one sheet operation per worksheet. Put only data in rows. List exact header names in totals to generate SUM formulas and in chart to plot the data.

```json
{"filename":"Sales.xlsx","operations":[
  {"op":"sheet","sheet":"Sales","headers":["Item","Units"],"rows":[["Pen",3]],
   "totals":["Units"],"chart":{"type":"column","category":"Item","series":["Units"]}}
]}
```

For custom formulas, headers begin at A5 and data at A6. A formula cell looks like {"formula":"=B6*C6"} or {"formula":"=MIN(B6,Inputs!$C$6)"}.
