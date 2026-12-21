# Office on Fedora

This image extends the pinned Kautuka base with LibreOffice Writer, Calc and Impress, fonts, Poppler, English Tesseract, React, React DOM, React Icons and Sharp. Fedora resolves signed RPMs during the build. Node dependencies use the separate npm lock in this directory. The Office MCPB supplies the Python environment and the eight Kautuka skill guides. No agent shell or runtime package installation is needed for these workflows.

From the Office connector directory on Linux, run

```sh
podman build --layers -t localhost/office-base:study image
podman run --rm -i --read-only --network none --cap-drop all \
  --tmpfs /tmp:rw,noexec,nosuid,nodev localhost/office-base:study sh -s < image/check.sh
```

## Packaging

Install Office as a prepackaged container connector. The MCPB below is a build input. Register the resulting image by digest in Kautuka. Manager needs no Office-specific image selection. Keep the existing connector ID and grants on upgrade.

To build a complete prepackaged MCP server, use the Office base digest and the reviewed Office MCPB. From this connector directory run

```sh
python -I build_mcpb.py
build_dir="$(mktemp -d)"
cp image/Containerfile.connector "$build_dir/Containerfile"
cp artifacts/kautuka-office-4.1.0.mcpb "$build_dir/office.mcpb"
podman build --build-arg OFFICE_BASE="${OFFICE_BASE:?}" -t localhost/office-functions:study "$build_dir"
```

The image uses command `/opt/kautuka/mcpb/.venv/bin/python`, arguments `-m` and `kautuka_office.server`, and MCP protocol `2026-07-28`. Select the immutable image digest. Confirm discovery of eight skills and ten functions. The model receives Office function schemas only after skill activation on a Gateway with skill-scoped tool support.

## Offline verification

Identify the materialized Office image in the test deployment and run the following from the Office connector directory with OFFICE_IMAGE set to its image ID.

```sh
podman run --rm -i --read-only --network none --cap-drop all \
  --tmpfs /tmp:rw,noexec,nosuid,nodev "${OFFICE_IMAGE:?}" .venv/bin/python - < image/check_connector.py
```

This runs the packaged skill examples through the document engines and checks previews and revisions. The base check exercises the additional conversion utilities. Keep the image and package checks separate. Review RPM and npm licences and update the pinned base with the runtime release before distributing the image.
