---
name: word-create
description: Write a new Word document, memo or report.
metadata:
  kautuka-tools: "create_document"
---

For a one-page brief set `compact: true`, lead with the decision and avoid repeating table data in prose. The title is added automatically. Supply the remaining blocks in reading order. The first table row is the header.

`{"filename":"Plan.docx","title":"Plan","blocks":[{"text":"Budget","style":"Heading 1"},{"text":"Approved for printing.","bold":true},{"rows":[["Item","Cost"],["Print","$20"]]}]}`
