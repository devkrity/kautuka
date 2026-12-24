---
name: excel-edit
description: Find, inspect and edit Excel workbooks in Agent Files by filename, including files from earlier chats.
metadata:
  kautuka-tools: "revise_workbook describe_workbook describe_sheet read_range insert_rows_or_columns copy_range trace_formula"
---

Use a known filename directly. For an uncertain name, find_workbooks searches Agent Files and attachments by partial name. Use the exact returned path.

Use revise_workbook to edit cells together and return a new path. Use each returned path for the next step. Read the result with read_range. Report any uncalculated cells.

`{"path":"Costs.xlsx","changes":[{"sheet":"Costs","at":"B2","rows":[[140]]}]}`
