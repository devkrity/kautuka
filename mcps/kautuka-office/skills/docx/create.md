# Word create

Use heading, paragraph and bullet blocks in reading order. For a table supply headers and rows of cells. Use format for typography and colour.

A format can specify font, size, bold, italic, underline, align, color and fill. Use header or footer with text. Place theme beside filename.

Example for write_docx

```json
{
  "filename": "Market.docx",
  "operations": [
    {
      "op": "heading",
      "text": "Market"
    },
    {
      "op": "paragraph",
      "text": "Open Monday"
    }
  ]
}
```
