# Excel create

Use one sheet operation per worksheet. Headers start at A5, data at A6 and totals on row 3. For calculated values use {"formula":"=B6*C6"}. Strings stay text. Use arithmetic on two references or SUM, COUNT, AVERAGE, MIN or MAX on a column range. Example formula =MIN(B6,Inputs!$C$6).

Example for write_xlsx

```json
{
  "filename": "Sales.xlsx",
  "operations": [
    {
      "op": "sheet",
      "sheet": "Sales",
      "headers": [
        "Item",
        "Units"
      ],
      "rows": [
        [
          "Pen",
          3
        ]
      ],
      "totals": [
        "Units"
      ],
      "chart": {
        "category": "Item",
        "series": [
          "Units"
        ]
      }
    }
  ]
}
```
