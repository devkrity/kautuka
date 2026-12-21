# Format a range or restyle

Each example starts from Sales.xlsx.

```json
{"source":"Sales.xlsx","operations":[{"op":"format_range","sheet":"Sales","range":"B6","format":{"bold":true}}]}
```

```json
{"source":"Sales.xlsx","theme":{"background":"103970","foreground":"FFFFFF","accent":"409EFF","font":"Aptos"},"operations":[{"op":"restyle"}]}
```
