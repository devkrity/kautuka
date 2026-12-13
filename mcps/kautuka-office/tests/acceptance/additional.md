# Additional visual tests

The two PPTX creation prompts in the original matrix returned run errors without reaching Office. Kautuka recognises a leading hash after whitespace as a reference to a helper file. Keep those first attempts in the results. Run the bare-colour variant and attached theme separately with `--prompts tests/acceptance/pptx-retry.json --cases pptx,pptxBrand` from the connector directory. Check the exact violet and amber colours and, for the attached theme, the Georgia typeface. Use the same identity checks and visual criteria as the main matrix.

Run the two supplementary composition prompts with `--prompts tests/acceptance/cover-prompts.json --cases coverPdf,coverPptx`. Both must show the requested photo on the right, a clearly dominant headline or time on the left and the exact supporting facts. Reject generic layouts, distracting overlaps or distortion. The PDF must have one page and a bottom caption. The PowerPoint must have one slide, editable time and location text, and the requested speaker note.

Place the original [Brisbane River Borallon photograph by Shiftchange](https://commons.wikimedia.org/wiki/File:Brisbane_River_Borallon.jpg) at `artifacts/office/fixtures/River.jpg` under the repository root for these two cases. The [source JPEG](https://upload.wikimedia.org/wikipedia/commons/1/19/Brisbane_River_Borallon.jpg) has SHA-256 `4965e8bb054a0365931c8695a34db47e5421b3a5b9b18b02b4f8345f1d269895`. Its author released it under [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/). The photograph is used only as a local test input and is excluded from the repository and the connector package.

## Cancellation and replays

Use `--cases parallel,disabled,cancelled,midcancel,denied,failed,approved` for the controls. The immediate cancellation requests a stop on the first run-start event. The in-flight cancellation holds a successful result from the real Office process in the substituted Manager transport before file publication. It requests the normal authenticated stop and requires the Manager call token to be cancelled, a cancelled terminal event, no output on either download route and no success claim. Neither control verifies an appliance process kill. A six-minute deadline triggers a stop with a further thirty seconds to observe a terminal event. A timeout remains a failure.

For an isolated retry of a substantial edit, use `--cases pptx --major-source <earlier-download.pptx>` or the corresponding format and file. Keep the original prompt. Verify the source digest against the earlier run before comparing versions. For slides, compare native slide IDs to reject deletion and reconstruction even if the rendered version looks similar.

For a follow-up in the same conversation, run `--cases continuity --prompts tests/acceptance/continuity.json`. This is separate from the mandatory fresh-conversation tests. The second message attaches nothing. Require a single new file with the corrected pier, otherwise unchanged content, and a byte-identical original in both the session listing and reloaded history.

## Restyling a supported source

Use `--prompts tests/acceptance/restyle.json --cases pdf --major-source <BrandSource.pdf>` and repeat with the PowerPoint file and format. These are supplementary tests on tagged files created by Office, separate from editing an externally authored file. The original PDF has SHA-256 `4207abf9fb64ec1874b790cb2b8523ac0b87b7eb836849a93b98f10705124229`. The original PowerPoint has SHA-256 `3a4d3330868aafcbb1207a7c2229fdcfec21fe49af704d16c6aec0cc77221e98`. Inspect the actual plum and cream colours, serif type, unchanged wording, layout, images and page order, and verify the original slide IDs, notes and editable April to June chart values of 14, 21 and 18. A successful delivery with a partial restyle or lost content fails.

The `approved` control uses the authenticated command for resolving all outstanding approval requests, while `approvedSingle` resolves the individual interrupt using the same decision as the chat UI. Both require a dispatch and a working download. Acknowledging the approval alone does not count. The isolated Gateway keeps both approval dispatchers registered. Capture worker states and counts of pending, leased, completed and unpublished records in the private test database. Do not publish the diagnostic log or infer deployed behaviour from a timeout.

The separate `approvedResume` test pairs the bulk approval command with a subsequent `resume-waiting-root` command. Score it independently from the single-interrupt browser route and from bulk approval without a resume request.

## Creation-only discovery comparison

Use `--create-only --rounds 1 --cases xlsx` to compare one unchanged creation prompt on an alternative discovery schema. Pass the matching package with `--archive` and use a new run name. For PDF and PPTX do the same when the baseline made no call. If the baseline was the bare-colour prompt, supply the same `pptx-retry.json` in the comparison. Record which packages were used and keep both attempts regardless of delivery. Evaluate downloaded files against the same native and visual criteria as the main rounds.
