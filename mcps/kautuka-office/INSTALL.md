# Install Kautuka Office

Build from this folder using CPython 3.14 and uv. Run `uv sync --locked`, `uv run --locked pytest` and `uv run --locked python build_mcpb.py`. The last command prints the SHA-256 digest and local archive path.

1. In **Connectors**, choose **Import** and select `artifacts/kautuka-office-2.0.0.mcpb`. To share an administrator theme, import it as a system connector and limit configuration changes to administrators.
2. Keep the imported uv command and argument lines. Adjust the theme if needed. Save and wait for installation and tool discovery. Kautuka installs dependencies through its package proxy. No runtime network destination or account credential is required.
3. On the helper, bind **Kautuka Office**. Choose **Isolated with access to Agent Files** for edits, attached themes and images. **Isolated** allows creation with inline content only. The connector never needs write access to the helper workspace.
4. Set the helper's usual approvals for `inspect_document` and the four write tools. A write tool returns a new file. The helper's read access covers that user's attachments across conversations with the same helper. Choose a different helper for a separate set of files.
5. Attach an existing file in chat or ask for a new one. Download the result from chat and refer to its exact filename to revise it. The requested name is retained when available. Duplicate names receive a number such as `Plan (1).docx`. The previous version is left in place.

## Theme policy

With no added arguments the helper may choose the design. To set a default, append these two lines to **Container Arguments** on the connector, keeping the existing arguments intact.

```text
--theme
00796B,FFFFFF,193447,Aptos
```

The values in order are accent, background, foreground and font family. Add `--enforce-theme` on a third line to lock this connector to that palette and font for new content and supported restyling. Save after changes. Enforced settings are launch arguments controlled by the connector owner. They cannot be changed by tool arguments or personal credentials. Users allowed to install independent connectors can configure their own separate instance.

Unless enforced, a user may request a theme in chat or attach a UTF-8 JSON file of at most 4 KiB with any of these fields.

```json
{"accent":"98511B","background":"FFFFFF","foreground":"222F40","font":"Georgia"}
```

Generated documents carry a small palette hint for later revisions. Editing software may remove it. Supply the theme again in that case. An explicit user choice takes precedence over the saved hint and the administrator default. Edits preserve existing styles where supported. A theme change alone does not restyle the entire source document.

## Delivery and limits

The connector runs over stdio in the standard Kautuka container. It reads only named attachments. Kautuka's Manager saves returned files under unique view identifiers and the Gateway publishes them as chat assets. A connector response cannot confirm that a downstream save succeeded. Check for an available file before reporting delivery.

Each input and output is limited to 15 MiB. One call may read 30 MiB and return up to 20 files totaling 30 MiB. Office archives are limited to 2,048 entries and 64 MiB expanded. Encrypted or macro-enabled Office packages, linked files and images above 16 megapixels are rejected. JPEG and PNG are supported. See the format-specific help for editing limits.
