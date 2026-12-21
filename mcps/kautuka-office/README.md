# Kautuka Office

Office runs in one isolated MCP container. It publishes eight Skills over MCP and ten functions. No shell, model-generated code or in-session package installation is required.

| Function | What it does |
| --- | --- |
| inspect_document | Read a file's structure and editable locations. Use offset for long reports. |
| render_document | Preview selected pages, slides or workbook cells. |
| create_docx / edit_docx | Compose Word blocks, tables and fields or revise a document. |
| create_xlsx / edit_xlsx | Build worksheets with tables, formulas and charts or edit cells and records. |
| create_pptx / edit_pptx | Compose native slides and charts or update slides and text. |
| create_pdf / edit_pdf | Compose pages, replace supported text, fill forms, merge or split PDFs. |

Create functions take filename and ordered operations. Edit functions require source and operations. By default edits reuse the source name and create a numbered revision. An optional filename allows a different output name. Sharing the result is a separate agent action under the existing send_file_to_chat policy.

The advertised schema defines operation names and typed fields. Each action has a short SKILL.md with working examples. Topic guides under each skill's references/ directory are Markdown resources read on demand with read_skill_resource. The package test executes their JSON examples via MCP and checks operation coverage across creation and editing for each format.

For supported connector-generated presentations, one edit can restyle the deck and replace notes on selected slides. Supply theme alongside source unless enforced by policy. Structural changes require a separate edit using the returned revision. Excel sheet creation belongs to create_xlsx. Use edit_xlsx for existing worksheets.

See [the local model benchmarks](tests/acceptance/gemma.md) for write and delivery checks.

Inspection takes the same source and optional offset for all formats. The connector checks the full argument schema before execution. Tests exercise the examples over the packaged MCP transport. Keep implementation and examples together when changing an operation.

The connector returns file details and an approximate JPEG preview on successful writes when rendering succeeds. A preview error leaves the saved file available. Preview conversion uses OxiDocs for Office formats and PDFium for rasterization. Check complex layouts in the target application. The spreadsheet engine supports a subset of Excel formulas and the PDF engine requires individually identifiable editable runs.

See [installation](INSTALL.md) and [Fedora image checks](image/README.md).
