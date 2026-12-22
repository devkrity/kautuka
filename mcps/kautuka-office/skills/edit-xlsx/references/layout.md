# Format a range or restyle

Each example starts from Sales.xlsx. In format_range, fill is the cell background and color is the text.

```json
{"source":"Sales.xlsx","operations":[{"op":"format_range","sheet":"Sales","range":"B6","format":{"fill":"204060","color":"FFFFFF"}}]}
```

```json
{"source":"Sales.xlsx","theme":{"background":"103970","foreground":"FFFFFF","accent":"409EFF","font":"Aptos"},"operations":[{"op":"restyle"}]}
```
