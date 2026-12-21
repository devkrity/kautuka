# Forms, images and colour

Use the exact field name for a fillable form. Image indices start at zero. Restyle a supported generated PDF in a separate call.

```json
{"source":"Entry.pdf","operations":[{"op":"form","field":"Volunteer","value":"Alex"}]}
```

```json
{"source":"Photo.pdf","operations":[{"op":"replace_image","page":1,"image":0,"asset":"Tree.png"}]}
```

```json
{"source":"Market.pdf","theme":{"background":"103970","foreground":"FFFFFF","accent":"409EFF","font":"Aptos"},"operations":[{"op":"restyle"}]}
```
