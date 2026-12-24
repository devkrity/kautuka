# Forms, images and colour

Use the exact field name for a fillable form. Image indices start at zero. Restyle a generated PDF in a separate call. Accent changes section headings and decorative rules. Older PDFs may use foreground for both headings and body text.

```json
{"source":"Entry.pdf","operations":[{"op":"form","field":"Volunteer","value":"Alex"}]}
```

```json
{"source":"Photo.pdf","operations":[{"op":"replace_image","page":1,"image":0,"asset":"Tree.png"}]}
```

```json
{"source":"Market.pdf","theme":{"accent":"204060"},"operations":[{"op":"restyle"}]}
```
