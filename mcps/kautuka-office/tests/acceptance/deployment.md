# Deployment verification boundary

Follow the [managed acceptance runbook](runbook.md#managed-deployment) to repeat these checks. Match each result to its host and archive digest.

## What ran

On 13 December 2026 the pinned `kautuka-office-0.1.0.mcpb` passed both checks below. The local SHA-256 and Gateway catalog digest matched `30d841bab4e8aca40c54d07acb6c2c9cc4818b0b1685d03386a356dbfc4fe84a`.

- The isolated [Gateway probe](OfficeFlow.cs#L198) passed in 3.025 seconds with no skips. It inspected manifest 0.4, recognized the uv server, checked the Manager launch rewrite to `/bundle/.venv/bin/python -m kautuka_office.server`, saved the system connector, discovered its tools over local stdio and bound it to a test helper. The fixture used a placeholder image digest. A loopback readiness stub received one `GET /api/tags`. No model ran.
- A separate clean extraction installed from the local cache using `uv sync --locked --no-dev --offline` on Windows with CPython 3.14.0. The extracted environment's Python launched the packaged server over stdio. MCP negotiated protocol `2025-11-25` and listed `inspect_document`, `write_docx`, `write_xlsx`, `write_pptx` and `write_pdf`. Each writer returned a decodable file. ZIP integrity checks passed for DOCX, XLSX and PPTX, and pypdf reopened the two-page PDF.

[Browser checks](chat-downloads.md) verified the authenticated file path with a substitute Manager transport. An earlier disposable Podman run with `--network=none` was rejected at container startup by the installed OCI hook. That standalone probe did not install or launch the connector through Manager.

## What the source explains

The [Windows development setup](../../../../src/backend/Kautuka.Manager.RuntimeContainer/Hosting/NetworkAccess/WindowsPodmanDevEgressOptions.cs#L56) stages an always-on runtime hook on the default Podman Machine. The [hook](../../../../scripts/nac/kautuka_hook.py#L656) excludes loopback and refuses an empty IPv4 list with `no_ip`. That rule explains the expected outcome for the offline probe. The exact hook reason was inferred from source without reading the live machine's audit log.

A second Windows Manager using different ports or a separate state directory would still recreate the [shared egress pod](../../../../src/backend/Kautuka.Manager.RuntimeContainer/Hosting/NetworkAccess/EgressTopologyManager.cs#L1772) and synchronize the [machine allowlist](../../../../src/backend/Kautuka.Manager.RuntimeContainer/Hosting/NetworkAccess/EgressTopologyManager.cs#L1939). The repository's [isolated rootless Podman acceptance path](../../../../src/tests/Kautuka.NetworkAccess.Acceptance/Program.cs#L532) requires Linux. No shared infrastructure was reconfigured for this check.

## Original deployment test plan

Use a dedicated Kautuka environment with its own Podman storage, runtime images, Manager, network policy, egress services and package proxy. Install the final MCPB through the normal administration flow. Verify a cold [system image build](../../../../src/backend/Kautuka.Manager.RuntimeContainer/Hosting/McpbImageMaterializer.cs#L114), including the offline [ownership step](../../../../src/backend/Kautuka.Manager.RuntimeContainer/Hosting/McpbImageMaterializer.cs#L566), and the separate [proxy-only dependency installation](../../../../src/backend/Kautuka.Manager.RuntimeContainer/Hosting/McpbImageMaterializer.cs#L591). The standalone failure does not establish how the build engine handles the hook during an image build.

Bind the installed connector to a helper with agent-file permissions, confirm discovery and launch under the requesting user's identity, and repeat creation and revision in all four formats. Check approval, denial, network enforcement, cross-user isolation, and authenticated downloads before and after reload. The reports below distinguish completed checks from unverified cases.

## Managed installation on 13 December 2026

The live development checkout's six Windows hosts and its Kautuka containers were stopped before this test. A fresh WSL distribution named `Kautuka-Office-Acceptance` was imported from Kautuka's published `v0.1.28-preview.3` root filesystem after verifying the release manifest signature against the checkout key and the signed archive digest. Its Manager, Podman store, network policy, package proxy, state and administrator account are isolated. The test WebHost listens on local port 21229. Installer readiness and the normal Manager startup canary passed. This release includes Gateway commit `61c87f3`. The later Gateway stop and approval fixes require separate verification.

The first authenticated multipart upload to `/api/connectors/import/mcpb` created the system Office connector. Manager's cold build installed the Python dependencies through the package proxy. Its local image ID was `sha256:be2ac0d27c7ac8257c507f5034b26b4e767e8151cbf75d0df77eb2c7b72dbb42`. Gateway reported the expected source digest `30d841bab4e8aca40c54d07acb6c2c9cc4818b0b1685d03386a356dbfc4fe84a` and discovered all five tools. The administrator bound the connector with Agent Files access and configured Gemma through the normal provider settings. Gateway's provider test reached the host Ollama endpoint directly.

The first ordinary Word creation completed in 19.67 seconds with one downloadable file. Its authenticated session and file-card downloads matched the reloaded card at SHA-256 `224902d1c6f53297fdf152375b6fe15ccd3ce24a8740ff9cd2787acda7b3deaa`. The anonymous download returned HTTP 401. Desktop Word reopened the file as one page with the requested location, times and assignment table. The short paragraph and table used only the top third of the page, with limited visual emphasis on the meeting logistics. An Excel creation on this same deployment subsequently finished with an empty reply and no download. Creation success in Word does not establish success in the other formats.

The same signed appliance accepted an in-place update to Office source digest `b2d1d7720096ee241b45dfe83c45a1aeddaff504c4f7f7b1de1b508fdb42952a`, producing local image ID `sha256:ad32347eca265a917467d75383841194577102d59b826346c9c7ef6909069c5e` and rediscovering its five tools. The literal hex-colour presentation prompt on the previous package hit the known Gateway file-reference parser path before tool invocation. The attached brand variant and the enforced-theme PDF prompt finished without a file. Telemetry recorded five available Office tools, no tool calls and zero visible response characters in those two runs and the workbook run. The signed instance was then stopped, with its private state preserved.

The [managed model case ledger](managed-results.json) records each deployed model attempt, its output and independent grade. The provider telemetry for the signed PDF case counted zero visible characters, but the saved terminal event contained 2,541 characters. Neither record contained a delivered PDF.

The [separate patched Manager checks](manager-deployment.md) cover the later worktree build, authenticated revision and downloads, file access policy, concurrent users, approval and cancellation.
