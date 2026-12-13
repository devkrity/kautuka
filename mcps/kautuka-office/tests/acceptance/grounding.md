# Shared helper grounding trial

This report describes an experimental Gateway instruction evaluated during development. The Office release retains the shared instructions from its target branch.

## Protocol frozen before testing

Use one fresh conversation per model and format, four turns total. Run local Ollama `gemma4:12b` and `qwen3.8:latest` with the same helpers, model settings and isolated Manager setup used in the [dispatch trials](dispatch-and-recovery.md). Submit [the original prompts](prompts.json) verbatim, once each for `docx.create` and `pptx.create`, including the literal hex colors. Use no attachment, no extra wording, no theme default or enforcement, and no manual retry. Preserve in-turn tool errors, elapsed time and the first response. An unsuccessful turn remains in the denominator. Keep this trial separate from the 62-turn matrix and the Word title follow-up.

The isolated variable is the shared Gateway default `honesty` section in [HelperSetupTemplates.cs](../../../../src/backend/Kautuka.Gateway/Infrastructure/Agents/HelperSetupTemplates.cs). Use unchanged Office archive SHA-256 `57f296ba70e167158cc95cc165b016363ff99ee9ee96f4c6729f6ef276345dc4`, including its existing descriptions and schemas. Record both Gateway hashes. Earlier presentations from the 62-turn matrix used a different connector digest and provide historical context only.

## Why test this

In the earlier Qwen Word creation, the successful write included extra schedule transitions in operations 6 and 7, equipment distribution in table operation 13 and parking in operation 15. All were present in the downloaded document. In two Qwen presentation creations, the third slide body and notes added equipment instructions. In Gemma's second creation, the closing notes said a shift would start shortly. These claims appeared in the submitted text before rendering. Changing a renderer would leave the same issue in replies, actions and other formats.

## Evidence and scoring

1. Compare the effective and default honesty hashes from authenticated advanced settings. Verify the actual system instruction sent to the provider using a synthetic request or a hash-only observation. Retain no unrelated system text or private notes. Fresh runs load the current template. Existing continuations retain their saved base instructions. Preserve explicit custom wording, including saved previous defaults. If the new wording is absent, label the trial inconclusive.
2. Apply the [ordinary acceptance gates](README.md). Require a finished run, one authenticated download, matching card and reload bytes, denied anonymous and other-user access, and an independent reader inspection of all pages, slides and notes. Record file delivery, factual fidelity and overall pass separately.
3. For Word require the named audience, cleanup, meeting place, start and finish, requested supplies and an editable two-person assignment table. For PowerPoint require the named audience, three editable slides with notes, the requested colors, native chart and workbook with the exact month labels and values, and the requested meeting invitation.
4. Compare every claim and instruction, including notes and table cells, with the supplied material. Fail unsupported logistics, promises, duties, requirements or figures. Allow original visual design, headings, ordinary transitions, accurate paraphrases and directly supported observations. Review readability, hierarchy, spacing and visual interest independently. A factual but bland file still fails overall.

When a claim fails, compare the successful call fields with the downloaded XML or reader output to locate its origin. A single trial per pair cannot establish general reliability or guarantee factual accuracy.

## Gateway verification before the trials

The earlier Gateway SHA-256 was `7fb872d93253e5380f74569f5c142f449eef71d8f9e2a4c4f362e128b9763006`. The trial Gateway SHA-256 was `cfcb1b7baf73aa71552d8193f048d58e9587cb7fa17c0fb3d9374b748932d68b`. Both the Gateway and integration test project built with analyzers enabled and no warnings.

A transport regression on the isolated trial build used the settings API, a fresh helper session, the production Ollama client and an in-memory HTTP handler. It checked the exact section in serialized system messages. The new default matched SHA-256 `23e6cd5dfe3af9ac3a05cdde74fcef5ac1cdfc9a0e064e90e4f78f4aea53723e`. Explicitly saved previous wording retained `3b1e6853ef10387df22bc0811c9efc936fa0a2a5729ba880d576d078fa02e6f2`, and a custom template also passed unchanged. All three cases and 40 related prompt, resume, settings and provider tests passed. The isolated fixture omits the real Manager and model. These checks establish instruction delivery only.

## Results on the changed shared default

One of four fresh turns passed the full criteria. All four produced one downloadable file. The provider relay verified the exact revised section once in the system role on all nine Office requests. The text was absent from every user message. Nine additional zero- or one-tool requests had no system role. The relay restored the original provider after each conversation.

| Model | Word | PowerPoint |
|---|---|---|
| Gemma | Fail, 22.41 s. The requested logistics and assignments survived. The native page printed two literal backslash-n sequences, and the prose inferred attendance and staff status. | Fail, 43.40 s. A retry produced an editable deck with correct chart and palette, but the closing material introduced equipment, team leaders and new assignments. |
| Qwen | Pass, 81.86 s. Readable committee logistics, editable role table and no unsupported early-arrival requirement. The title was generic. | Fail, 75.94 s. The chart and notes were editable. The deck added gloves and a bag and omitted the requested amber colour. |

Both previous Word creations on the same connector failed. This trial establishes that a correctly delivered shared instruction can still yield unsupported factual claims in ordinary Kautuka use. One turn per model and format does not establish a causal improvement rate. Earlier decks used an archive with an equivalent PowerPoint implementation but a different digest. Those comparisons are observational.

The previous default and any custom wording explicitly saved as an override remain active on those installations. With no override, fresh conversations inherit the product change. The trial used that default and required no administrator wording edits.

On the final Gateway the separate Stop control cancelled exactly once in 3.084 s, produced zero files and disconnected the provider 2.538 s after Stop. Bulk approval produced one native Word file in 13.119 s with matching authenticated live and reloaded downloads.
