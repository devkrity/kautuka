---
name: slides-edit
description: Find, inspect and edit PowerPoint presentations in Agent Files by filename, including files from earlier chats.
metadata:
  kautuka-tools: "inspect_presentation edit_presentation"
---

Use a known filename directly. For an uncertain name, find_presentations searches Agent Files and attachments by partial name. Use the exact returned path.

Slides are numbered from 1. Use the returned revision filename on follow-up edits.

`{"source":"Sales.pptx","clone_slide":2,"theme":"forest"}`
