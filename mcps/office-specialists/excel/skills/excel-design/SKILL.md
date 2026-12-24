---
name: excel-design
description: Style Excel ranges and create or replace charts.
metadata:
  kautuka-tools: "format_ranges set_sheet_layout create_chart delete_chart describe_sheet"
---

Send all the sheet’s styles together in one format_ranges call. New sheets print one page wide. Use `set_sheet_layout` with `"layout":{"print_setup":{"orientation":"landscape","fit_to_pages":{"wide":1,"tall":1}}}` for a wide, single-page dashboard. Size decision cells for the longest outcome and set `"wrap_text":true` for variable-length text.

`{"path":"Costs.xlsx","sheet":"Costs","formats":[{"range":"A1:C1","style":{"bold":true}},{"range":"B2:C6","style":{"number_format":"#,##0"}}]}`

Each change returns a new path. Use it for the next change or delivery.

Use a source range with column headings and labels in its first column.

`{"path":"Costs.xlsx","sheet":"Costs","chart_type":"bar","source":"A1:B6","at":"E2"}`
