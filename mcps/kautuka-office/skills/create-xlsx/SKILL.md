---
name: create-xlsx
description: Create an Excel workbook with worksheets, formulas and charts.
metadata:
  kautuka-tools: "create_xlsx render_document"
---

Use create_xlsx with one sheet operation per worksheet. Put only data in rows. Use exact header names in totals for SUM formulas and in chart for the plotted columns. For custom formulas, headers begin at A5 and data at A6. A formula cell looks like {"formula":"=B6*C6"} or {"formula":"=MIN(B6,Inputs!$C$6)"}.

```json
{"filename":"Sales.xlsx","operations":[{"op":"sheet","sheet":"Sales","headers":["Item","Units"],"rows":[["Pen",3]],"totals":["Units"],"chart":{"type":"column","category":"Item","series":["Units"]}}]}
```

A successful write returns the saved filename. Use that name for delivery or further edits. The preview shows the saved result.

[Formulas and formatting](references/formulas.md)
