---
name: pptx
description: "Create, read or edit PowerPoint presentations, slides and .pptx templates."
license: Complete terms in LICENSE.txt
---

# PPTX in Kautuka Office

Adapted from Anthropic's document skill for Kautuka's container.

Use `office_run_code` with complete code. The working directory is Agent Files. Chat uploads are under `attachments/` and read-only. Use the supplied relative path. Save a new file for edits and keep the source intact. Work with the included libraries. Skip package installation, network downloads and shell setup.

Use JavaScript with PptxGenJS for creation and Python with python-pptx for edits. Use `read_skill_resource` with this skill ID to load the relevant example for the current operation.

- `create.md` for a new file
- `edit.md` for changes to an existing file
- `check.md` for inspection and verification

For visual review, write one low-resolution PNG to the temporary path in the OFFICE_PREVIEW environment variable. Keep the saved document in Agent Files.

## Finish

Verify the saved file in the same call where practical. Print its exact relative filename and a short check result. Wait for a successful result before sharing. Never send in parallel with saving. Once verified, use `send_file_to_chat` if available for delivery and finish. A saved working file is not an incoming attachment. Do not search the chat attachment list for it. Report any failed checks accurately.
