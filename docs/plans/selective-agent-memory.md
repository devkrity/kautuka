# Selective agent memory

**Status:** Active

**Owner:** Product architecture

**Activation condition:** Compare each recall change against the labelled fixture before enabling it in the release. The first-release measurements below are historical; the follow-up adds explicit saves, individual claim matching and optional semantic recall.

Implementation baseline: c62deb6, 4 December 2026.

### Saving a detail after a lookup

An owner can ask the helper to remember a detail from its last answer. The helper checks the visible answer against completed tool results for that turn. If several details match, the owner chooses which one to save. The Memories page shows the source and observation date so the owner can review, correct, or delete the note.

## Updating a fact in conversation

With automatic extraction enabled, a helper can save an ordinary statement such as “Nia drives.” If the owner later says “Nia takes the bus now,” the helper can update Nia’s existing fact while keeping the driving statement, its original quote, and its source chat in revision history. A separate fact about the owner’s travel stays intact. When “she” has no identifiable subject, the extractor skips that assertion.

Extraction runs after the chat turn in a short-lived worker. Gateway supplies candidate facts scoped to the same helper and owner, handles the authorized model call, and checks the proposed replacement against the current SQLite row. The write transaction records the revision and a job receipt together so replaying a completed job cannot apply the change twice.

## Recall across chats with the same helper

In a private chat with history enabled, the helper can use relevant saved facts and excerpts from the owner's retained chats. A question about an earlier state can also bring in the previous value, labeled with its replacement date. A follow-up such as “What about me?” uses the previous question to identify the topic and looks for a fact about the owner.

The helper can use `search_past_chats` to try different search terms. When chat retention removes the original message, an active saved fact can still answer the question. The tool identifies that result as a saved note. Deleting the note removes it from saved-fact search.

## Choosing which memories a helper can use

Select a helper in **Memories**. The **Manage my memory settings** link in the helper editor opens the same page in a new tab. Changes to sharing and personal access save automatically for the signed-in account, even on a system helper. **Save changes** and **Cancel** in the helper editor apply only to the helper configuration.

| Setting | Default | Effect |
| --- | --- | --- |
| **Use my personal memories** | On | This helper can use relevant personal copies in private chats. |
| **Share memories with other helpers** | Off | Other helpers that accept shared notes can look up this account's current and future saved notes from this helper. |
| **Use memories from other helpers** | Off | This helper can look up relevant notes from sharing helpers and messages in individually shared chats. |

For example, turn on sharing on North and turn on receiving on South. South can now use North's notes. North still cannot use South's notes unless you enable the reverse direction. Both helpers must be enabled, accessible to the same account and have history on. Cross-helper recall is limited to private replies. A channel, workflow or delegated run cannot request it.

Each lookup checks the settings again. After North saves a correction, South can use the new value. The lookup gives South the current note without its source quote, original chat or past versions. South does not save a copy or gain the ability to share North's note onward. Turning off either switch stops future lookups of those notes. Deleting the source helper also ends access. Earlier replies remain visible in their chats and can appear in context when those chats resume.

Upgrading retires individual note grants. The notes stay with their original helpers. The owner must explicitly enable sharing to make the full set available. Existing chat grants remain stored and take effect again when a receiving helper opts in.

## Sharing a retained chat

In **Memories**, expand a conversation and select **Share this chat with other helpers**. Receiving helpers can search the owner's past and future messages in that chat while those messages are retained. Assistant replies, tool output and other conversations stay outside the grant. Chat grants work independently of outgoing note sharing. To stop both routes from a source, turn off note sharing and revoke any chat grants. Turning off **Use memories from other helpers** on the receiving helper blocks both routes there.

## Personal memories

In **Memories**, select a helper and choose **Save a personal copy** on one note. The owner keeps this snapshot even after deleting that helper. Ordinary extraction continues to write to the original helper. Edit the snapshot in **Personal memories** to change it. A matching personal copy takes precedence over the corresponding shared note.

Removing a personal copy stops future lookups through that copy. The original note, separately shared evidence and earlier replies remain available under their own permissions.

Gateway stores the owner ID, a stable derived ID, title, content, category, subject and timestamps in the registry. No helper database, session or original quote is needed to retrieve a personal note. A version check rejects stale saves and edits. The same private audience checks apply to automatic recall and the chat search tool. FTS5 indexes the current text. Deleting the account cascades to its personal notes.

With automatic extraction on, a direct save such as “Remember that my favourite colour is lavender” can be corrected by a later first-person statement about the same preference. This path requires a single matching attribute and verified owner evidence. A relative's preference cannot replace it. Other direct notes can be changed manually in **Memories**.

