---
name: word-edit
description: Find, inspect and edit Word documents in Agent Files by filename, including files from earlier chats.
metadata:
  kautuka-tools: "inspect_document edit_document"
---

Use a known filename directly. For an uncertain name, find_documents searches Agent Files and attachments by partial name. Use the exact returned path.

Inspect for exact text. Edits are tracked by default. Use the returned revision filename.

`{"source":"Plan.docx","changes":[{"find":"$20","replace":"$30"}]}`
