# Real Manager controls on the patched worktree

On 13 December 2026, a dedicated Fedora 44 WSL distribution ran the Gateway, Manager, CredentialsHost, UpdateService and ChannelHost from this worktree in Development mode, with separate test users, state, Unix sockets and rootless Podman storage. It used the normal Linux network hook, startup canary, package proxy and egress services. The [signed appliance](deployment.md) remained separate. This check exercised authenticated Gateway APIs directly rather than a browser.

An Ollama-compatible loopback fixture supplied deterministic tool calls through a registered provider. It did not replace Manager, runtime policies, tool execution, approval handling, storage, or download routes. These checks measure platform behavior. The model acceptance cases measure natural-language reliability and document quality separately.

## Installation and file access

A cold system import of Office package `b2d1d7720096ee241b45dfe83c45a1aeddaff504c4f7f7b1de1b508fdb42952a` took 11.178 seconds. A DOCX creation succeeded but two attempts to edit an uploaded DOCX failed. Inside the read-only bind mount the non-root tool could not traverse the sandbox workspace. The host had the expected file. The [connector container builder](../../../../src/backend/Kautuka.Manager.RuntimeContainer/Hosting/ConnectorContainerSpecBuilder.cs) now adds the sandbox's mapped supplementary group only on Linux with the authorized agent-files mount. The workload fingerprint changes so a persistent container built without the group cannot be reused for this mode.

After staging the worktree changes, the authenticated system import endpoint accepted package `ffd7fc5bf2058648185a0f994ff7c6876254740e4db1bc78acf8270fe38d9f4c` in 24.189 seconds, returned HTTP 200 and reported an update. The catalog matched its digest and listed all five tools. The first group of controls ran with Gateway `65f15f2b884dff32c6ddb96537d508998945e4d384db96279c6999af0c7b34d0` and Manager.RuntimeContainer `618bb128f271702dee07148b8f80a9435b399d16c3bdc9dc7cfef5802e8609fd`.

- The installed files-enabled process reported UID and GID 65532 with groups 0 and 65532. In the rootless namespace group 0 maps to the service account's group. Podman reported only one application bind, a read-only workspace. The kernel reported the filesystem read-only. Reading the uploaded original and 0640 generated files through 0750 directories worked. Opening either for writing without truncation failed with `EACCES`. The files retained the same hashes.
- The connector mounted no other application directory. Its secrets directory was empty. A metadata walk of readable image paths outside the workspace and kernel pseudo-filesystems found two additional group-readable paths, the image's `/root` directory and `/etc/libaudit.conf`. This observation covers the tested image. Other images can have different group-readable resources.
- The same connector under a helper with isolated context reported only group 65532 and no application mount or attachment path. Trying to edit its uploaded document produced a tool error and `run.error`. The original was intact. The missing-source case with a mount also produced a tool error and `run.error`. Neither created an output or a file card.
- Disabling the Word tool on a third helper removed it from the scripted caller's available choices. No tool call, asset or card appeared. The fixture returned ordinary text and the chat finished. This test does not judge a real model's reply when a tool is unavailable.

## Downloads and concurrent operations

For each positive control, the session asset, file-card route and replayed card after a new login returned the same bytes and filename. Anonymous requests returned 401 and the second authenticated user received 403. A separate local process reopened the downloaded files with python-docx, openpyxl, python-pptx and pypdf and checked the requested text and workbook value. This structural check is separate from visual acceptance.

