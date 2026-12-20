---
name: pdf
description: "Create, inspect, annotate, fill, merge, split and edit PDF files and forms."
license: Complete terms in LICENSE.txt
---

# PDF in Kautuka Office

Adapted from Anthropic's document skill for Kautuka's container.

Use `office_run_code` with complete code. The working directory is Agent Files. Chat uploads are under `attachments/` and read-only. Use the supplied relative path. Save a new file for edits and keep the source intact. Work with the included libraries. Skip package installation, network downloads and shell setup.

Use Python. ReportLab, pypdf, pdfplumber, pypdfium2 and Pillow are available. Use their Python APIs directly. For scans without a text layer, when available use pdf2image (Poppler) then run tesseract on a temporary PNG with subprocess.run(["tesseract", path, "stdout", "-l", "eng"], check=True, capture_output=True, text=True).

## Create

Use ReportLab Platypus for flowing text, tables and multi-page documents. Use Paragraph styles with appropriate leading and margins. Escape XML metacharacters in user text. Repeat the header row for long tables. Use explicit PageBreak objects only between sections that should start a page. For fixed graphics use canvas.Canvas, draw within page bounds and call save(). Check font coverage before using special characters.

## Read or edit

Read text with `pypdf.PdfReader(path)` or tables with pdfplumber. Use PdfWriter for page selection, merging, rotation or form updates. For a requested visible addition, generate an overlay with ReportLab in memory using the original page size, then merge it on the target page. Preserve the other pages. An overlay cannot securely redact underlying text. For forms and advanced cases consult FORMS.md or REFERENCE.md under this skill, using only available APIs.

## Check pages

Reopen the saved file with PdfReader, check page count and extract the expected text. For raster checks use `pypdfium2.PdfDocument(path)` and `pdf[0].render(scale=1).to_pil()`. Inspect each page as needed. Distinguish extracting text from verifying appearance.

## Finish

Verify the saved file in the same call where practical. Print its exact relative filename and a short check result. Wait for a successful result before sharing. Never send in parallel with saving. Once verified, use `send_file_to_chat` if available for delivery and finish. A saved working file is not an incoming attachment. Do not search the chat attachment list for it. Report any failed checks accurately.