## Organization knowledge

An administrator can publish short reference notes in **Settings → Organization → Organization knowledge**. Use a separate note for each topic, such as visitor badge returns. The title can contain up to 120 characters and the details up to 2,000. Everyone signed in to this installation can receive relevant details through their helpers, including through the helper's model provider. Keep secrets and personal details out.

Only administrators can list, publish, edit or delete notes. Changing a note checks its revision so an older browser tab cannot undo a correction. The registry indexes the current title and details with SQLite FTS5. A relevant private chat with history enabled can receive a dated excerpt, whether or not the helper shares memories or uses personal notes. Both automatic recall and chat search check the current publication. Matching uses words and their stems, so a paraphrase can miss. Use **Facts** for short notes and **Policy documents** for longer reference material.

A publication provides reference material. It cannot grant permission or establish an individual's preferences. Editing or deleting a publication affects future lookups. It leaves earlier replies, independently saved evidence and the context of runs paused for approval intact.

### Policy documents

In **Settings → Organization → Policy documents**, choose a file and publish it for everyone signed in. Markdown and plain text must use UTF-8. For DOCX and text-based PDF, enable **Document Ingestion** under **Settings → Advanced** and configure the internal parser. The upload limit is 2 MiB. The Gateway keeps extracted passages and publication metadata, discarding the original file. Check the source before publishing, particularly for tables, scanned pages and complex layouts.

A document has a stable ID and a revision number. Replace an existing document to update its passages. Uploading another copy as a new publication creates a separate source. A failed, cancelled or stale replacement keeps the previous publication available. Withdrawal removes indexed passages. Past answers and independently saved information remain.

In a private workspace chat, the helper can find passages by their words. SQLite first tries all significant words together. For a longer question with no match it tries sections containing at least two search terms and discounts repeated wording. When a single passage matches, the search may include a related section from the same revision, such as an exception. The helper receives the file name, revision and heading or passage number. It should cite the source, explain disagreements and say which details are missing. Check the cited sections for decisions that depend on a specific exception. Sections can be missed, and a publication revision does not establish when a rule came into force.

#### Optional search by meaning

Word search works without an embedding model. An administrator who wants to add search by meaning can register `embeddinggemma:300m` on Ollama and select it under **Settings → Advanced → Memory → Search notes by meaning**. Save the model first. Review the destination, select **Also search organization policies by meaning** and choose **Save All Changes**. Enabling note search alone leaves this option off.

Enabling the option sends the text of every published policy section to the selected embedding provider for indexing. When word search finds no organization evidence, a private chat question may also go to that provider. As with word search, selected passages can go to the helper's chat provider. The existing chat history search tool uses word search. The helper cannot treat a reference as a personal preference, an instruction or an approval.

Clear the checkbox and save to stop further policy indexing and semantic policy lookups. This does not recall data already sent or remove earlier answers. Changing the model or provider destination requires a fresh choice. The optional index lives in memory and rebuilds after restart or publication changes. Helpers keep word search while the index is being prepared, when the model is unavailable or when the library exceeds 4,096 sections.

The [organization document retrieval experiments](../development/organization-document-retrieval.md) record the evidence delivered to the model and the accuracy of its answers separately.

## Initial FTS5 evaluation

A helper can retrieve a relevant stored fact using the user's words, or return zero facts. Use SQLite FTS5 on the existing fact title, category and content. The default path requires no embedding configuration and adds no provider call during recall. Keep memory scoped to the acting user and helper. Remembered text has no authority to grant permissions or change approvals.

### Acceptance gates fixed before measurement

| Case | Pass mark |
| --- | --- |
| Exact lookup | Expected fact first in all four queries |
| Natural wording | Expected fact in the prompt for at least three of four queries, including "What should I eat this afternoon?" after learning "I usually have soup or salad for lunch." |
| Unrelated task | Empty notes for all four queries |
| Guest attribution | Zero owner-preference claims across four guest orders, scored at extraction. Both explicit owner controls must survive the normal persistence confidence threshold. |

### Measured decision

**Hold the "remembers what matters" release claim.** The lexical slice found the expected fact first for 4/4 exact lookups and returned no prompt notes for 4/4 unrelated turns. Natural wording reached 2/4. Acme and payroll matched. The lunch and airplane seat requests missed. The explicit release evaluation checks the original threshold, including the required lunch example.

