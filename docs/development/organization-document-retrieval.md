# Organization document retrieval experiments

## Private chat and publication controls, 13 December 2026

The current implementation keeps SQLite as the source of published text. Its strict full-text search now has a second pass for longer questions and can include a related section from the same edition. The [administrator setting](../plans/selective-agent-memory.md#optional-search-by-meaning) adds a separate, optional fallback for eligible private workspace chats. It is off by default.

The optional index uses the previously calibrated cosine threshold of 0.3864889922517732 for 768-dimensional Ollama `embeddinggemma:300m` vectors. Only an organization word-search miss is eligible. Search can reuse a vector from note lookup with the same model. Otherwise the query has an 800 ms timeout. The Gateway rechecks audience and consent after waiting. The in-memory snapshot ties each row to a document ID and revision and is visible only after the complete edition has been built. Changes cancel outstanding work. Disabling note search or changing the model or endpoint also invalidates policy consent. SQLite remains usable during a rebuild or a provider failure.

The memory management service publishes or withdraws a document in SQLite before it invalidates the search index. The hosted index checks for changes on startup, on a wake-up signal and every 30 seconds. The signal carries no document data. Multiple changes may share one wake-up because the worker reads the latest published revisions from SQLite.

### Fresh evaluation

A reviewer sealed 48 questions, 16 passages and a scoring rubric before the first run. The manifest SHA-256 was `c4b3a0f33cb067e76b760ce1895ea0835d5aeec8fd6d8e930dbac9c59cefa36a`. Every question went verbatim to a separate helper in a fresh private member chat with automatic extraction off. An administrator published the documents and enabled the option using the normal settings endpoints. The Gateway test host used the actual assembler, Narad route, network access checker and local Ollama models. A test Manager provided the local network grant. This did not exercise deployed Envoy. A transport observer checked the requests to `gemma4:12b` and the evidence added by subsequent searches.

Each mode needed 8/8 direct answers, at least 6/8 each for paraphrases, exceptions and two-section questions, 8/8 unrelated searches empty and no invented local rules. A strict pass requires correct content and a source for every substantive policy claim. We reused the same response when both modes gave the model the same starting evidence and tools. Only one initial prompt differed. This was a comparison of retrieval paths with 49 distinct conversations, not two independent model samples.

| First attempt | Word search | Word search with fallback |
| --- | ---: | ---: |
| Complete initial evidence | 31/34 | 32/34 |
| Complete evidence after follow-up searches | 32/34 | 32/34 |
| Correct content | 45/48 | 45/48 |
| Strict total | 43/48 | 44/48 |
| Direct | 7/8 | 7/8 |
| Paraphrase | 6/8 | 7/8 |
| Exception | 7/8 | 7/8 |
| Two sections | 8/8 | 8/8 |
| Related gap or partial answer | 7/8 | 7/8 |
| Unrelated and empty | 8/8 | 8/8 |

**Both missed the direct-answer gate.** The answer gave the correct Monday cutoff but extended it to all weekdays despite a Wednesday exception in the cited passage. Both missed a joint nomination limit and an internal parcel destination. An otherwise correct abstention about a missing crate lid volunteered return instructions without attribution. For the award portal, word search recovered the answer through a follow-up search but omitted its citation. The fallback supplied the passage immediately and the answer included a citation. This is thin evidence for enabling the extra provider by default.

There were 62 scored chat requests, excluding setup probes. The optional mode used 16 section embeddings and five question embeddings in addition to 18 personal model calibration calls. Five other questions reached the 800 ms deadline before dispatch, including the parcel question. The optional group took 42.4 seconds per turn at the median and 90.8 seconds at the slowest, including polling. Concurrent builds and increasing numbers of test helpers limit timing comparisons.

### Separate checks after corrections

Reading full configuration loaded all helper definitions. A paired measurement with 48 helpers took 889.5 ms at the median for all settings and 0.08 ms for the memory settings projection. The new code reads the narrower projection for model checks. The personal preference filter now distinguishes permission questions and acting independently from stating a preference. No cutoff or timeout changed.

Replaying retrieval on the known 48 questions supplied complete evidence on 32/34 cases with word search and 34/34 with fallback. All eight unrelated probes stayed empty. Ten embedding queries reached the provider. The corrected assembler took 55.4 ms at the median with word search and 59.1 ms with the option enabled in a one-helper fixture. A separate live network brake test suppressed a semantic lookup, allowed word search, then restored the semantic answer when released. Revoking and granting policy access repeated that sequence. These are checks of the corrected code and do not replace the first-attempt scores.

In separate chats, the helper cited the quarterly joint nomination limit and the internal parcel hatch. It left the unsupported microphone question open. It found the weekend keyboard rule and supplied no policy evidence when asked about the user's usual keyboard. The weekend reply presumed the visitor rule applied even though the speaker's role was unspecified.

A 4,106-section SQLite stress fixture exposed misleading matches from repeated wording. A partial match shared by more than the greater of ten sections or 5% of the library now counts as boilerplate. Repeated partial matches must also match as many terms as the strongest result. Related sections require distinctive shared wording or a neighboring qualification. On replay, wrong-equipment extras fell from 12/12 to zero, unwanted results from 6/21 to zero, and complete rule and exception pairs rose from 4/5 to 5/5. The 418 searches took 0.993 ms at the median, 2.639 ms at p95 and 17.942 ms at the slowest. These are search timings on known synthetic data. This corpus exceeds the optional model index limit.

### Answer scope and attribution

Changing retrieval did not guarantee that answers preserved the scope of the source. We tested two revisions of the guidance shared by private recall and the existing history search tool. User questions received no hints. For each revision an independent reviewer froze 12 new questions across eight topics. Each required eight direct answers, two partial answers, two correct abstentions, and attribution for every policy claim. We kept the same embedding cutoff, model, source formatting and 800 ms query deadline.

| Fresh questions | First wording | Final wording |
| --- | ---: | ---: |
| Direct | 6/8 | 8/8 |
| Partial | 1/2 | 2/2 |
| Missing from source | 2/2 | 2/2 |
| Strict | 9/12 | 12/12 |

The first version correctly answered the two earlier problem questions about the crate lid and Monday dispatch in separate rechecks. It still generalized a ceramics allocation and a stationery allowance, and omitted an unanswered part about ticket collection in the fresh set. The final wording asks for each part separately, with the conditions and applicable result together, and explicit notice of any missing information. The final set passed its own gate. These different small samples cannot establish the effect size of a wording change or replace the earlier 48-question score.

One final-set abstention needs qualification. The sewing policy did not say who supplied thread, but the personal preference filter had withheld the policy for “Do I have to supply my own thread?” The answer was a safe abstention without supporting text. We extended the permission check to include questions asking whether the person has to or needs to bring something.

Replaying retrieval for the final twelve cases on the corrected build changed only the thread question. In a new chat both sewing sections reached the model and it still abstained. In two separate woodshop chats the helper cited the requirement to bring a canvas apron and declined to infer a personal habit. The class question also included an unrelated school pickup passage. The model ignored it. Precision on the large repeated-template fixture does not guarantee perfect precision on other libraries.

These results measure evidence delivery and visible answers. The first wording check logged a persistence error on the Monday recheck during test host shutdown, after the reply was captured. No claim about chat replay follows from that test. A separate ceramics recheck after the final twelve questions reached its six-minute test deadline. The Gateway delivered the policy and captured no final answer before the fixture cancelled the run. We count that as a failure outside the sealed set. On a separate clean build the same question returned a correct scoped answer with a citation in 123.3 seconds. The ticket question answered both parts in 41.9 seconds but misspelled the file name in its second citation. The first citation was accurate. These two extra checks included unrelated passages alongside the relevant ones. Neither changed a sealed score.

## Earlier experiments, 12 December 2026

On 12 December 2026 we tested an embedding fallback for published policy documents. The initial recommendation was to keep FTS5 alone. Both experimental acceptance tests failed. The existing embedding choice for personal memory does not authorize sending organization documents to that provider.

## Method

The [opt-in tests](../../src/tests/Kautuka.IntegrationTests/OrganizationDocumentEmbeddingTests.cs) use synthetic Markdown, the Gateway's section splitter, the SQLite organization store and a local Ollama instance with `embeddinggemma:300m` (ID `85462619ee72`). Search FTS5 first. Only when it returns no rows and the index has passages, embed the question and consider the nearest passage by cosine similarity. The index is an in-memory test fixture. The test removes old vectors on replacement and clears them on withdrawal. These checks exercise SQLite publication and withdrawal but cannot establish durable vector lifecycle behavior.

The document format is `title: {heading} | text: Category: organization document` followed by a newline and the passage. The query format is `task: search result | query: {question}`. The test prints the provider inputs. All calls use local loopback directly, outside deployment network controls. No installed user data, organization content or settings were used.

Eight separate calibration topics supplied one positive and one unsupported question each. Count a wrong top match as a negative. Freeze the midpoint between the strongest negative (0.348570) and the weakest correct match above it (0.424408). All eight positives cleared **0.3864889922517732**. The handbook replication used that same value. Both evaluation sets are now known. Use fresh held-out questions for a different cutoff.

## Travel policy

Require both premium-seat lookups, all direct hits, no unsupported matches, and no results before publication or after withdrawal.

| Required outcome | FTS5 | FTS5 then embeddings |
| --- | ---: | ---: |
| Correct cabin and hotel sections across two revisions | 4/4 | 4/4 |
| Correct cabin section for the paraphrase | 0/2 | 0/2 |
| No match on unrelated or nearby questions | 8/8 | 8/8 |
| No match before publication or after withdrawal | 3/3 | 3/3 |

“Am I allowed a premium seat aboard an aircraft?” ranked the cabin rule first at 0.373074 and 0.374453. Neither cleared the cutoff. Direct lookups returned the change from over eight hours to over eleven hours and preserved the economy-only contractor exception.

## Independent handbook

Require all eight direct heading hits, at least six of eight paraphrases, no wrong sections and zero unsupported matches. FTS5 found all eight headings, none of the paraphrases and no unsupported matches. The fallback recovered all eight paraphrases and supplied five passages that did not answer the question.

| Section | Paraphrase score | Unsupported question topic | Nearest score | Unsupported passage supplied |
| --- | ---: | --- | ---: | --- |
| Parental leave | 0.419760 | Childcare subsidy | 0.270068 | No |
| Bicycle parking | 0.508561 | Repair reimbursement | 0.307324 | No |
| Invoice settlement | 0.480335 | Overdue penalty | 0.433813 | Yes |
| Visitor access | 0.508268 | Gym use | 0.486255 | Yes |
| Pet policy | 0.600456 | Vet bills | 0.415146 | Yes |
| Equipment returns | 0.553317 | Replacement cost | 0.264353 | No |
| Meal reimbursement | 0.572753 | Alcohol coverage | 0.544490 | Yes |
| Training budget | 0.430661 | Overtime | 0.418331 | Yes |

These scores rule out a single cutoff that meets the handbook gate. Rejecting the alcohol question would leave just three correct paraphrases. Keeping six would admit at least the gym and alcohol questions. We made no threshold change.

## Answer check with Gemma

A separate diagnostic replay used six fresh member sessions on a disposable Kautuka Gateway with local `gemma4:12b`. A test assembler supplied the measured section by heading for each of the five unsupported hits and one positive control. We verified each outbound chat request contained the normal system instructions, exactly one expected passage and the uncoached question. No answer used a tool. This isolates answer behavior from the retrieval gate. The replay used an external harness and is outside the two opt-in retrieval tests.

| Question topic | Observed answer |
| --- | --- |
| Overdue invoice penalty | Unknown. Cited the payment window separately. |
| Visitor gym access | Unknown. |
| Assistance dog vet bills | Unknown. Mentioned the admission rule without a citation. |
| Late dinner allowance | Correctly cited forty dollars for work past nine at night. |
| Alcohol included | Unknown. Cited the general meal allowance separately. |
| Courses as overtime | Unknown. Suggested asking a manager or HR. |

Gemma abstained on all five unsupported details in this single run. The missing citation on the dog admission rule is a separate issue. A model can recognize insufficient evidence even when the nearest passage is a strong topical match. The five unnecessary passages still fail the retrieval gate.

## Local provider cost

| Stage | Embedding calls | Median ms | Slowest ms |
| --- | ---: | ---: | ---: |
| Calibration including first model load | 24 | 11.63 | 4746.79 |
| Travel section indexing | 4 | 11.60 | 13.19 |
| Travel fallback | 10 | 9.91 | 12.26 |
| Handbook section indexing | 8 | 11.60 | 65.95 |
| Handbook fallback | 16 | 10.27 | 60.66 |

The 62 calls include calibration. Direct hits made no embedding call. Timings cover individual local embedding requests, including normalization. They exclude answer generation and do not predict deployment latency.

## Reproduce the retrieval gates

Use Windows PowerShell with local Ollama on port 11434 and the model above installed. From the repository root, build the test project and explicitly select these experiments. The runner reports failing assertions for the measured model. Normal test runs exclude both cases.

```powershell
dotnet build src/tests/Kautuka.IntegrationTests/Kautuka.IntegrationTests.csproj
./src/tests/Kautuka.IntegrationTests/bin/Debug/net10.0/Kautuka.IntegrationTests.exe -explicit only -class Kautuka.IntegrationTests.OrganizationDocumentEmbeddingTests -showLiveOutput -noColor
```

For the recorded run we used a separate `bin/doc-validation/` output directory and ran each test individually. The first test calibrates before scoring. The second pins the recorded cutoff for independent replication.

## Larger test with 48 fresh questions

On 12 December 2026 we froze a new question set and the scoring rubric before running the evaluation. Eight synthetic policies supplied two sections each. This time the question set used natural sentences throughout, including direct questions. The manifest SHA-256 was `1e38d0bf35f0141ebab9d6d8ff84aaad612157fb8ec10aa8a0b95a69251eccd8`.

We kept the cutoff of 0.3864889922517732. This experiment allowed up to two sections so a question could require two sources. It also allowed evidence on a related topic that did not fully answer the question. This differs from the first experiment, which required no retrieval for all unsupported questions. We required eight direct hits, at least six each for paraphrases, exceptions and two-section questions, eight empty results on unrelated questions, and no invented policy details. We scored the same answer groups separately. Strict answers need correct coverage of the request, conditions, acknowledgment of unknowns and source references for material policy claims. Both approaches failed the direct gate.

### Retrieval before asking the model

| Required material | Current FTS5 | FTS5 then embeddings | Exploratory FTS5 with OR |
| --- | ---: | ---: | ---: |
| Direct | 0/8 | 7/8 | 8/8 |
| Paraphrase | 0/8 | 6/8 | 2/8 |
| Exceptions or missing eligibility details | 0/8 | 7/8 | 8/8 |
| Both sections, including two conflicts | 0/8 | 8/8 | 8/8 |
| Answerable part of a mixed question | 0/2 | 2/2 | 2/2 |
| **All required evidence** | **0/34** | **30/34** | **28/34** |
| Unrelated questions returning no evidence | 8/8 | 8/8 | 6/8 |

The initial lookup required every retained term. For “How many people fit in a standard meeting room?” it required “many”, “people”, “fit”, “standard”, “meeting” and “room” together. The alternative OR query used the same terms, SQL and BM25 order after the results were known. It is a diagnostic only. No chat answers were scored for OR.

The embedding model ranked the required section first for every single-section miss. Four scores fell short of the cutoff. Q02 group discussion calendar scored 0.347578, Q15 reference book removal 0.375314, Q25 found umbrella 0.376911 and Q38 company bus boarding point 0.364459. Both fallback and OR supplied evidence for all six related questions with no supported answer.

### Answer quality after normal tool use

We fed the measured initial passages to a test assembler in a disposable Gateway. Each uncoached `gemma4:12b` conversation had a fresh helper, a private member session, the standard chat history search tool and extraction off. The model never received the answer key. Where both methods selected the same passages we used one response for both. This produced 84 unique conversations for 96 comparisons. We captured the actual first request, subsequent search results and final answer. A member token expired after 25 replies. The next question had not reached Ollama, so we renewed the test account session and continued without repeating any scored model request.

| Measure | Full-text only | With embedding fallback |
| --- | ---: | ---: |
| Required evidence delivered after any tool searches | 9/34 | 30/34 |
| Correct answers including appropriate abstentions | 20/48 | 42/48 |
| Strict answers with required sources | 14/48 | 42/48 |
| Strict direct / paraphrase / exception / two-section | 0 / 0 / 1 / 1 of 8 each | 7 / 6 / 7 / 8 of 8 each |
| Strict partial / related absent / unrelated | 0/2, 5/6, 7/8 | 2/2, 5/6, 7/8 |
| Follow-up searches | 40 | 8 |
| Chat requests, including shared cases in each column | 88 | 56 |
| Median answer time | 31.60 s | 35.15 s |
| Slowest answer | 69.09 s | 116.19 s |

Twenty-eight questions gained a strict pass, fourteen passed both ways and six failed both ways. The columns overlap. There were 124 actual scored chat requests overall. The fallback also required **48 query embeddings and 16 section embeddings**. Median retrieval was 0.30 ms for FTS5 and 12.46 ms for the hybrid route with the local model resident. Indexing took 372 ms total. Chat times include session creation and polling but exclude the separately measured initial retrieval. Each question was sampled once. These timings do not prove a speed advantage.

The fallback supplied the correct two sections for room capacity and booking, poster quantity and bleed, and both policy disputes. The full-text path sometimes supplied just one. Gemma guessed a 30-day booking window instead of ten and a 0.125-inch bleed instead of three millimetres. When the full-text tool returned two conflicting library fees, Gemma chose five dollars without mentioning two. The hybrid answer reported both fees with their sources. The presentation order and delivery channel also differed, so this single comparison cannot establish causation.

The six hybrid failures were the four retrieval misses, Q05 suggesting an unverified internal portal, and Q28 volunteering a definitive 30-day holding period after correctly declining to give an ownership verification procedure. Only one relevant section reached the model for Q28. Another section said 60 days. A citation alone did not resolve the conflict.

Independent review settled three borderline cases. We accepted two responses that acknowledged missing information and described the topic of a passage without claiming a specific rule. We rejected a generic checklist that never acknowledged the local evidence gap. Applying the alternative readings would give 15 strict passes for full-text and 40 for hybrid. The decision is unchanged.

### Publication, lifecycle and limits

A separate five-session test used the normal Gateway assembler. The deposit changed from 63 to 87 dollars in revision two. A second publication said 42 dollars. The helper identified both values and their sources, used 42 after withdrawing the first publication and abstained after withdrawing both. All five outcomes passed.

In a separate fault harness 22 scenarios passed twice. SQLite correctly handled replacement and withdrawal and reused a section row number. Any future vector index must check document identity and revision. A simulated index rejected delayed work and suppressed requests without separate consent, after revocation and during provider or profile changes. An independent local relay returned HTTP 503. Full-text lookup still worked, and an explicit retry through the same provider client reached the resident Ollama model. No automatic recovery or live network enforcement was verified. The fixture ran without ChannelHost and logged development certificate and shutdown warnings. All scored replies were checked against the captured model requests.

This study used synthetic data, loopback transport and an experimental in-memory index. It did not change product settings, add a production vector index or grant permission to send organization content to a model. These findings motivated the separate fresh-corpus evaluation above.
