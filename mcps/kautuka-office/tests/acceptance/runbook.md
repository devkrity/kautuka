# Office 3 acceptance

Build the [current package](../../INSTALL.md). Check that the bound connector offers only `office_run_code` alongside the existing skill readers, even with the agent shell disabled. Verify a second connector advertising `run_code` remains distinct. Run the model prompts against the new connector in a disposable workspace. Independently open each file and compare revisions. Test the read-only mount and an unbound agent.

## Historical Office 2 acceptance

The remaining instructions describe the previous package. Use the matching 2.x checkout for this fixture.

Choose the [isolated Gateway fixture](#isolated-gateway-fixture) for rapid diagnosis or the [managed deployment](#managed-deployment) for installation, permissions and real container delivery. Both use the [same prompts](prompts.json) and [scoring protocol](README.md).

## Isolated Gateway fixture

Use a disposable checkout with the .NET SDK selected by the repository, CPython 3.14, uv and a reachable local Ollama server. Run from `mcps/kautuka-office`. The scripts start a private Gateway test host and store generated files under the checkout’s ignored `artifacts/office` directory. The supplied Ollama endpoint performs real inference. Run model batches sequentially on a machine with enough free memory for the selected model.

Build the archive and generate external fixtures in a separate Python environment. The fixture environment below matches the Windows reader environment used during development.

```powershell
uv sync --locked
uv run --locked pytest
uv run --locked python build_mcpb.py

uv venv ../../artifacts/office/.venv --python 3.14
$reader = Resolve-Path ../../artifacts/office/.venv/Scripts/python.exe
uv pip install --python $reader reportlab==5.1.3 pypdfium2==5.15.2 pywin32==312 python-docx==1.2.0 python-pptx==1.0.2 openpyxl==3.1.5 pillow==13.0.0
& $reader tests/acceptance/fixtures.py
```

Run each batch with a unique identifier. The first invocation builds the Gateway test fixture. Use `--no-build` for subsequent batches on the same harness revision. The runner records the selected archive and prompts alongside the results. For an earlier build supply `--archive <local-mcpb>`.

```powershell
python tests/acceptance/run.py --run GemmaBaseline --model gemma4:12b
python tests/acceptance/run.py --no-build --run QwenBaseline --model qwen3.8:latest
python tests/acceptance/run.py --no-build --run QwenControls --model qwen3.8:latest --cases parallel,disabled,cancelled,midcancel,denied,failed
python tests/acceptance/run.py --no-build --run QwenSingleApproval --model qwen3.8:latest --cases approvedSingle
python tests/acceptance/run.py --no-build --run QwenResumedApproval --model qwen3.8:latest --cases approvedResume
python tests/acceptance/run.py --no-build --run QwenBulkApproval --model qwen3.8:latest --cases approved
```

Open the returned files with desktop readers, inspect the native objects, render each page, and compare with the supplied original. The Windows rendering command accepts an output directory and one or more downloaded files.

```powershell
& $reader tests/acceptance/render_windows.py ../../artifacts/office/reader/manual <downloaded-file>
```

The renderer requires local Word, Excel and PowerPoint for their respective formats. PDFium renders PDF pages and interactive form appearances. Comparing a filename, extension, thumbnail or tool success message is insufficient to grade the case. Use the saved SHA-256 values to identify files. TestServer substitutes the Manager RPC and does not start a managed Podman container. [Protocol](README.md) · [Visual review](visual-review.md) · [Additional prompts](additional.md) · [Case results](results.json)

## Managed deployment

### Prepare a private environment

1. Build and hash the MCPB and generate the synthetic fixtures using the commands above. Keep an immutable copy per run. The reviewed package in the [managed model ledger](managed-results.json) has SHA-256 `42e0fa92d3bbdd7e4193a65cd47a8077b5f87ccbf47394141cb4179f9497fbac`. Earlier checks used other digests. Record a different build as a separate cohort.
2. Use a dedicated [Kautuka installation](../../../../docs/operations/installation.md) with its own data, identities, Manager, rootless Podman store, egress and package proxy. On Windows use an isolated WSL 2 environment with distinct service ports or private Unix sockets. Confirm the Manager targets its own Podman instance. Port separation alone leaves shared Podman network policy exposed to changes. Keep the network hook enabled and wait for the startup canary and proxy readiness. Record the host build separately from the MCPB.
3. Complete first-run setup in that environment. Create a test administrator and another user. Use the normal WebHost or the test Gateway's private HTTP socket. Paths below include the API prefix. Sign each user in independently with `POST /api/auth/login` using the test username and password. Send the returned `accessToken` as a bearer token on authenticated requests. Keep credentials, identifiers, raw traces and private paths out of reports.

### Install and bind

- As administrator, `POST /api/connectors/import/mcpb` as multipart form data with `scope=system` and the MCPB in `file`. Record creation or update and any image build failure. Check `GET /api/connectors/kautuka-office` before and after each case. Require `runtimeArtifactSourceDigest` to match the archive and `toolNames` to contain exactly `inspect_document`, `write_docx`, `write_xlsx`, `write_pptx` and `write_pdf`.
- Register each provider and helper once. The examples show JSON request bodies. Replace the endpoint placeholder with the approved local Ollama address reachable from this Gateway. If the provider save requests network permission, review the exact destination and port in Kautuka and grant only the intended provider access. Keep Office itself offline.

| Request | Body |
| --- | --- |
| `POST /api/settings/providers/save` | `{"id":"office-local","name":"Local Ollama","type":"ollama","settings":{"base_url":"<approved-ollama-url>","default_model":"gemma4:12b"}}` |
| `POST /api/settings/models/save` | `{"id":"office-gemma","providerId":"office-local","modelName":"gemma4:12b","settings":{}}` |
| `PUT /api/settings/agents/office-gemma` | `{"name":"Office Gemma","modelId":"office-gemma","systemPrompt":"You are a helpful assistant.","mcpBindings":[{"connectorId":"kautuka-office","context":"OwnContextWithAgentFiles"}],"session":{"historyEnabled":true,"maxHistoryRuns":5,"summariesEnabled":false},"sandbox":{"enabled":true,"allowedLanguages":[],"maxMemory":"2g","maxTimeout":120},"approvalConfig":{"requireMcpIds":[],"requireMcpFunctionFilters":{},"disabledMcpFunctions":{},"timeoutSeconds":300}}` |

Repeat the model and helper saves with distinct IDs and `qwen3.8:latest`. Verify saved bindings, permissions and model settings with `GET /api/settings/agents` and `GET /api/settings/models`. Run one model at a time. Follow [theme configuration](../../INSTALL.md) to test creative choice, administrator default, a user-supplied [brand file](Brand.json) and enforced settings. Keep themes fixed during each case.

### Submit, observe and download

Use a fresh session for each scored turn unless testing [continuity](continuity.json). For each model, first edit its own downloads, then repeat with the external fixtures. Keep failed first attempts and record retries separately. The [Gateway fixture](OfficeFlow.cs) illustrates the same request and download shapes.

1. `POST /api/sessions` with `{"targetType":"agent","targetId":"office-gemma"}`. Use the returned `id` as `{session}`. Let `{turn}` denote `/api/narad/v1/agents/{helper}/sessions/{session}`, substituting the selected helper ID.
2. Upload each source, image or theme to `POST /api/sessions/{session}/assets` using multipart field `file`. Record the returned `id`, actual filename and original hash. Start timing. Send `POST {turn}/messages` with `{"message":"<verbatim prompt>","expectedRevision":0,"assetIds":[]}`, filling the array with the uploaded IDs. For a same-session follow-up send just `message` and continue from the previous cursor.
3. Require `status=accepted`. Poll `GET /api/narad/v1/sessions/{session}/events?agentId={helper}&limit=500&afterSessionSequence={cursor}` from zero. Advance to the last `sessionSequence` and drain `hasMore` pages. Retain tool attempts, outcomes and one terminal for the target run. On a six-minute deadline request Stop, record the timeout and keep observing for the terminal. If observation ends first, record the missing terminal and check history again before the next run.
4. For each `view.opened` file block in `model.blocks`, fetch `GET /api/agents/{helper}/files/content?path={encodedPath}` using the URL-encoded block path. Fetch each returned `downloadUrl` from `GET /api/sessions/{session}/assets` on the same trusted origin. Separate uploads by ID. Authenticate again, replay history from zero and repeat the downloads. Match names, counts and SHA-256 across routes, including every split PDF. Check all originals and previous revisions again.

### Challenge and grade

- Repeat both download routes anonymously and as the other signed-in user. Expect 401 and 403 or 404 respectively. Verify the second user's login is still valid. Run [concurrent edits](manager-deployment.md) using same-name files with distinct marker text. Check that neither marker crosses users.
- On a separate test helper set `approvalConfig.requireMcpIds` to `["kautuka-office"]`. After `interrupt.requested` and `run.paused`, test `POST /api/narad/v1/commands/resolve-interrupt` with `{"interruptId":"<id>","decision":"approve"}` and separately `POST {turn}/commands/resolve-all-interrupts` with `{"approved":true,"stopRun":false}`. Repeat with `{"approved":false,"stopRun":true}` for denial. [Approval checks](approvals.md) require actual delivery after approval.
- Test `POST {turn}/commands/stop-active-root` with `{}` while starting, awaiting approval and in flight. Verify [cancellation](cancellation.md) and replay. Also test a disabled writer via `approvalConfig.disabledMcpFunctions` set to `{"kautuka-office":["write_docx"]}`, an unavailable source and a helper using `OwnContext` without attachment access. Reject false success claims or new outputs for rejected or failed operations. Distinguish a stop before delivery from one after an already published file.
- Use [desktop readers](render_windows.py) and the rendering command above. Confirm Word reflow and styling, change an Excel value in memory to verify totals and charts, inspect editable PowerPoint objects and notes, and compare PDF page order, forms, images and untouched regions. Discard reader-side changes. Check the [chat UI](chat-downloads.md) independently.
- Record model, phase, package hash, prompt reference, theme, input and output hashes, elapsed time, tool attempts, terminal, authentication checks and [visual grade](visual-review.md). Keep [managed model attempts](managed-results.json), [scripted controls](manager-deployment.md) and [fixture results](results.json) separate. A completed turn without the required file fails. Preserve test evidence and stop only the disposable services created for this run.
