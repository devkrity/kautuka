# Fedora Office skills acceptance

## Goal

Use the four adapted Anthropic skills through Kautuka and one connector tool, `office_run_code`. Create, revise and share each file with both real local models. Keep the agent shell disabled. Make conversion, formula checking, rasterization, OCR and icons available offline in the Office test image. Keep all product changes in this connector.

## Setup

Build and verify the [Fedora image](../../image/README.md) and import the 3.0.3 bundle into a disposable deployment. Use a fresh helper for each model with Can edit on the Office connector, no other connectors and reasoning off. Start each format in a new chat. Send the second prompt in the same chat after the first run finishes. Check the Narad journal for skill loading, execution, errors and file delivery. Fetch each file through the authenticated Agent Files endpoint. Check the bytes independently of model claims.

The test used Fedora 44 under WSL, rootless Podman, real Gateway and Manager, and Windows Ollama via a loopback test relay. No personal workspaces, live channel tests or phone pairing changes. The test runtime manifest used the Office base digest for this isolated deployment. The production Manager still selects the standard base for uv connectors.

- Office base `sha256:39d1b14f3e662fe947777967ec78e5be10f3985ffb8611076a9949b7882348b0`
- MCPB `sha256:50d4c9e769d2c78775d9a3e096426c0237f325f95612b6a4c0f23e893e4f5605`

## Prompts

### PPTX

1. Create a five-slide presentation called Harbor.pptx about a harbour cleanup. Include the title slide in the five. Title slide 3 "Volunteer roles". Send me the file.
2. Change just the title of slide 3 to "Volunteer teams". Save as Harbor2.pptx and send it.

### DOCX

1. Create Brief.docx, a one-page Word brief titled Harbour cleanup. Include a heading called "Schedule", the sentence "Meet at Pier 4." and a small two-column table of tasks and owners. Send me the file.
2. In the brief change only "Meet at Pier 4." to "Meet at Pier 7." Preserve the table and formatting. Save as Brief2.docx and send it.

### XLSX

1. Create Costs.xlsx with one sheet named Budget. Use Item and Cost headers in row 1, Gloves 20 and Bags 30 in rows 2 and 3. Add a total with a SUM formula in B4. Style the header and send me the file.
2. Change the cost of Gloves to 25. Keep the formula and formatting. Save as Costs2.xlsx and send it.

### PDF

1. Create Harbor.pdf, a two-page harbour cleanup handout. Put the title "Harbour cleanup" and meeting details on page one and the title "Equipment" and a short checklist on page two. Send me the PDF.
2. Add the footer "Team Blue" only to page two. Keep all existing content. Save as Harbor2.pdf and send it.

## Checks

For DOCX verify the paragraph change, table cells and formatting. For XLSX compare sheet names, numeric cell values, header styles and the live total formula. For PPTX verify the slide count, slide 3 title and preservation of the remaining text. For PDF check both pages for retained content and the footer only on page two. Compare original and revised files separately. Track missing shares separately from failed writes.

## Results

The network-disabled, read-only base and installed connector checks passed. LibreOffice 26.2.7.3 exported Word and PowerPoint to PDF and recalculated a workbook. Poppler 26.01.0 and Tesseract 5.5.5 extracted the heading from each export. React Icons and Sharp produced a PNG. The Office test suite passed 198 tests plus 26 subtests. The optional desktop PowerPoint test passed separately.

The first attempts and successful retries are distinct. During an independent container check, Podman inspection timed out and Manager closed its startup gate. The Qwen workbook revision and PDF creation needed a retry. Separately, Ollama logged Gemma tool call parsing errors and HTTP 500 on three initial turns before skill loading. The Gemma results below include fresh runs of those prompts. No retry logic, title matching, file repair or automatic success checks were added to the runner.

Both models initially wrote "Volunteer Roles" where the prompt specified "Volunteer roles". Gemma used a case-sensitive comparison against the prompt, found no match, saved and shared a second deck and reported the requested edit as complete. The original and revised slide text was identical. An earlier Gemma run had edited the title correctly, so a single successful trial does not establish reliability.

| File | gemma4:12b | qwen3.8:latest |
| --- | --- | --- |
| DOCX | Pier 4 to Pier 7, table and checked formatting retained | Same |
| XLSX | Gloves 20 to 25, header styles and SUM retained | Same |
| PPTX | Five slides, title edit missed | Five slides, only slide 3 title text changed |
| PDF | Both pages retained, footer only on page two | Same |

All 16 files were shared through send_file_to_chat and independently downloaded. LibreOffice rendered each brief to one page and each deck to five pages. Calc recalculated each original to 50 and each revision to 55 in separate temporary copies. These checks cover content and basic structure, not visual design or a guarantee of first-attempt success.
