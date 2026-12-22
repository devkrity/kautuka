---
name: excel-create
description: Create an Excel workbook with sheets, data and formulas.
metadata:
  kautuka-tools: "create_workbook create_sheet write_range read_range"
---

Each write returns a new path. Use the latest path for the next step and delivery. Duplicate names get a revision number. Write rectangular blocks with write_range. Formulas start with =. Read results with read_range.

`{"path":"Costs.xlsx","sheet":"Costs","at":"A1","rows":[["Item","Amount"],["Print",120],["Total","=SUM(B2:B2)"]]}`
