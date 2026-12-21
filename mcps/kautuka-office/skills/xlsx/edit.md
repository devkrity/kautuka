# Excel edit

Use set_cell with the cell address from inspection. For table edits use sheet and table with append_rows or update_record.

For update_record specify sheet, table, key, equals, column and value. For append_rows provide sheet, table and rows. For format_range provide sheet, range and format.

Example for write_xlsx

```json
{
  "source": "Sales.xlsx",
  "filename": "Sales.xlsx",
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
