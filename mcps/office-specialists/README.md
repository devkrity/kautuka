# Office specialist previews

Three independently installable stdio containers use MCP skills. They consume the existing Agent Files mount. They need no shell permission, network at runtime, LibreOffice or shared image changes. Keep the combined Office connector available on other agents. Attaching overlapping authoring tools to the same agent makes comparisons ambiguous.

| Build argument | Package | Skills | Functions |
| --- | --- | --- | --- |
| word | paper-docx 0.2.1 | word-create, word-edit | 4 |
| excel | excel-mcp-server 2.5.8 | excel-create, excel-edit, excel-design | 15 |
| slides | paper-pptx 0.2.1 | slides-create, slides-edit | 4 |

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

## File discovery

Only find_documents, find_workbooks and find_presentations are visible before skill activation from their respective connectors. They search the mounted Agent Files root and attachments on demand. Each call returns up to 20 filenames with exact matches first, then the newest modification times. Use the returned path, especially when an upload and working file share a name. Lookup does not read document contents. Subfolders other than attachments are outside this lookup.

## Behaviour and limits

- Word uses Paper text spans and native revisions. Inspection accepts tracked changes only in the in-memory read view. Saving creates a new numbered file. The first table row is the heading. The Word table is static text.
- PowerPoint uses the built-in native title and content layouts with ocean, forest and plum palettes. Each input slide creates one slide, including the cover. A slide can contain bullets with a table or a single-series column chart. Cloning copies the chart and its embedded workbook. Recolouring applies connector styling, without rewriting the master theme of an imported presentation. Check visuals separately for complex decks.
- Excel runs the published MCP tools on a private staging copy. Every successful mutation returns a new path. Use this path for the next call. Separate data, layout and chart operations create separate revisions. Use revise_workbook for multiple cell changes in a single revision. Creation ignores overwrite and allocates the next available name. No Gateway snapshots are involved.
- Upstream Excel code calculates supported formulas. Check read_range for uncalculated cells. The connector invalidates imported series caches on standard worksheet charts so a consumer can rebuild the chart using its references. A viewer that only displays caches may show an incomplete chart. External workbook links, literal series and unsupported chart extensions are outside the cache check.
- Mount an imported workbook at /fixture/cache.xlsx to include the stale-cache regression in tests/excel.py. The test expects an Annual sheet with a chart over B2:B3 and a cached salary of 72000 in B2.
- No PDF or rendering service ships here. OfficeIMO was used separately to inspect sample output. It omitted a native chart in a rendered preview.
- The pinned SDK reports expected Office errors through ToolError. Unexpected failures retain the SDK's default handling.

See [acceptance results](ACCEPTANCE.md) for the actual live comparison and its limitations.
