# Append, reorder, merge and split

Omit the page number to append. For merge, asset is the second PDF. Reorder using one-based page numbers. Split returns multiple files.

```json
{"source":"Market.pdf","operations":[{"op":"page","title":"Closing","body":[{"heading":"Returns","text":"Bring your receipt."}]}]}
```

```json
{"source":"Market.pdf","operations":[{"op":"merge","asset":"Photo.pdf"}]}
```

```json
{"source":"Pair.pdf","operations":[{"op":"pages","order":[2,1]}]}
```

```json
{"source":"Pair.pdf","operations":[{"op":"split"}]}
```
