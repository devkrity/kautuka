# Office 3.0.4 acceptance on Fedora

## Goal and conditions

Verify offline packaging, native MCP visual feedback, reasoning controls and multi-turn document work. Keep the four skills discoverable over MCP. The only executable Office tool is `office_run_code`. No automatic repair, file selection, model-specific prompts or per-format functions.

Tests used a disposable Fedora 44 WSL stack with Kautuka Manager and Gateway, editable synthetic Agent Files, disabled agent shell, and Windows Ollama reached via a loopback test relay. No personal conversations, files or approvals were used. The relay records image counts, selected reasoning level and provider token counts. Qwen used the existing model setting `imageInput=true`. The loaded Qwen3.8 model has 27.3B parameters. The loaded Gemma 4 model has 11.9B. Both are Q4_K_M.

## Image delivery

A diagnostic used a one-page synthetic PDF with a six-digit code. A fixed Python call rendered the page and saved it to `OFFICE_PREVIEW`. The program printed nothing. Each provider received one image after the tool. The test supplies the render command to isolate transport from autonomous selection. It does not measure whether the model will decide to render a document on its own.

| Model | PDF code | Answer |
| --- | --- | --- |
| Gemma | 943275 | 943275 |
| Qwen | 628437 | 620437 |

A direct MCP client also enumerated all four skills in the standalone image, read the instructions and requested only edit.md. All 12 operation examples ran with networking disabled. The Office runner returned a native image for the PDF check. LibreOffice recalculated the revised sample workbook to 35. The initial PDF fixture had owner-only permissions and required correction. A separate Qwen attempt called the file reader alongside the tool and was cancelled without approving it.

## Reasoning comparison

One two-turn trial per level using the same bundled skills, before moving examples to separate resources. Fresh sessions and unique filenames per level. The first request asked for a Costs sheet with quantities 6, 4, 10 and unit prices 15, 20, 3, line formulas and a grand total. The follow-up requested 7 units of Signs in place of 4, preserving formulas in a second workbook. Both prompts requested delivery.

Wall time sums both turns, including tool execution. Tokens sum provider-reported prompt and generated tokens across all calls, including repeated history. These are local inference counts, not monetary charges. Initial Qwen loads at 32K failed with memory allocation errors, so the isolated Qwen relay set `num_ctx=8192` per test request. Gemma ran at 32K. This is a within-model comparison and a small sample.

| Model | Reasoning | Seconds | Prompt tokens | Generated tokens |
| --- | --- | ---: | ---: | ---: |
| Gemma | Off | 41.5 | 20,849 | 603 |
| Gemma | On | 48.2 | 24,002 | 1,477 |
| Qwen | Off | 58.2 | 25,870 | 1,215 |
| Qwen | Low | 81.8 | 28,746 | 1,729 |
| Qwen | Medium | 107.9 | 31,405 | 2,265 |
| Qwen | Extra high | 104.5 | 30,757 | 2,127 |

Each completed pair used seven provider requests and five tool calls including two successful sends. The retrieved workbooks had the requested input values, line formulas and SUM in D5. Reasoning added time and generated tokens without changing the checked result in these trials. No production policy changes follow from this small comparison.

## Council pilot trials

Use fresh sessions per format with reasoning off. Use one workspace per test model. Each trial uses a unique file prefix, omitted below. Send the second prompt only after the first run finishes. Check the actual artifacts apart from delivery reports.

### DOCX

1. Write a 2,000-word professional report for a council deciding whether to fund a harbour cleanup. Use the fictional Bayview pilot, a 12-week programme with 40 volunteers and a $25,000 budget. Include an executive summary, risks, recommendations, a milestone table and references. Label assumptions. Save as Pilot.docx and send it.
2. Change the plan from 40 to 48 volunteers throughout. Add a named owner for each milestone. Preserve the budget, headings and other content. Send Pilot2.docx.

### XLSX

