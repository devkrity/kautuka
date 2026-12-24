---
name: slides-edit
description: Find, preview, inspect and edit PowerPoint presentations in Agent Files by filename, including files from earlier chats.
metadata:
  kautuka-tools: "inspect_presentation edit_presentation preview_presentation presentation_style"
---

Use a known filename directly. For an uncertain name, find_presentations searches Agent Files and attachments by partial name. Use the exact returned path.

Slides are numbered from 1. To change a plain title-and-body layout without rewriting its content, use `reflow` with `standard` (title above) or `split` (title on left). Use `add_slide` for new content including steps, images or charts.

`{"source":"Sales.pptx","reflow":[{"slide":2,"layout":"split"}]}`

For a data correction, keep the original deck. Replace the ordered points of an existing single-series chart (chart numbers start at 1 on each slide). Check that the headline, totals and notes still describe the new trend. Send charts, changes and notes in the same edit.

`{"source":"Sales.pptx","charts":[{"slide":2,"points":[{"label":"Jan","value":80},{"label":"Feb","value":60}]}],"changes":[{"slide":2,"find":"Orders rose","replace":"Orders fell"}]}`

Check speaker notes when correcting facts. Replace a slide’s notes with `"notes":[{"slide":2,"text":"New speaker notes"}]`.

Use the returned revision filename on follow-up edits. Appended slides inherit the deck palette. For text edits, send all changes in one call. Each find matches unique text within one inspected block.

`{"source":"Sales.pptx","changes":[{"slide":1,"find":"Sales","replace":"Q1 sales"},{"slide":2,"find":"Orders","replace":"New orders"}]}`

`{"source":"Sales.pptx","clone_slide":2,"theme":"forest"}`

Use preview_presentation for specific slide numbers. To adjust spacing, inspect with geometry=true, then send moves using 1-based shape numbers and [left,top,width,height] in percent. Resized photos crop to fill. Moves can set text color and size, and fill for shapes or charts. Theme presets affect title layouts only. Custom slides keep their own colours.

`{"source":"Sales.pptx","moves":[{"slide":2,"shape":1,"box":[6,8,88,20]}]}`
