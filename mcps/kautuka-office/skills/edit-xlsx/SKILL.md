---
name: edit-xlsx
description: Edit an existing Excel workbook.
metadata:
  kautuka-tools: "inspect_document edit_xlsx render_document"
---

Inspect the file with inspect_document. Call edit_xlsx with the inspected source and a list of changes. The original is preserved.

Use set_cell for a single value. For table records use update_record with sheet, table, key, equals, column and value.

```json
{"source":"Sales.xlsx","operations":[{"op":"set_cell","sheet":"Sales","cell":"B6","value":4}]}
```