1. Prepare a cost workbook for the pilot in Pilot.xlsx. Use an Inputs sheet with headers in row 1, items Gloves, Bags and Vests in A2:A4, quantities 48, 120 and 48 in B2:B4 and prices 8, 2 and 15 in C2:C4. On a Summary sheet calculate each cost and a total with formulas linked to Inputs. Include an editable cost chart, currency formats and styled headers. Send the file.
2. Increase the vest price to 18. Preserve the formulas, chart and styles and send Pilot2.xlsx.

### PPTX

1. Use Pilot2.docx to prepare a five-slide executive deck called Pilot.pptx for the council. Include the pilot budget and staffing, a timeline on slide 3 and a funding decision on slide 5. Send it.
2. Retitle slide 3 to 'Delivery schedule' and leave everything else in place. Send Pilot2.pptx.

### PDF

1. Create a two-page formatted council handout about the Bayview harbour cleanup in Pilot.pdf. Use the first page for a 12-week timeline and a $25,000 budget. Put a safety checklist and a table of responsibilities for 48 volunteers on the second page. Send it.
2. Add 'Council review draft' as a footer on the second page only. Keep both pages and all the existing content. Send Pilot2.pdf.


## What happened in Kautuka

The Fedora Manager used an isolated release manifest with the locally built Office base pinned by digest. I uploaded Office 3.0.4 through the normal authenticated MCPB import endpoint. SHA-256 of the tested bundle was `9817daa7349d0214352334ea84381af4454b851b4e2a1cdc85fe51921508db31`. That is a local test artifact. A release still needs a published base pin. Registering a prebuilt image directly exposed the tool but did not make the skills available through Gateway. The image-only path lacks the bundle source digest required by the current skill resolver.

Trials used Narad sessions through the Gateway API with the normal file bindings and real connector. Each model kept its workspace and could search its earlier chats, so these are operational examples, not independent samples. Qwen A used 8,192 tokens and B used 16,384. Gemma used 32,768. C was a supplemental slide test with the 12 weeks, 48 volunteers and $25,000 given directly in the prompt so it could proceed without a source report. A run ending normally is insufficient evidence of delivery. The checks below use the actual files retrieved from Kautuka and the send tool receipts.

| Trial | DOCX | XLSX | PPTX | PDF |
| --- | --- | --- | --- | --- |
| Qwen A | 1,482 words including tables. No send. Revision hit token limit. | Both delivered. | Read approval requested for absent report. | Both delivered. |
| Qwen B | Recovered from handshake failure. 1,346 words at last check. Stopped at 600 s without delivery. | Both delivered. | Asked for missing report. No slides. | Both delivered after renewing the test client session before submitting the edit. |
| Gemma A | 351 words. Both delivered. Revised file initially had 360 words, changed all three counts, preserved headings and added an Owner column. | Four failed Office calls, then Windows Ollama allocation failure. | Resumed after approval to read the revised file. Five slides, but edit reused the original name. | Delivered Word instead. Follow-up wrote a handout over the earlier report. |
| Gemma B | Stopped after eight failed calls including seven Python syntax errors. | Used invalid Python argument order, then called add_data on the worksheet instead of the chart and did not deliver the workbook. | Missing report. Paused. | Sent two pages under another filename. Ollama returned HTTP 500 on the edit and logged invalid tool-call arguments. No revision delivered. |

