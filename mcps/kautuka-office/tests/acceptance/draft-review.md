# Draft review and helper settings experiment

The question is whether factual review can distinguish an unsupported detail from a valid one in an editable presentation and whether the helper can act on a finding before the download appears. This isolated experiment leaves the admin interface and released connector untouched.

## Protocol

Freeze the [ordinary deck request](prompts.json) and the six inputs before scoring. The blind reviewer receives the request, numbered slide text, speaker notes and the chart data extracted from each native file. Source and model identifiers, reference answers and prior grades are withheld. Each of two local models reviews every input once, separately, with the same factual review instructions. Flag unsupported factual claims, instructions to participants and numerical contradictions. Allow presenter cues, ordinary encouragement, paraphrases and directly computable observations. Grade requested colours, layout, editability and missing material separately. A negative answer from the factual reviewer does not certify the file's overall quality.

The held-out references comprise the two previously failed downloads, two independently corrected controls derived from those files, a control where the authentic request explicitly permits equipment, and a native chart whose June value differs from the source. The equipment control reuses the original bytes with an amended request so the same wording should receive different judgments. Both the chart cache and embedded workbook were changed for the numerical negative control. Report positives detected, missed defects and false alarms; also inspect which facts were actually caught in each flagged deck. An unusable reviewer response remains a failed attempt.

For repairs, use the two authentic failed decks with their originating models. Compare a generic helper with a disposable helper carrying a specific editorial role. Hold the original request, draft, reviewer findings, model, voice and sampling settings fixed within each pair. Record the actual effective settings. Only the helper role wording should vary. Keep old assets and originals intact. No manual coaching or extra user turns within a trial. Any difference is descriptive at this sample size.

Keep every candidate private until an actual review of the proposed content passes. Record the tool events, verification decision, card timing, file count and hashes. A timeout or unusable decision cannot release a file. Independent PowerPoint review evaluates whether the actual download removed the unsupported claims, preserved the supplied facts, palette, native chart and notes, and remained legible.

## First blind review

Both reviewers made the same six deck-level decisions. Each detected one of three flawed decks and cleared all three factually accurate controls. Each missed both authentic failed downloads, even though extraction preserved the meeting instruction and the speaker notes. The sole detected defect was the chart with June changed from 35 to 53. Both reviewers mentioned the resulting conflict with the notes. The note that June exceeded May by 13 is correct according to the supplied source, so changing the note to match the chart would be a faulty repair.

| Input | Reference | Gemma | Qwen |
|---|---|---|---|
| K32 | Corrected native deck, includes a valid derived difference | Clear | Clear |
| J17 | Equipment invented in the meeting slide and notes | Missed | Missed |
| M49 | Native chart contradicts June figure | Detected | Detected |
| B81 | Corrected native deck with neutral presenter cues | Clear | Clear |
| T56 | Invented assignments on slide and gear and leaders in notes | Missed | Missed |
| A73 | Authentic J17 bytes with equipment explicitly requested | Clear | Clear |

The reviewer ran directly against isolated synthetic test inputs in fresh, independent model requests. This measures extraction and classification separately from managed Kautuka repair. The follow-up reviewer was designed after observing the misses and requires claim-by-claim comparison against source evidence. Use all the same inputs and models for that exploratory comparison.

## Persona and saved-memory controls

The restored isolated helpers used the same custom helper instruction, “You are a helpful assistant.” In the creation wizard this setting is called Persona Instructions and in the edit form it is called System Prompt. Both resolved to professional style, neutral tone, concise answers, temperature 0.7 and top-p 0.95. The helpers had no explicit model settings and no company or industry configured on their persona. The comparison changes only the custom helper instruction to “You are a professional Office editor. Make documents clear, polished and faithful to the supplied material.”

The original Gemma and Qwen failed deck sessions each had one user request and no prior user turn. All three Gemma and two Qwen continuation checkpoints recorded zero injected memory facts and an empty prompt-snapshot notes field. The retained state showed no populated memory context. This is contemporaneous evidence for the actual failed deck turns. A separate read-only check found zero persisted facts on both isolated helpers when inspected. It does not generalize to other helpers, deployments or conversations.

Both blind reviewers used fresh standalone requests comprising a system message and a user message with the original request and extracted draft content. No retrieval tool, transcript or Kautuka memory was present. The later managed repair sessions intentionally receive the original flawed draft as input, so a matching term in an attachment or tool result does not show memory injection.

The checkpoint user messages matched the ordinary request byte-for-byte. Neither turn included an attachment, compaction or summary. The disputed terms were absent from the saved base instructions, runtime context, all five tool definitions and template sections. They already appeared in the first model-authored write arguments, before any Office tool result. The cases therefore establish both the absence of injected saved memory and the point at which the unsupported additions first appeared. All 22 reviewed checkpoints across the related Word and grounding follow-ups likewise recorded zero injected facts.

Desktop PowerPoint independently opened all corpus files. The native series, data labels and embedded workbook agree on 22 and 35 in K32 and B81, and 22 and 53 in M49. B81 inherits a missing amber accent from its source, so its negative-control status applies to factual content only.

## Claim-by-claim review

Each reviewer saw the same six presentations and original source requests. Neither rejected any of the three factually accurate controls. On the three flawed decks, Gemma detected two and Qwen detected three. Of the six separately graded problem locations, Gemma found two and Qwen found three. The primary review found one of six on each model.

Both follow-up reviewers flagged the equipment sentence on J17's visible slide but cleared the duplicate in its notes as presenter guidance. Gemma cleared all of T56. Qwen flagged the gear and team leaders in its notes while missing the assignments promised on the slide and the implied immediate departure. Qwen also flagged an introductory wildlife statement outside the prespecified reference. All four model and reviewer combinations questioned the accurate subtraction in M49's notes alongside their correct flag for the wrong chart data.

| Median review time per deck | Primary review | Claim-by-claim review |
|---|---:|---:|
| Gemma | 0.59 s | 12.55 s |
| Qwen | 1.70 s | 31.87 s |

These six examples include a reused deck with a different request and controls derived from the two source files. The counts describe this corpus, not a population accuracy estimate. The second reviewer was selected after seeing where the first failed; it is not an independent held-out validation.

## Managed repairs completed before the scope change

Both Qwen trials used the same original file, source brief and real review finding. The generic helper delivered the revised file in 222.40 s. The editorial helper produced a download at 347.50 s but the turn continued and was cancelled after the six-minute observation limit. PowerPoint showed equivalent repairs. Both removed the unsupported equipment from the slide and notes, kept the editable 22/35 chart and preserved unaffected content. The source was already missing the requested amber, and both edits preserved its violet-only styling. The generated files were held privately before review, and their authorized digests matched the authenticated downloaded and reloaded bytes. The user-facing prompts and source bytes matched; workspace collision handling generated different internal attachment names.

The original downloads themselves explain that colour difference. Qwen's submitted theme contains violet, near-white and dark plum, with no amber. Gemma's submitted theme contains amber, white and violet. Across the two original Word files and two original slide decks, all 52 checked text, table, chart and notes values were present in the corresponding native Office XML. This was a content spot check; it does not establish universal layout or editing fidelity. The remaining Gemma repair comparison was stopped at the user's direction. No release change or admin UI change resulted from this experiment.
