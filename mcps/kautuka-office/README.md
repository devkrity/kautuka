# Kautuka Office

Office runs in one isolated MCP container. It publishes four Skills over MCP (docx, xlsx, pptx, pdf) and six functions. No shell, model-generated code or in-session package installation is required.

| Function | What it does |
| --- | --- |
| inspect_document | Read a file's structure and editable locations. Use offset for long reports. |
| render_document | Preview selected pages, slides or workbook cells. |
| write_docx | Compose Word blocks, tables and fields or revise a document. |
| write_xlsx | Build worksheets with tables, formulas and charts or edit cells and records. |
| write_pptx | Compose native slides and charts or update slides and text. |
| write_pdf | Compose pages, replace supported text, fill forms, merge or split PDFs. |

Writers take filename and an ordered operations array. Supply source to edit a copy. Without source the writer creates a new document. Reusing a filename creates a numbered revision. Sharing the result is a separate agent action under the existing send_file_to_chat policy.

The advertised schema defines operation names and typed fields. Each skill links to short create and edit examples. The connector checks the full argument schema before execution. Tests exercise the examples over the packaged MCP transport. Keep implementation and examples together when changing an operation.

The connector returns file details and an approximate JPEG preview on successful writes when rendering succeeds. A preview error leaves the saved file available. Preview conversion uses OxiDocs for Office formats and PDFium for rasterization. Check complex layouts in the target application. The spreadsheet engine supports a subset of Excel formulas and the PDF engine requires individually identifiable editable runs.

See [installation](INSTALL.md) and [Fedora image checks](image/README.md).
