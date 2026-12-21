# Word edit

Use replace_text for a unique match or replace_all for every match. Paragraph and table indexes start at zero and shift during sequential edits.

Use format_paragraph with index and format, or format_cell with table, row, column and format. To append a table row use append_row with table and values.

Example for write_docx

```json
{
  "source": "Market.docx",
  "filename": "Market.docx",
  "operations": [
    {
      "op": "replace_text",
      "old": "Monday",
      "new": "Tuesday"
    }
  ]
}
```
