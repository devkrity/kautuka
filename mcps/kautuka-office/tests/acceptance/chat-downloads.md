# Browser download verification

Chromium 159.0.8154.6 ran one fresh session per format against Office 0.1.0, package SHA-256 `47cb61f777d9e90c5e18c5087ded3e4dbc00827f16611c65875efd3162d062b0`. Before the UI fix, opening generated DOCX and PDF blobs in headless Chromium saved the correct bytes under random UUID filenames.

For each session Playwright signed in through the Gateway, submitted a message through the Kautuka chat composer, and clicked **Download** on the generated file card. It repeated the click after a full browser reload, then downloaded the file through **Files â†’ Conversation attachments** without re-uploading. All twelve saves kept the filename displayed on the card, including the revision suffix. Their SHA-256 hashes matched the authenticated responses and both workspace copies. All eight card requests returned HTTP 200. Fresh requests for the same URLs without authentication returned HTTP 401.

| Revision | Bytes | SHA-256 |
| --- | ---: | --- |
| Field Notes-516d7f5d5ff7.docx | 35,512 | `f665943ed088db47263ba9021a5c0fb2342de7c16601f2fd54d4367535c8550e` |
| Field Notes-f53d30fef568.xlsx | 6,598 | `9d451a2f298f6b4a3556a0fe5eae3b45d67b040531eb0d6c98d63bd83e317c0a` |
| Field Notes-d120f8a7365b.pptx | 28,809 | `33be0522325d8c785bec0580fc0cbcf74d7ad5c5ea7da0823ad8c57d2b1c8061` |
| Field Notes-bf9db19b87c4.pdf | 1,493 | `89a6260e1fd1079faff73bd9f6e68b7638b6b5ea5d26410edbd67edf99652875` |

The test used the web application bundled from this checkout with esbuild and an isolated Kestrel Gateway with temporary SQLite storage. A loopback Ollama-compatible stub selected one deterministic tool call per session. The Manager test fixture started the extracted package over stdio and used the production MCP codec and view-file materializer. The network authorization fixture allowed test requests. Update and network-management services were absent, so their UI status requests failed during these runs. This check isolates file delivery. It does not assess model behavior, application installation, actual container launch, network enforcement or cross-user isolation.

In initial checks, the Files panel listed no conversation attachments until reload. The card's Download button worked immediately. The filename itself still opens the existing preview action, whose behavior depends on the browser.

## Sandbox links in an assistant reply

On the private managed appliance, Gemma's Word creation on package `c02043541b1433999aaee684901c6454dce04f053864f0693c3362a944bcf91e` added a Markdown link using a fictitious `sandbox:/mnt/files/` URI. Its authenticated file card worked. The [managed ledger](managed-results.json) keeps the original failure.

In the revised UI, a sandbox link for an exact filename under `/mnt/files/` or `/mnt/data/` can use the existing Download action only for one matching primary file card on the same assistant turn. Its path must be the materialized view-file path for that name. The renderer never fetches a model-supplied sandbox path. An unresolved link becomes plain text. The transcript and copied response remain unchanged.

A separate Chromium 159.0.8154.6 check used the same package and the isolated Gateway fixture above. The deterministic provider emitted an encoded filename, an unmatched reference and a normal HTTPS link. Both the inline button and card downloaded `Field Notes-0ae5220120f7.docx` via the same authenticated URL at completion and after a full reload. Each returned HTTP 200. Anonymous requests returned 401. All four files and the Files panel download matched SHA-256 `01357a27fd9b943285fe0e1a7b1281e3a210f9cea7f28a7d007edb0aaf7e2fa0`. The unmatched reference had no action and the ordinary link kept its URL.

The 23 AgentPageV2 navigation tests passed. Cases include ambiguous names, earlier turns, source files, unavailable cards, unexpected paths, malformed encoding, traversal, query strings, fragments, case mismatches and normal Markdown links. TypeScript and targeted ESLint checks also passed.