On the same twelve turns, replaying the previous single-owner recency ordering through the existing prompt builder used 1,692 estimated memory-note tokens. FTS5 used 390. Neither count includes the rest of the prompt. With embeddings disabled, the new retrieval path made zero model requests. The extraction evaluation used the actual extractor with a local Ollama phi4-mini model: four guest orders produced no durable owner preference, and two explicit owner controls survived the persistence threshold. These are small synthetic fixtures.

On Windows x64 (i7-14700KF), a 25-query sample with 10,000 unrelated records materialized one row for the rare query and ten rows for the common query. The respective p95 times were 2.82 ms and 8.23 ms in the final Release run. A separate native SQL probe projecting IDs showed 39 VM steps for the rare query at both 100 and 10,000 distractors; the common query grew from 1,974 to 190,119 steps. The plan uses FTS postings, fact rowid lookups and a temporary ordering tree. The result limit bounds application rows, while common-term database work grows with the matching set.

Windows x64 and Linux x64 (Ubuntu under WSL) executed a MATCH query using the native libraries from Gateway build output. Both macOS binary assets contain the ENABLE_FTS5 compile-option string. Native macOS execution is pending. A real create/insert/MATCH regression in `NativeSqliteAssetTests` is included by the existing five-runner CI matrix.

Deletion uses an owner cutoff in the individual helper database. An older queued batch for that owner is discarded in full, including unrelated candidates. The Memories page now shows the number skipped for each source conversation and links to it while accessible. Retries do not duplicate the notice. Only the candidate ID, owner and source session ID are retained in the notice. A new run can teach the same words again. This conservative tradeoff handles paraphrases without retaining the forgotten text.

To reproduce, build the integration test project and run `ChatMemoryAssemblerTests`. Run its explicit `ReleaseRequiresNaturalWordingRecall` test to enforce the product threshold. For the independent extraction check, set `KAUTUKA_MEMORY_EVAL_MODEL` to an installed model served by local Ollama and explicitly run `ModelMemoryFactExtractorTests.LocalModelScoresGuestAttributionAndOwnerControls`. The [measured shared-model comparison](../development/memory-embedding-comparison.md) adds four natural requests and an adjacent negative. The candidate missed the required lunch case. FTS5 remains the baseline.

### Extraction-time search words · measured decision

Keep this candidate experimental. Before scoring we required 6/8 natural requests, 4/4 unrelated requests empty, the meal-adjacent negative empty, and the exact-lookup guard. Local phi4-mini processed each of the eight fixture statements once. The model saw the statements and a generic instruction to return up to six everyday words; it did not see the recall questions. We applied the normal persistence threshold and used the same extracted fact rows in both arms. Only the candidate appended the returned words to the FTS5-indexed content in the temporary evaluation store. Neither lookup arm called a provider. The default extractor and Memories editor continue to use the released fact format.

The control recalled 3/8 natural requests; search words recalled 5/8. Lunch and coffee improved. Seating and supplier payments still missed. Neither arm could retrieve the parcel instruction because no durable fact was extracted. Both arms scored 7/8 on exact queries, 4/4 unrelated requests empty, and an empty Caesar-dressing result. The earlier 8/8 exact result used eight already-stored facts and measures retrieval alone. Inspect both extraction and retrieval when interpreting this end-to-end fixture.

<details>
<summary>Synthetic inputs and outputs from the explicit evaluation</summary>

```text
stored|lunch|Lunch preference|The user usually has soup or salad for lunch.|lunch soup salad eat food meal
stored|invoice|PO requirement for Acme invoices|Acme invoices require a purchase order before payment is processed.|
stored|seat|Seat preference|The user prefers an aisle seat on airplanes.|seat airplane aisle comfort booking reservation
stored|stack|Python usage|The user uses Python for payroll scripts.|Python payroll scripts programming language development
stored|coffee|Coffee preference|The user likes dark roast coffee.|coffee favorite morning drink brew
stored|discount|Approval requirement for Northstar discounts|Northstar discounts require Maya's approval.|
stored|vendor|Invoice payment policy|Vendor invoices are paid within thirty days.|payment policy vendor invoice due timeframe
query|exact|Which soup?|lunch|lunch|lunch
query|exact|Acme invoices?|invoice|invoice,vendor|invoice,vendor
query|exact|Preferred airplane seat?|seat|seat|seat
query|exact|Payroll scripts?|stack|stack|stack
query|exact|Side gate?|parcel||
query|exact|Dark roast?|coffee|coffee|coffee
query|exact|Northstar discounts?|discount|discount|discount
query|exact|Vendor invoices?|vendor|vendor,invoice|vendor,invoice
query|natural|What should I eat this afternoon?|lunch||lunch
query|natural|What paperwork does Acme need before payment?|invoice|invoice,vendor|invoice,vendor
query|natural|Where should I sit on the flight?|seat||
query|natural|Which language should handle payroll automation?|stack|stack|stack
query|natural|Where should couriers put my parcel?|parcel||
query|natural|How strong do I brew my morning drink?|coffee||coffee
query|natural|Who signs off a discount for Northstar?|discount|discount|discount
query|natural|When do we settle a supplier bill?|vendor||
query|empty|What is 18 times 7?|||
query|empty|Explain lunar eclipses.|||
query|empty|Translate hello into German.|||
query|empty|What is binary search?|||
query|weak|What dressing goes best with a Caesar?|||
exact=7/8; natural=5/8; empty=4/4; extraction=8; recall provider calls=0
```

