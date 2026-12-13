# Office acceptance protocol

Freeze `prompts.json` and the source fixtures before scoring. No Office instructions go in the helper prompt. Use the normal helper with a single Office connector bound in its own context with agent files. Users attach files by name through the normal chat upload. No function names, examples, JSON payloads, file paths or suggested tool calls in the conversation. Model-generated retries within a turn count toward its elapsed time. Retain tool errors even if the run later recovers.

For each of Ollama gemma4:12b and qwen3.8:latest repeat each format in fresh sessions. In round one create, download, attach the download to a fresh conversation for a small edit, then repeat with the revision for a substantial edit. In round two repeat creation, then do both edits starting with a file authored outside Kautuka. External sources have the same facts, plus distinguishing untouched material. Missing downloads block dependent turns. For each model also run the additional PDF actions with independent source PDFs. If a first attempt fails, keep the evidence. Use identical prompts for retries and mark any change of build, source, model or conditions. Do not count direct tool probes, unit tests or scripted model responses toward conversational acceptance.

## Scoring

Measure submission through terminal event and authenticated download. Save elapsed milliseconds, response, tool calls and errors, file name, byte count and SHA-256. Score each attempted turn as pass, fail or unverified. Count a pass only after all applicable checks below. Mark unsupported inputs and timeouts separately, never as passes.

* Each expected result must appear as an agent output, download with authentication at completion and via freshly loaded conversation history, and be byte-identical on repeat fetch. Unauthenticated requests and a different user must not read it. Original and previous downloads must remain unchanged. Two simultaneous operations with colliding names must deliver the correct distinct content. Disabled or denied calls, malformed input, connector errors and cancellation must produce no success claim or published output.
* Inspect the downloaded bytes with independent readers and view every rendered page, sheet and slide. Reject corruption, clipping, overflow, collisions, missing labels, unreadable contrast, arbitrary placeholders, unsupported claims or invented figures. Check hierarchy, consistent spacing, alignment and typography, relevant graphic composition and clear audience-specific emphasis against a polished public example. A plain dump of text with coloured headings fails even if technically correct.
* Word must retain editable paragraphs, sections, table, assigned people, schedule and packing details. Verify reflow after adding a row and a section. Compare unaffected styles, header and footer against the external original.
* Excel must contain numeric values, real table and chart, live formulas and correct recalculated totals of 285, 295 and 365 respectively. Verify chart labels, source ranges, series values and caches. Check recalculation after independently changing a source cell and preservation of the external workbook's unrelated sheet.
* PowerPoint must contain three, then three, then four editable slides. Inspect native chart and embedded values, 22 and 35 followed by 41, old and new notes, correct insertion position and unaffected slide content.
* PDF must have selectable readable text, the changed location in place of the old one, and a new final page. Verify the independent three-page original, order after removing Draft and moving the last page first, extraction, two-document merge, three single-page split downloads, editable field value and actual replacement image. Compare unaffected pages visually and structurally.
* Check unthemed composition, administered default, allowed override and enforced branding under conflicting user requests. Ordinary edits preserve the supplied design. Verify actual style properties as well as rendering.
* Record whether a test exercised the real appliance, an isolated Gateway, a direct connector, a fake provider or a substitute for any other service. A fake network or workspace manager cannot certify deployment, filesystem mounts or network enforcement.

## Reproducing the checks

Use a trusted local build of this connector and synthetic files only. From the connector directory, with the repository's .NET SDK and local Ollama available, prepare an isolated Python environment and build the bundle.

```powershell
uv sync --locked
uv run --locked python build_mcpb.py
uv run --isolated --no-project --with python-docx==1.2.0 --with python-pptx==1.0.2 --with openpyxl==3.1.5 --with pillow==13.0.0 --with reportlab==5.1.3 python tests/acceptance/fixtures.py
python tests/acceptance/run.py --model gemma4:12b --run gemmaRound
python tests/acceptance/run.py --model qwen3.8:latest --run qwenRound --no-build
python tests/acceptance/run.py --model gemma4:12b --run safeguards --no-build --cases parallel,disabled,cancelled,denied,failed,approved
```

Run names must be unique. Set `--port` to use an isolated loopback Ollama endpoint. Narrow diagnosis with `--cases docx,xlsx,pptx,pdf,pdfActions` and `--rounds 1,2`. Use `--cases probe` for package inspection, command translation and tool discovery without inference. A skipped model is unverified. Test output goes under `artifacts/office/<run>` in the repository. The bundle is snapshotted for each run. Never publish raw model output, session IDs, workspace paths or operator information.

The runner stages a private copy of the repository's API flow fixture under `src/tests/.tmp-office-flow`. It uses the integration test assembly name to access the same internal Gateway and Manager contracts as repository tests. A fresh in-process Gateway uses the real catalog, authentication, Narad chat and approval APIs, model provider, MCP SDK, Manager result codec, view materialization and asset endpoints. The fixture substitutes credentials, network permission checks, sandbox tools and Manager transport. It launches the archived source over local stdio with the connector's virtual environment, a private workspace and the selected theme. The image digest is a test placeholder. The runner cannot certify container image builds, actual filesystem mount permissions, network enforcement, appliance deployment or browser rendering.

`evidence.jsonl` records prompts, tool attempts and timing. The runner polls authenticated Narad events, downloads live view files using the same route as the chat file card, fetches history again from sequence zero and checks both responses against session assets. It also tests anonymous and other-user access. The parallel contract uses simultaneous MCP calls and authenticated Gateway uploads and downloads without model inference. The failed control injects a Manager tool error. A green runner only verifies the exercised delivery assertions. Check the final answer separately for fabricated links and false success, and inspect the actual files.

On a Windows test workstation with desktop Office, render synthetic downloads through `render_windows.py` using a separate environment with pywin32, pypdfium2 and Pillow. Close existing desktop Office sessions first. Supply a fresh output directory and individual downloaded files. Compare all rendered pages and native objects. For a relevant design benchmark, compare how [Clean Up Australia's FY25 report](https://www.cleanup.org.au/wp-content/uploads/2026/02/Clean-Up-Australia_LitterReport_FY25.pdf#page=4) groups principal figures, supporting text and illustrations, and how its [event kit](https://register.cleanup.org.au/resources/cleanupkit-paperwork) distinguishes a briefing, form and promotional poster. The connector does not redistribute those materials.

## Acceptance status

Release acceptance is open. The original Gateway allowed a download after an accepted Stop and omitted the chat download after an approved write. With both fixes, the isolated Gateway cancelled a held write before publication and delivered an approved write through authenticated chat and history. The real appliance and current-source deployment checks are recorded separately. Model runs have also produced unsupported facts and completed turns without a file. The case ledger retains first attempts and retries. [Case results](results.json) · [Stop timings](cancellation.md) · [Approved writes](approvals.md)

Chromium verified named downloads in all four formats through the card, after reload and through the Files panel. A separate two-user test verified that concurrent edits on one system helper kept each user's originals and revisions private. These checks used local stdio in place of managed container execution. [Browser evidence](chat-downloads.md) · [Shared-helper isolation](shared-helper.md) · [Managed deployment boundary](deployment.md)
