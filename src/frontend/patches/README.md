# Narad compatibility patch

The web workspace applies the tracked patch through pnpm's `patchedDependencies`.
Android uses the same patch through `mobile/patch-narad.mjs` during `npm ci`.
Both install the published `@devkrity/narad@0.1.0`. No sibling checkout or unpublished tarball is needed.

## Session directory

The patch backports the `narad.sessions/v1` profile ID and directory implementation from
Devkrity/narad commit `e9932c3bdaf76aa9d4da85f939a60b8eda4230be`.
The JavaScript and declaration blocks come from the built SDK's `src/session/directory.ts`
section with named exports added to each bundle. Web supplies authenticated HTTP and mobile
supplies its native transport. The SDK validates records, encodes opaque cursors and collects
unique sessions. Callers retain the same request ID when retrying a create.

When upgrading to an npm release with these exports, remove the directory hunks and refresh the
lockfile. Run the public export smoke check, `naradDirectory.test.ts` and mobile `adapter.test.ts`.
Retain the independent replay fixes until the pinned release also passes `naradHistoricalLifecycle.test.ts`.

## Historical lifecycle replay

Gateway previously persisted two invalid lifecycle patterns during nested approval continuation and restart recovery:

- Repeated `tool.call.started` for the same still-open call. Replay accepts it only when run, root, tool name, executor and arguments match, preserves the original tool state, and advances the journal cursor. Conflicting identity and starts after completion remain rejected.
- `run.error` with `gateway_process_lost` after an already terminal child. Replay preserves that child's terminal outcome and advances the cursor. Other duplicate terminal transitions remain rejected.

Gateway's writer and reconciliation service now prevent these patterns at their source. This compatibility patch preserves existing journal rows and queued prompts. Remove it when the pinned upstream package supports the same tested behaviour.