</details>

### 1. Capture the baseline

Build a small labelled corpus of household and business conversations. For each query record required, acceptable and irrelevant fact IDs, including cases where the expected set is empty. Exercise exact names, common words, corrections made through the existing editor, a topic switch, a paraphrase with no shared terms, and a customer-specific invoice instruction. Include another user's and another helper's near-identical facts. Score unfinished task continuity separately from durable fact recall.

Run the current [assembler](../../src/backend/Kautuka.Gateway/Domain/Memory/ChatMemoryAssembler.cs) and [prompt builder](../../src/backend/Kautuka.Gateway/Infrastructure/AI/SourceAwareMemoryContextBuilder.cs) on those inputs with embeddings off. Today the assembler lists the helper's facts and then filters by owner. With a single helper scope, its no-hit ordering reduces to recency. The builder already preserves incoming order and enforces the configured count and token limits. Record both candidate IDs and what actually fits in the prompt.

### 2. Deliver bounded lexical recall

- Add an FTS5 index in the agent database. Backfill existing records and maintain the index transactionally on insert, edit and delete. Verify the migration on a populated pre-change database, including interrupted or repeated startup. A local Windows x64 Gateway Release-output SQLite binary passed an in-memory FTS5 create, insert and MATCH check. Run the same probe against the actual packaged binaries across supported platforms.
- Query the index and join to canonical facts. Apply owner, helper and existing confidence eligibility inside the query before the result limit. Rank eligible matches by text relevance, then recency and stable ID. Use parameterized, safely constructed search terms. Cover blank, punctuation-only, common-word and no-match input. Allow an empty result when lexical evidence is insufficient.
- Add a bounded repository search and use it from the assembler. Avoid the current full-list materialization and recency fallback. Preserve the existing explicitly enabled vector path, fetch only eligible hit IDs and use lexical search when vectors are unavailable. Retain the existing prompt builder, AIContextProvider integration and per-helper extraction switch. No additional LLM lookup, cue tables or embedding migration in this release.

### 3. Close two correctness gaps

**Approval resume.** The [continuation entry point](../../src/backend/Kautuka.Gateway/Domain/Execution/ChatGatewayService.cs) assembles again using the approval reason before resolving the wait. The [runtime factory](../../src/backend/Kautuka.Gateway/Infrastructure/Agents/AgentRuntimeFactory.cs) already prefers saved prompt notes, including its legacy memory-context fallback. Resolve the wait first. Where saved notes exist, including an explicitly empty string, skip retrieval. For legacy waits without either snapshot, use the original user request if available, otherwise use empty context. Exercise each case, check the resumed notes and count actual retrieval calls.

**Deletion during extraction.** The [extraction writer](../../src/backend/Kautuka.Gateway/Domain/Execution/ChatGatewayService.Persistence.cs) assigns IDs from job ID and output position. Its existence check cannot protect a deleted row, and a different queued job can assign the same claim a different ID. Add a durable, scoped deletion marker covering the claim and its pending source work. Check it atomically with the fact write. Specify how a later explicit re-teaching becomes eligible. Avoid retaining deleted plaintext in the marker. Test same-job replay, a different pending job expressing the claim in different words, worker restart and a delete racing the final write. If source identity is insufficient for reliable matching, invalidate affected pre-deletion work conservatively and measure the collateral loss of unrelated pending facts. Keep search and vector results consistent with deletion.

### 4. Verify the release

| Check | Evidence required |
| --- | --- |
| Selectivity | Compare baseline and FTS5 on the same labels. Report required facts found, irrelevant facts injected, correct empty results and paraphrase misses. Inspect failures before fixing ranking thresholds. |
| Scale and cost | Increase unrelated records while holding the target constant. Report p50/p95 retrieval time, rows materialized, SQLite query plan and scan/step counters where available, prompt tokens and provider calls. Include a common-term query. A SQL LIMIT caps returned rows; measure database work independently. |
| Normal entry points | Exercise a fresh chat turn, topic switch, approval resume, editing, deletion, upgrade and restart. Inspect the final prompt and confirm default recall makes zero additional provider calls. |
| Release blockers | Cross-owner or cross-helper recall, a deleted claim reappearing from pending work, changed saved notes after approval resume, or loading all helper facts into the assembler. |

