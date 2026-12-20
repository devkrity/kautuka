# Kautuka Office 3

The [prepackaged Office container](image/README.md) adapts the four [Anthropic document skills](https://github.com/anthropics/skills/tree/c82f95bc9d46711013adb11f692bcd915f559ce0/skills) for the managed connector runtime. The skill instructions use bundled libraries, direct file checks and the granted workspace. Optional packages are never needed for the standard workflows. Load the relevant skill before calling `office_run_code`. This is the only executable MCP tool. It accepts `language` (python or javascript) and `code`.

## Execution boundary

The runner executes model-written programs with the connector process's privileges. Only run it in the managed container. Grant it to trusted users and review existing connector approvals when upgrading. A write grant lets programs overwrite or delete working files. Attachments remain mounted read-only. The agent shell is independent. Code may read any files and environment available to its container, so do not give this connector credentials. The file grant and network policy apply to the whole container.

The runner starts a fresh interpreter for each call. Its working directory is Agent Files when mounted, otherwise a temporary directory. The SKILLS_DIR environment variable points to the four directories, each containing the upstream scripts. Use unique filenames for revisions. Share files through Kautuka's existing chat tool.

## Visual inspection

A program can write one low-resolution PNG or JPEG to the temporary path in `OFFICE_PREVIEW`. The existing tool returns it as an MCP image alongside stdout. The limit is 240 KiB and 1600 pixels on each side. This is a model-requested preview of the program's choice. The runner never searches Agent Files for images. A text-only model receives the printed output. Rendering and review remain the responsibility of the Office skill. See the [Office image checks](image/README.md) for offline dependencies.

## Changes from 2.x

The 3.x archive excludes the old document operations and renderers. The model chooses how to edit and verify the file. Automatic preview return, automatic revision naming, and administrator theme enforcement from 2.x no longer apply. The upstream references mention system utilities such as LibreOffice, Poppler and Pandoc. Features relying on them require those utilities in the container. See [installation](INSTALL.md).
