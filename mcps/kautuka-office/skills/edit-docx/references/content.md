# Insert, format, remove or restyle

Use zero-based indices from inspection. For existing text, color sets the text colour and fill sets the background. Each example starts from the original file.

```json
{"source":"Market.docx","operations":[{"op":"bullet","text":"Bring cash","after_heading":"Market"},
  {"op":"format_paragraph","paragraph_text":"Open Monday","format":{"bold":true,"color":"204060"}}]}
```

```json
{"source":"Market.docx","operations":[{"op":"remove_paragraph","index":1}]}
```

```json
{"source":"Market.docx","operations":[{"op":"replace_all","old":"Monday","new":"Friday"}]}
```

```json
{"source":"Market.docx","theme":{"background":"103970","foreground":"FFFFFF","accent":"409EFF","font":"Aptos"},"operations":[{"op":"restyle"}]}
```

Append in column order. Remove a data row using its table row index.

```json
{"source":"Prices.docx","operations":[{"op":"append_row","table":0,"values":["Book","4"]},
  {"op":"remove_row","table":0,"index":1}]}
```