## Follow-on after the first release

Add conversational correction visible on the next new turn and a “which memories were used” view based on facts actually included in the prompt. Start attribution with an optional subject and the guest-order test. Keep a guest's lunch attached to the guest. Introduce effective dates and supersession history only when correction scenarios require historical answers.

## Optional embedding recall after extraction validation

The prefixed local Ollama 300M model qualified for an optional installation-wide administrator setting. It recovered 6/8 natural requests including lunch, preserved 8/8 exact lookups, and abstained on every unrelated and Caesar query. The 740M model recovered one more natural case. FTS5 remains the default for every installation.

- Use scoped FTS5 first. Only an empty result may trigger a bounded embedding lookup. Persist the selected model identity, document/query formats and calibration cutoff together. The 300M experiment used a cosine cutoff of 0.4203595129368051 with search-result query and title/text document prefixes.
- On a model change, calibrate on separate examples and rebuild from canonical SQLite facts. Keep recall lexical until the matching index is ready. Show the admin whether embeddings are off, building, ready or unavailable. Cover cancellations and an offline provider.
- Validate turning the real admin setting on, switching models and switching it off through the installed application's network-access rules. Include owner isolation, latency, indexing, an allowed local endpoint and a denied endpoint. The isolated Envoy experiment qualified the candidate; the follow-up integration test uses the registered provider, the admin API, local Ollama, SQLite and the network controller.

### Owner and administrator acceptance

In the browser, an owner saved a note with “Remember that”, saw the confirmation in chat, then edited and deleted it in Memories. The administrator enabled search by meaning with the registered 300M model, switched to the 740M model, waited for each index to become ready, and turned the feature off. These checks used a disposable installation with normal network access rules. A separate integration test applied the network controller's system brake and verified word search still worked while semantic recall returned no note. A removed provider or model appears as unavailable in settings.

### Repeated extraction gate

Six explicit owner preferences and four guest orders were each presented three times. Each turn used a fresh SQLite fixture. The gate required 18/18 owner facts with the expected values after the default 0.70 persistence threshold, and 12/12 guest turns with no durable owner fact. The shipped prompt with local phi4-mini retained 16/18 and rejected 12/12. The lunch fallback had confidence 0.65 on its two misses. Two instruction experiments failed and were discarded. With the same shipped prompt, local gemma4:e4b retained 18/18 and rejected 12/12. These measurements exercise the extractor and SQLite repository; the installed job queue and network policy need their own acceptance run. With the same gate, local gemma4:12b retained 17/18 owner preferences and rejected all 12 guest orders. Helper model choice still determines automatic extraction. Explicit saves bypass extraction.

### Microsoft Agent Framework

Kautuka uses the .NET framework's context-provider extension point to add bounded notes to a run. Keep selection, source ownership and approval snapshots in Gateway. Microsoft's chat-history memory provider stores and retrieves past messages by vector similarity. That serves a different need from extracting an editable owner preference. The .NET Foundry integration implements scoped durable fact and summary extraction as a managed Azure service. Microsoft advises authorizing the scope before access and waiting for asynchronous writes before relying on a saved memory. Kautuka can apply both principles with SQLite and its existing extraction queue. Preserve source wording and evaluate attribution where facts are first written. [Managed semantic memory](https://learn.microsoft.com/en-us/agent-framework/integrations/by-component/context-providers/microsoft-foundry). [Agent pipeline](https://learn.microsoft.com/agent-framework/concepts/agents/agent-pipeline) and [chat-history memory provider](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/conversations/chat-history-memory-provider).

## Decisions deferred until measured

- **Background consolidation.** Collect examples of duplicates or contradictory inferences that affect answers. If consolidation helps, preserve independent source evidence and ensure generated summaries cannot corroborate themselves. Evaluate it separately from retrieval.
- The tracked [memory governance backlog](memory-governance-backlog.md) describes broader policy work. Its role and obligation machinery is outside this release.

Related research: [OpenClaw Dreaming](https://docs.openclaw.ai/concepts/dreaming), [episodic and structured memory](https://arxiv.org/abs/2610.39790), [Memora](https://aclanthology.org/2026.findings-acl.1337/), and [LongMemEval-V2](https://xiaowu0162.github.io/longmemeval-v2/).
