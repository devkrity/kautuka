---
name: create-pdf
description: Create a new PDF document.
metadata:
  kautuka-tools: "create_pdf render_document"
---

Each page has a title and optional lines of body text. Pages appear in the order supplied.

```json
{"filename":"Market.pdf","operations":[{"op":"page","title":"Market","body":["Open Monday"]}]}
```
