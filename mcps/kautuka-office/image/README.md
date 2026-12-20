# Office on Fedora

This image extends the pinned Kautuka base with LibreOffice Writer, Calc and Impress, fonts, Poppler, English Tesseract, React, React DOM, React Icons and Sharp. Fedora resolves signed RPMs during the build. Node dependencies use the separate npm lock in this directory. The Office MCPB supplies the Python environment and the bundled JavaScript document modules. No agent shell or runtime package installation is needed for these workflows.

From the Office connector directory on Linux, run

```sh
podman build --layers -t localhost/office-base:study image
podman run --rm -i --read-only --network none --cap-drop all \
  --tmpfs /tmp:rw,noexec,nosuid,nodev localhost/office-base:study sh -s < image/check.sh
```

## Integration boundary

The current Manager materializes uv bundles on the released Kautuka base. Importing the MCPB by itself does **not** select this image. Do not retag the shared base or replace it on an existing installation. For acceptance use a disposable Office-only Fedora deployment. Pin its test runtime manifest to the actual built image digest for the test base in both Manager and Gateway before starting the services. Import the Office bundle and confirm the recorded source digest matches the archive.

Identify the materialized Office image in the test deployment and run the following from the Office connector directory with OFFICE_IMAGE set to its image ID.

```sh
podman run --rm -i --read-only --network none --cap-drop all \
  --tmpfs /tmp:rw,noexec,nosuid,nodev "${OFFICE_IMAGE:?}" .venv/bin/python - < image/check_connector.py
```

This checks the actual runner with an icon, two PDF exports, rasterization, OCR and a formula recalculation. Keep the image and package checks separate. Review RPM and npm licences and update the pinned base with the runtime release before distributing the image.
