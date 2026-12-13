# Workbook performance and package inventory

On 13 December 2026 the archived connector created a two-column workbook with a native Excel table, formula-backed total and editable chart. Two concurrent renderer calls then changed the same record in the same source bytes to different values. An independent openpyxl reader verified each total and chart cache; the two outputs were distinct and the original SHA-256 stayed constant. Measurements are single observations on the Windows test host using the Python environment from the checkout. Times exclude installation, model inference, Gateway delivery and desktop rendering.

| Data rows | XLSX bytes | Creation | Revision A | Revision B |
| ---: | ---: | ---: | ---: | ---: |
| 3 | 8,565 | 0.007 s | 0.004 s | 0.004 s |
| 500 | 19,019 | 0.028 s | 0.034 s | 0.034 s |
| 2,500 | 71,450 | 0.121 s | 0.156 s | 0.156 s |

The package SHA-256 is `ffd7fc5bf2058648185a0f994ff7c6876254740e4db1bc78acf8270fe38d9f4c`. Its 21 entries total 453,926 uncompressed bytes. All 35 runtime dependencies listed in the package review match a lockfile version and a section in THIRD_PARTY_NOTICES.txt. The archive also includes Kautuka's LICENSE and NOTICE. The archive inventory consists of Python source, metadata, notices and documentation. Managed installation obtains the wheels through the package proxy. Redistributing a populated image would require an additional review of the actual image's native components. The upstream spreadsheet writer requires preservation of its BSD-2-Clause notice. [Dependency and notice review](../../THIRD_PARTY.md) · [XlsxWriter license](https://xlsxwriter.readthedocs.io/license.html) · [Mozilla MPL guidance](https://www.mozilla.org/en-US/MPL/2.0/FAQ/)

## Desktop Excel and chat timing

On the earlier Qwen workbook package `30f62d57b808b6cc9c41308001520a7512e33021c5a2baaff58a9c451571eb07`, all six authenticated downloads opened in desktop Excel. The third check column describes the unchanged source workbook for the second-round edits. Every case included an in-memory change to confirm that Excel independently recalculated the total and updated the chart series.

| Stage | Round 1 | Round 2 | Native check |
| --- | ---: | ---: | --- |
| Create | 61.092 s | 44.847 s | Both returned 285, then 286 after an input increment |
| Small edit | 54.114 s | 51.579 s | Both returned 295, then 296; external record sheet and styles preserved |
| Major edit | 94.884 s | 233.085 s | Both returned 365, then 366; February–April series, unrelated sheet and inherited pagination preserved |

The earlier Gemma workbook package `30d841bab4e8aca40c54d07acb6c2c9cc4818b0b1685d03386a356dbfc4fe84a` produced the first-round creation in 56.895 s after an initial tool error, then completed the small edit in 19.911 s. Both actual downloads retained the administrator's theme. They rendered on one readable page each, with a table beside a native chart. Excel recalculated 285 to 286 and 295 to 296 after an input increment. The first major edit produced no file. These timings are complete chat turns on the isolated Gateway and differ from the direct renderer timings above.

The prescribed corpus asks for recorded time. It specifies no latency threshold. This sample establishes neither maximum throughput nor deployment latency for other workbooks or hosts. Direct concurrent calls exercise shared immutable source bytes, whereas authenticated concurrent ownership and isolation were exercised separately. [Two-user checks](shared-helper.md) · [Deployment scope](deployment.md)

## Managed workbook creation

The first managed Gemma XLSX creation on the nested package reached the 360-second deadline with no tool call and no file. A fresh conversation using the same ordinary prompt and administrator theme on compact package `1732e831ba943923c0ea7061b66a18f9faf7722e271ab94957de5cd3f0e908a1` delivered one file in 37.06 s. Its live and reloaded downloads matched SHA-256 `9d6e2d4c3e143e07a383cbc6d7b2c1f7a4974cf8a0ce90254801c19b721e718a`.

Desktop Excel opened the downloaded workbook with an editable table and chart. January to March showed 80, 110 and 95 and the formula total was 285. Changing 80 to 81 in memory updated the total to 286 and the chart to 81, 110 and 95. The printed sheet was readable on one landscape page. The title, total, table and chart used the administrator palette without overlap or clipping. The sheet title was the generic “Ticket Sales”; the filename identified the River Club fundraiser. This is one observed success on the compact package.

On the subsequent package `c0204354` (digest prefix), Gemma produced a fresh workbook in 23.01 s and a February correction in 29.03 s. Both passed authenticated download and reload, native Excel and visual checks. The corrected workbook recalculated 295 to 296 and updated its chart after an input increment. The creation returned the default table name Data1. A separate regression covers explicit table names.

The substantive edit of that workbook failed. Gemma inspected the right attachment, then issued three invalid writes using cross-format operation names and the unsupported row field. The session ended in cancellation at 362.45 s with no file. A direct replay of the recorded inputs reproduced the three rejections on the exact source bytes. A diagnostic edit with the two documented operations on those same bytes produced the expected total of 365 and February–April chart data. The diagnostic is excluded from the managed score. The external-source small edit also ended in cancellation at 362.36 s without a downloadable workbook.

On candidate `42e0fa92` (digest prefix), the managed Qwen workbook creation delivered one authenticated file in 49.17 s. Excel reopened the native table, chart and formula. The three values were 80, 110 and 95; changing the first value to 81 updated the chart and moved the total from 285 to 286. The admin-branded single-page layout kept all labels and cells visible. The corresponding Gemma major edit, using the previous 295-total workbook, ended in cancellation without a file after 362.48 s.

A fresh managed Gemma edit of the externally authored Excel fixture on that candidate delivered the February correction in 53.21 s. Excel independently recalculated 295 to 296 and updated the chart series. The revised archive changed only the first worksheet and chart parts. The other sheet, styles and original print pagination were preserved. The subsequent substantive edit used the exact downloaded revision, received two tool errors and ended without a file in 21.38 s.

A subsequent fresh Gemma retry, recorded as `gemma-rc-zero-xlsx-major`, produced the substantive revision of the Kautuka-created workbook in 79.87 s. The real download retained its native table and chart with February 120, March 95 and April 150. Desktop Excel recalculated 365 to 366 after increasing February to 121 and updated the series to 121, 95 and 150. The source workbook remained intact. This successful retry is recorded separately from both failed attempts above.
