# PDF edit

Pages start at one. Replace a unique text run with text that fits the space. Use merge with the second PDF as asset or pages with order to reorder pages.

Use replace_image with page, image index and asset. Use form with field and value. Use split as the final operation for individual page files.

Example for write_pdf

```json
{
  "source": "Market.pdf",
  "filename": "Market.pdf",
  "operations": [
    {
      "op": "replace_text",
      "page": 1,
      "old": "Monday",
      "new": "Friday"
    }
  ]
}
```