- In both Qwen workbooks only Inputs C4 changed, from 15 to 18. Both retained one chart, currency format, all three linked multiplications and SUM. Chromium downloaded the A revision from the conversation and its SHA-256 matched the authenticated file download (`fc83e711f98e7fe6b5fb77af62d0faef8c56dd3baefda101880c275f1f85d77e`).
- Both Qwen PDF revisions retained the two original pages' extracted text with one new footer only on page two. B initially generated three pages, corrected the layout and independently rendered previews. The provider received the two images on subsequent calls. The final PDF was also visually inspected.
- Qwen C and Gemma C each sent both decks. The only slide whose extracted text changed was slide three, now titled Delivery schedule. The other slides retained the budget, staffing and funding decision.
- Gemma A's PDF follow-up saved `A-Pilot2.docx` at 07:57 local time. The earlier Word link now resolved to a 157-word handout. Its later deck used that replaced file. The model had an editable workspace and links resolve to current files. A new filename in a prompt provides no write protection.
- Gemma B's submitted DOCX code had an unterminated triple-quoted string on all seven attempts. Three attempts were byte-identical. Kautuka's Narad journal recorded the generic tool failure. This is distinct from two slow Office starts where Manager logged an MCP protocol exception rejecting the legacy initialize handshake. SDK 2.5.0 normally probes discovery for five seconds before falling back. No per-probe trace was captured to prove that was the trigger.
- The local measurement relay drained one cancelled generation after the ten-minute timeout. The next workbook request waited about 145 seconds. Exclude this delay from production latency estimates.
- Windows approached its commit limit during overlapping local inference, build and emulator startup. The Gemma worker reported `std::bad_alloc`. Podman reported no Office OOM kills. The 512 MiB configured in Podman was not an independently enforced limit in this disposable WSL launch. The inspected process was in `/init.scope` with `memory.max=max`. Treat the lab as unsuitable for production memory-isolation claims.

## Browser and Android cross-check

I built the Android emulatorTest app for x86_64 and paired an API 37 emulator to the same disposable Gateway. RemoteHost used its loopback test control plane and DERP with Envoy, the real remote Gateway socket and separate device approval. This exercises local pairing and delivery, not a public tailnet or physical phone. The temporary pairing was revoked after testing.

- Chromium submitted a request for a one-page volunteer briefing. Gemma at 8,192 context wrote and shared Harbour.docx. Android showed the assistant reply and attachment. I saved the file through Android's Downloads picker.
- Android submitted a change from 9 am to 10 am and requested Harbour2.docx. The app showed progress and the reply. I saved the revised file and downloaded both documents from the conversation in Chromium. Both SHA-256 pairs matched across clients. The extracted paragraph text differed only by the requested time. The attachment row needed a horizontal swipe to reveal the new download fully.
- A browser interaction issue remains. When selecting the agent and immediately choosing New session, this test's message landed in the existing deck conversation. The browser showed an empty composer after the send. Reopening the existing thread showed both the original and the Android follow-up. This was one observed occurrence and its cause is unconfirmed.
- A diagnostic asked Gemma to raise a known Python ValueError inside Office. The journal showed “Tool execution failed.” The next provider request carried the Python traceback and the exact test string. In a separate real workbook run the next request also contained openpyxl's TypeError about an expected integer. Do not infer the model's input from the journal alone.

## Repeat and resource checks

At 8,192 tokens Gemma D used three Office calls to create the workbook. On the first two attempts it received an openpyxl TypeError and a Python syntax error in the provider payload. It then delivered the workbook in 52.8 seconds and delivered the edit in 7.8 seconds. Independent inspection found both tabs, ten formulas, styled headings, currency formatting on Summary costs and one chart. The only populated cell value that changed was Inputs C4, from 15 to 18. This is a successful repeat under different conditions. It does not isolate context size as the cause of the previous failures.

On a 31.7 GiB RAM Windows host with a 63.4 GiB commit limit, sampled commit headroom fell to about 100 MiB during overlapping jobs. During separate samples the Qwen worker reached about 25 GiB private memory, Gemma about 19 GiB, WSL across distributions about 15 GiB and the emulator about 4.5 GiB. The models ran one at a time. Do not sum these samples as simultaneous use or equate private memory with resident RAM. After unloading the test model and stopping the lab, commit headroom was about 24 GiB. Separate large model benchmarks from Android builds and emulator boot on this machine.

## Verdict

The short cross-client Word workflow and individual workbook, deck and PDF checks passed. Long reports, edit preservation and delivery were inconsistent. These results do not support a general readiness claim. No permanent model settings, personal installations or permissions were changed.
