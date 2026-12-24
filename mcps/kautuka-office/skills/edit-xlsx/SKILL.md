---
name: edit-xlsx
description: Load for each follow-up edit. Edit Excel cells, table records, formulas, rows or formatting.
metadata:
  kautuka-tools: "inspect_document edit_xlsx render_document"
---

Inspect the workbook first. Use edit_xlsx with the exact source. Use set_cell with an A1 address for a single value or update_record to find a row by key. Keep formulas when changing inputs. For existing cells use format_range with format.fill and format.color.

```json
{"source":"Sales.xlsx","operations":[{"op":"set_cell","sheet":"Sales","cell":"B6","value":4}]}
```

A successful write returns the saved filename. Use that name for the next revision or send_file_to_chat when sharing. The preview shows the saved result.

[Append, update and remove table rows](references/records.md)

[Format a range or restyle](references/layout.md)
