# Inspection response replay

This experiment compares the release candidate with an isolated alternative that adds a second text block to a successful inspection. The alternative shows the writer name and source field in a call example, plus the available table selector when the inspected document has a single unambiguous target. File authoring, schemas, helper settings and prompts remain the same.

The two baseline cases are `gemma-rc-xlsx-major` and `gemma-rc-docx-external-major` on package `42e0fa92d3bbdd7e4193a65cd47a8077b5f87ccbf47394141cb4179f9497fbac`. Both ended after the six-minute stop with zero downloads. Reattach the previously downloaded bytes from `gemma-current-xlsx-small` and `gemma-current-docx-external-small` respectively. Reuse the unchanged major prompts in [the frozen prompt set](prompts.json), the normal local Gemma helper and fresh conversations. Score each submitted attempt, including rejected or incomplete writes.

A successful workbook revision must contain February 120, March 95 and April 150, a live total of 365 and an editable chart using those three records. A successful Word revision must add Kim on first aid and the supplied bad-weather instructions, retain the existing people, original heading styles, header and footer, and preserve the attached source. Verify the same authenticated bytes in chat and after reload. Record the first write's source and operation selection, tool failures, elapsed time, independent reader findings and final delivery count. A successful inspection alone does not satisfy either case.

## Observed results

With the inspection guide installed, Gemma produced the workbook in 53.71 seconds. Desktop Excel showed a live total of 365 and the correct three chart points. Gemma issued two writes, and Kautuka delivered both files. The Word revision arrived in 27.31 seconds and preserved all nine original paragraphs, the table, header and footer. The new row displayed object syntax for Kim and First Aid. Both attempts failed the frozen acceptance criteria.

After correcting Word cell rendering, an offline replay used both original tool calls and the exact original attachment. Desktop Word rendered one page with the new Kim / First Aid row and the requested bad-weather instructions. All original paragraphs retained their text and styles, and the input bytes were unchanged. The corrected replay file had SHA-256 `52bc311b9792df88af7d7d243fde048803057cd5ca41e29b177fb7170d1d7934`. This replay tests the renderer. Fresh-conversation outcomes are recorded separately in the managed ledger.

The fresh matched Gemma run on the final package passed the external Word major in 21.79 seconds. It made one authenticated revision with a native Kim / First Aid row and the requested section. The original remained unchanged. [Managed model results](managed-results.json)