| Operation | Seconds | Download SHA-256 |
| --- | ---: | --- |
| DOCX creation | 6.318 | `dd5ee3fd27f7750b4047f0b3a5779d53bf13fe0639e537f45c6eccbcaf699803` |
| XLSX creation | 8.435 | `e6ca67bdefe28ca7c952486045c7020add6741f8ad4933caa7324a31b2512188` |
| PPTX creation | 5.019 | `63074a603712f95614c238e5feb91a7970789957a14878baac590940e7f99888` |
| PDF creation | 7.203 | `3702e06f3df875d7cd34e5e0d8236110dc816604d77cdf5a072f360754ec7d91` |
| Uploaded DOCX revision | 9.062 | `c521b4a181f871584f55b526327313411ab1361a65e64867389a2b8677f90cb0` |
| DOCX after single approval | 11.781 | `c7e6c1ea03df3f6fcc3168f21d040ec678268075b6041cfce661911e3fa7b040` |
| DOCX after approve-all | 10.472 | `dce0d9f9087d7330ef230cf8d945035fc2d714bcc34fea418dc2a29ace54185a` |

The uploaded original retained SHA-256 `b2f4046a07070cd4680bac6fdedfb21d1dfb5774dc2b6fbfaa1827b267accb4b`. Its revision replaced North Pier with East Pier and preserved the assignment table.

Two users then uploaded different documents with the same filename. Both asked for the same replacement and output filename. Their tool intervals overlapped for 3.399 seconds. Each download contained its owner's distinctive text, the requested edit and no text from the other user's marker. Both original files remained intact. Downloads matched their replay and returned 401 anonymously and 403 to the other owner in both directions. The two downloads had hashes `05524da355dab8bdab48fa1f6e78e6f8c4a901457a044c0bb0d5edba202deba4` and `7842cdbb675e6f8d8babacc379ddf25170cd76fd329516e64b610d76c7437023`. The users had separate helpers bound to one system connector. This fresh deployment offered no pre-existing shared helper. [Separate fixture checks](shared-helper.md) cover one shared helper.

## Stop and approval boundaries

Denying execution and stopping the run produced one cancellation and zero files. An accepted stop while the scripted provider held the reply also produced one cancellation. After the provider delay elapsed, a fresh login still saw zero downloads or views.

Stopping immediately after the approval request exposed a separate race. The first poll saw one cancellation, then replay showed two terminals for that run. Neither path published a file. The new [notification-time tests](../../../../src/tests/Kautuka.IntegrationTests/NativeToolApprovalTests.Stop.cs) reproduced an early terminal both with and without a process-state restart. Both failed before the fix and passed after it. The [approval pause](../../../../src/backend/Kautuka.Gateway/Domain/Execution/AgentChatService.Streaming.Packed.cs) now commits while holding the same short decision lock used by stop. After the pause, its continuation owns the cancellation terminal while the first producer finishes draining.

The second deployment replaced only the Gateway with `728e357d2bf3c3f9a969ed7596b06d0849c94498ad528b6dad569b807450414e`. Installation state survived restart with the same package digest and five tools. The repeated stop at the approval request passed in 11.310 seconds. It produced one cancelled tool outcome, one cancellation terminal and no file or view. Fresh authentication and a further delayed replay confirmed that the terminal appeared exactly once. A separate positive approval succeeded in 23.099 seconds. Its DOCX reopened with the requested text and SHA-256 `95bcaa896aec4290068b5deab18c6a60202638aefa08afd7086938e8418ad173`. Anonymous and other-owner requests returned 401 and 403.

## Platform checks

The [container builder](../../../../src/tests/Kautuka.IntegrationTests/ConnectorContainerSpecBuilderTests.cs) and [materializer](../../../../src/tests/Kautuka.IntegrationTests/ViewFileMaterializerTests.cs) suites ran on Windows and in the dedicated Linux instance. Windows passed 48 of 49 cases with the Linux-specific case skipped. Linux passed 46 of 49. Two Windows junction tests were inapplicable and the synthetic user-namespace test skipped when subordinate IDs were unavailable to its standalone harness. The actual managed-container checks above verified read and write permissions using the deployed process.

After the second Gateway build, the combined Windows run covered native tool approvals, thread commands and races, run stop commands, agent execution readiness, approval continuation dispatch, connector container specifications and file materialization. In 286.075 seconds, 222 cases passed and one Linux-only case skipped. No case failed.

## Scripted advanced edits through Manager

