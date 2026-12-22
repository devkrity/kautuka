# Office follow-up formatting checks

Use a fresh Kautuka conversation per model and format. Send four requests in sequence, requesting delivery in chat each time. Record the actual source filename chosen for edits. Count a save without delivery separately. Inspect the delivered file after every step because a completed run can still use an old revision or style the wrong element.

| Format | Create | Extend | Recolour | Replace |
| --- | --- | --- | --- | --- |
| Word and PDF | Explain agentic AI to high school students with Definition, Everyday example and Benefits sections | Add Safety and Ethics sections | Set all five heading colours to #1E40AF while preserving wording and body text | Rename Benefits to Upsides |
| Excel | Club expenses with Books 120, Snacks 45, Posters 35 and a formula total | Add Transport 80 and Printing 20 | Set Item and Cost header fill to #1E40AF with white text | Change Snacks to 60 |
| PowerPoint | Five slides about agentic AI for high school students with School Club on slide one | Add safety and ethics slides | Set all backgrounds including the cover to #1E40AF with white text | Change School Club to Chess Club on slide one |

Verify section counts and colours in the actual runs or PDF spans. Check both Excel formula references and cached totals of 200, 300, 300 and 315. Follow PowerPoint presentation relationships in slide order. Inspect text colours and panel fills as well as slide backgrounds. Retain tool errors even after recovery.

## Local run on 22 December 2026

The installed Office image first ended in a778 and then f2e3 after the split-panel correction. The base and shared runtime were unchanged. Ollama and the Kautuka test profiles used 40,960 tokens. The sessions used the Narad message endpoint and normal agent tools. One sequence per model and format provides regression examples, not a statistical reliability estimate.

- Qwen4 completed the four file checks for each format. During the first Word replacement it also attempted an unrelated Home Assistant turn-off call against a nonexistent name. The call failed. Home Assistant was detached for subsequent testing partway through Excel.
- Qwen3.8 passed Word, Excel and PDF. In PowerPoint all slide backgrounds changed but split panels kept inverted colours. A repeat with the panel fix passed, including all six split panels and the cover.
- Gemma4 12B made all four originals. Word and Excel additions were saved without delivery. Word replacement reused the original, losing the added sections in the delivered revision. Excel replacement produced 315. PowerPoint passed all file checks but the final replacement was not shared. PDF creation and addition passed. The PDF replacement tool was unavailable on both attempts.
- Gemma exhausted its window on Word, Excel and PDF recolouring after unavailable-tool calls. Input and output token pairs were 6,868 + 34,089, 5,686 + 35,272 and 6,143 + 34,817. Increasing the window did not resolve those failures.

The extra Qwen4 Word sequence passed with Home Assistant detached. In its PowerPoint repeat, all seven slide backgrounds and text colours passed. Three unrelated Roller requests were denied. The final replacement attempted an unavailable edit tool, then ended without a new file. The previous slide title remained intact. An additional Word creation during rerun setup was excluded from the matrix.

No previously authored files are migrated. Older PDFs keep their existing colour roles, and older split slides lack the named panel that the uniform-background option targets.
