# Office specialist previews

Three independently installable stdio containers use MCP skills. They consume the existing Agent Files mount. They need no shell permission, network at runtime, LibreOffice or shared image changes. Keep the combined Office connector available on other agents. Attaching overlapping authoring tools to the same agent makes comparisons ambiguous.

| Build argument | Package | Skills | Functions |
| --- | --- | --- | --- |
| word | paper-docx 0.2.1 | word-create, word-edit | 4 |
| excel | excel-mcp-server 2.5.8 | excel-create, excel-edit, excel-design | 15 |
| slides | paper-pptx 0.2.1 | slides-create, slides-edit | 6 |

## Build and check

Run from this directory on Fedora with the pinned Kautuka base available locally. The parent build context supplies the existing Office attachment reader and revision publisher. Use a new tag for each build. A running connector can still need its old image digest when a container starts again.

```sh
set -eu
for format in word excel slides
do
  image="localhost/ka-$format:$(date +%s)"
  podman build --pull=never -f Containerfile --build-arg FORMAT="$format" -t "$image" ..
  podman run --rm -i --network none --read-only --tmpfs /workspace:rw,mode=1777 \
    "$image" .venv/bin/python - < "tests/$format.py"
  podman run --rm -i --network none --read-only --tmpfs /workspace:rw,mode=1777 \
    "$image" .venv/bin/python - < tests/lookup.py
  podman run --rm -i --network none --read-only "$image" .venv/bin/python - < tests/access.py
  podman image inspect "$image" --format '{{.RepoDigests}}'
done
```

The Excel test can also take the ten-employee Australian payroll regression fixture mounted read-only at `/fixture/payroll.xlsx`. The expected values refer only to that synthetic workbook. The fixture is external to this repository.

Register each local digest as a container connector. Set the command to `/opt/office/.venv/bin/python` and the single argument to `/opt/office/server.py`. Test connection and compare the tool counts above. Attach the connectors to a test agent with Can edit. Read access permits inspection only. No access leaves the files unavailable. File sharing uses the existing send_file_to_chat function.

## PowerPoint editing and layout

The slides specialist uses the existing paper-pptx engine. With `layout: auto` a short first slide becomes a cover, a single short takeaway becomes a statement and short lists can sit beside a heading. Authors can request `standard`, `split`, `steps`, `cover` or `statement`. Numbered steps use editable table cells. Existing plain title-and-body slides accept `reflow` between standard and split. A slide containing extra shapes is refused for reflow so the connector does not reposition text over existing artwork.

For free composition use `elements` in drawing order. The model chooses the layout, imagery, type and colours. The title names the slide and visible copy belongs in text elements. Each box uses left, top, width and height as percentages. Pictures can fill by cropping or fit inside the box. Native shapes, tables, charts and notes remain editable. Use `presentation_style` to read a supplied deck’s explicit colours, fonts and first master theme. The model can reuse those values without importing slides, masters or hidden content. Inspect with `geometry=true` and use `moves` to adjust individual shapes. Inspection includes speaker notes. Use `notes` on edits to update them explicitly when slide facts change.

Simple layouts accept one visual per slide. `image` accepts a PNG or JPEG filename through the existing attachment and Agent Files reader, with the same path restrictions and a shared per-call read budget. Pictures are embedded at their original aspect ratio. No URL fetch or runtime PowerPoint installation is required. Charts support `column`, `bar` and `line` via `chart_type`. One-sided bar and column scales include zero. Inspection reports the recognised deck palette, text, native chart types and picture and table counts.

Creation and editing also return a JPEG overview of up to six slides. Use `preview_presentation` to see a specific page or selection. Only the slides image installs pptx-glimpse and DejaVu fonts via the npm lockfile. For local tests run `npm ci --ignore-scripts` in slides. Rendering uses a temporary folder and a 15 second timeout. A failed preview is reported separately from a successful save. Fonts and charts may differ in PowerPoint. Image delivery depends on the model and client. Kautuka can enable image input for a vision-capable Ollama model via its existing `imageInput` setting. A tool receipt listing preview pages alone cannot prove the model saw them. Verify in a fresh conversation by asking for an unseen slide’s heading and layout using only the editing skill and preview tool.

Word creation accepts `compact=true` for shorter margins and tighter paragraph spacing on briefs. Pagination still depends on the content, fonts and rendering application.

Excel applies up to 100 range styles on one sheet with `format_ranges` in a single revision. New sheets print one page wide with unrestricted height. Existing sheets retain their print settings unless changed via `set_sheet_layout`.

PowerPoint edits can update single-series category charts with `charts` alongside text and notes in one revision. Each entry selects a slide and a 1-based chart number (default 1) and supplies ordered label/value points. Paper updates the chart and its embedded workbook. The model remains responsible for matching the headline and notes to the data.

Native slide charts use a white chart area and dark labels for contrast on coloured slides. A single chart, table or image payload can identify the element kind on its own.

The slides connector uses ordered chart points (`label`, `value`) and a single `changes` array for text replacements. Each replacement targets a unique substring in one paragraph returned by `inspect_presentation`. The connector applies changes in order and publishes one revision only after every edit succeeds. A failed match identifies the change and slide for the model.

Appended slides inherit recognised heading or cover colours from the existing deck. Unrecognised palettes use the presentation master. An explicit theme restyles slides with title placeholders and leaves custom canvases alone. The connector sets all four bounds for each new placeholder because changing width alone can override inherited PowerPoint geometry with zero height. Tests should check rendered output as well as the saved text and colours.

## File discovery

Only find_documents, find_workbooks and find_presentations are visible before skill activation from their respective connectors. They search the mounted Agent Files root and attachments on demand. Each call returns up to 20 filenames with exact matches first, then the newest modification times. Use the returned path, especially when an upload and working file share a name. Lookup does not read document contents. Subfolders other than attachments are outside this lookup.

## Behaviour and limits

- Word uses Paper text spans and native revisions. Inspection accepts tracked changes only in the in-memory read view. Saving creates a new numbered file. The first table row is the heading. The Word table is static text.
- PowerPoint cloning copies the chart and its embedded workbook. Recolouring leaves the master theme intact.
- Excel runs the published MCP tools on a private staging copy. Every successful mutation returns a new path. Use this path for the next call. Separate data, layout and chart operations create separate revisions. Use revise_workbook for multiple cell changes in a single revision. Creation ignores overwrite and allocates the next available name. No Gateway snapshots are involved.
- Upstream Excel code calculates supported formulas. Check read_range for uncalculated cells. The connector invalidates imported series caches on standard worksheet charts so a consumer can rebuild the chart using its references. A viewer that only displays caches may show an incomplete chart. External workbook links, literal series and unsupported chart extensions are outside the cache check.
- Mount an imported workbook at /fixture/cache.xlsx to include the stale-cache regression in tests/excel.py. The test expects an Annual sheet with a chart over B2:B3 and a cached salary of 72000 in B2.
- PDF is outside this connector. OfficeIMO was used separately to inspect sample output. It omitted a native chart in a rendered preview.
- The pinned SDK reports expected Office errors through ToolError. Unexpected failures retain the SDK's default handling.

See [acceptance results](ACCEPTANCE.md) for the actual live comparison and its limitations.