The next eight controls used Gateway `0770711b294678f505d4783431000f8957bfa8cefe1626ca3eef80b0dae3720c`. The catalog returned Office digest `d0a2a335e98f8fb144f898947c54f4ede16fd035623baaf662c5a1f4eb1c4d3c` before and after every call. Each fresh session received the [external test files](fixtures.py) through the attachment endpoint. A registered scripted provider supplied the operations directly. This measures native editing and delivery independently of real-model tool selection. The service configuration and connector themes were left in place.

All eight first attempts ended with a single successful tool outcome and a completed run. The ten output files matched across the authenticated asset and file-card routes, including replay after logging in again. Anonymous requests returned 401 and the other user received 403. Every uploaded source and secondary attachment retained its original SHA-256. The times include upload, execution and the download checks.

| Operation | Seconds | Download SHA-256 |
| --- | ---: | --- |
| Fill Volunteer | 8.703 | `1ac94b77c8e913d9a83bcbe2930b2ff7bebdd7fb98ebfe7a90aee91c7965de9c` |
| Replace first image | 7.933 | `2ea94386a89aa72e8dca973164258af4fbd29673dfed0a5895c3c87e9dba6dbf` |
| Move Packing first and remove Draft | 6.423 | `8a46b7bd236270af5dc8ee09affb8d40542a5f2273f727edd02d246c33d12999` |
| Extract page 2 | 8.044 | `bbfc2e355ca5abc67563a9c8c7b57baebe4ca1fbc1811376cbce60ab9ddc8167` |
| Append the map | 10.753 | `1ec113fd658673cf064fa030a672da4e35b879882181f0c77ef99a0368b1938c` |
| Split, page 1 | 11.481 | `5536da3fb67a11e45051471b717979b2528ea57cda176e508e976c48bc66142f` |
| Split, page 2 | Same call | `bbfc2e355ca5abc67563a9c8c7b57baebe4ca1fbc1811376cbce60ab9ddc8167` |
| Split, page 3 | Same call | `c0187f55525a937d309e21353a3db04f6da07aa2edf011823356d7fa8347ddcf` |
| Update chart and insert a slide with speaker notes | 8.829 | `f9aab66d9c03b86178fa26f108b99cd4f90f86abdc0606750ef3e7fa8817c079` |
| Correct, remove and append sales records | 9.353 | `c41c4970ef3eef920d79be74a36b2ccc4543bae3afc4b60ee5dc7a1e4fb2264b` |

### Independent file checks

- **PDF** — pypdf reopened each output in strict mode. Poppler rendered the original and returned pages at 72 DPI. All unchanged pages matched pixel for pixel, including the reordered, extracted, merged and split pages. On the two edited pages, only the text field rectangle or photo rectangle changed. The form retained a writable Volunteer text widget with the visible value Mel Tan. The replacement used the supplied artwork at its original dimensions with slight colour variation from compression. Poppler reported a missing display font for Symbol on the source and revised files. No missing text was visible in the inspected renderings. The separate page-two extract and second split output had identical hashes.
- **PowerPoint** — desktop PowerPoint opened the downloaded deck read-only and exported every slide. The chart on the second slide kept shape ID 3 and showed May, June and July with 22, 35 and 41 bags. The embedded Excel data matched. Original slide IDs 256, 257 and 258 stayed in sequence, with native slide 259 inserted before 258. It included the sorting instruction and its own speaker note. The first and final source slides and all three original notes parts were byte-identical. The edited deck followed the deliberately plain external design.
- **Excel** — openpyxl and desktop Excel confirmed the Tickets table at A3:B6, the formula `=SUM(B4:B6)` and a recalculated total of 365. The table and chart showed February 120, March 95 and April 150. Changing April to 151 in a read-only session immediately changed the total to 366 and the final chart point to 151. Excel closed without saving, and the downloaded bytes were unchanged. The unrelated Record worksheet and workbook styles were byte-identical to the source. The chart retained the external workbook's axis settings. Its native rendering labels the months through the legend, with numerical values available in the table.
