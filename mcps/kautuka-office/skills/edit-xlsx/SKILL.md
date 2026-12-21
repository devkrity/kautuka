---
name: edit-xlsx
description: Edit an existing Excel workbook.
metadata:
  kautuka-tools: "inspect_document edit_xlsx render_document"
---

# Edit an existing Excel workbook

Use edit_xlsx. Inspect the document with inspect_document first. Supply the exact source and ordered operations. Omit filename for automatic revision numbering. Use the returned filename for the saved file. Review the preview before sharing.

Use set_cell with the cell address from inspection. For table edits use sheet and table with append_rows or update_record.

For update_record specify sheet, table, key, equals, column and value. For append_rows provide sheet, table and rows. For format_range provide sheet, range and format.

Example for edit_xlsx

```json
{
  "source": "Sales.xlsx",
  "operations": [
    {
      "op": "set_cell",
      "sheet": "Sales",
      "cell": "B6",
      "value": 4
    }
  ]
}
```
