# Formulas and formatting

Use formulas for derived values. Check references and totals after saving. Use formats for columns and format_range for individual cells.

```json
{"filename":"Cost.xlsx","operations":[{"op":"sheet","sheet":"Cost","headers":["Item","Units","Price","Cost"],"rows":[["Pen",3,2,{"formula":"=B6*C6"}]],"formats":{"Price":"0.00"},"totals":["Cost"]},
  {"op":"format_range","sheet":"Cost","range":"D6","format":{"bold":true}}]}
```
