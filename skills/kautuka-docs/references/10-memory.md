# Memory

Kautuka separates session history from durable memory facts. Session messages preserve a conversation; facts are compact, reusable items extracted after completed turns when the agent enables memory fact extraction.

## Save something on purpose

In a chat, say “Remember that my usual lunch is soup or salad.” Your helper confirms after saving the note. This also works when automatic extraction is off. Open **Memories**, select the helper, then use **Edit fact** or **Delete fact**. To teach a deleted note again, send a new message.

After a helper looks something up, say **Remember that payment term** or **Remember this**. The helper checks its last answer against the completed lookup in this chat. It shows the saved detail and its source. If two suppliers were discussed, reply with the supplier's name or the number beside the detail you want. If the source cannot support a detail, give the exact fact in a new **Remember that …** message. You can review the source conversation from **Memories**.

A saved lookup records what the source said at the time. When current terms matter, the helper is instructed to check again and say when it last observed the fact if it cannot check.

## Configure and inspect

- Enable **Extract and persist memory facts after each run** in **Settings → Agents → Main**.
- Select an agent on `/memories` to view its facts and sessions.
- Edit a fact’s title, content, or category, or delete it. Default recall searches the words in those fields. Using different wording can miss a saved fact.
- If pending extraction skips notes after a deletion, the Memories page shows how many and links to the source conversation when available. Pending suggestions are checked individually for deletions made after the upgrade.
- Open the source session when it still exists.
- Delete a session independently; a fact can remain and will show that its source session was deleted.
- Under **Settings → Advanced → Memory**, **Search notes by meaning** is off by default. Administrators can choose a registered embedding model for all helpers. Word search runs first. Choosing or switching models prepares the index in the background. If the model goes offline, word search keeps working. Choose **Off (word search only)** to turn it off.
- Automatic extraction depends on the helper's chat model. An explicit save works independently of that model.

Facts include source, category, optional confidence, update time, and source session. Extraction is selective; a completed run does not guarantee a fact. Use explicit durable statements when continuity matters.

## Endpoints and verification

- Agent memories: `GET /api/memories/agents/{agentId}`
- Edit/delete fact: `PATCH /api/memories/{factId}`, `DELETE /api/memories/{factId}`
- Delete session: `DELETE /api/sessions/{sessionId}`
- Memory settings: `GET/PUT /api/settings/advanced` (the `memory` section).

Verify by completing a run with an explicit lasting fact, checking `/memories`, then starting a later session and confirming the fact is injected when relevant.
