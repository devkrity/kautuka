# Mobile sessions and Gateway authority

Narad owns the portable conversation contract. Gateway owns session storage, authorization, execution, approvals and the runtime journal. Android and the browser consume the same session directory. A phone has no additional local conversation database.

## Session directory

The optional profile is `narad.sessions/v1`. The service exposes these HTTP bindings under `/api/narad/v1`.

| Request | Result |
| --- | --- |
| GET /sessions | Owner-scoped metadata ordered by updated time and ID descending. Optional agentId, includeArchived, limit from 1 to 200 and opaque cursor. |
| GET /sessions/{sessionId} | Current metadata and availability after authorization. |
| POST /sessions | Creates a session for an accessible enabled agent using agentId and a client requestId. Reuse the same requestId for a retry. |

The directory can include an unavailable helper. Respect availability and resumable before acting. Each page contains sessions and a nullable nextCursor. Read pages until the cursor is null, reject cycles and deduplicate by ID. Restart from the beginning after invalidation. A page is a moving view of the installation. No snapshot across pages is implied. The SQLite implementation queries metadata by owner and agent and resolves current root runs in batches. It avoids loading conversation assets.

## Recovery and delivery

Workspace revisions invalidate listings and pending work. They are independent of per-session event sequences. Re-read the directory after a reconnect. For the selected session replay durable events after the last applied session sequence and resume streaming. Only journal records determine committed conversation and run state. A retry of the same prompt carries the original request ID. Queue admission keeps its digest after dequeue and rejects conflicting reuse. The guarantee covers admission and does not imply exactly-once delivery by an external provider.

Channel delivery projects existing Gateway events. A source thread remains the exact reply destination and owner DM mirroring remains in force. A phone is another surface for the same user. The optional kautukaMirrors metadata lists the configured provider names for this helper. Android displays them above the chat. No external IDs or addresses are included. The labels describe intended routing and do not certify delivery. Channel credentials and provider access stay on the installation.

## Security and operations

When Manager starts, it drains any relay left running by a previous Manager before it evaluates the current release. Both the managed role label and the container name must match. A failed stop is retried before startup proceeds. A release without the optional signed image, a disabled installation or a verification run leaves the relay stopped. The Linux installer checks that the optional archive agrees with the signed inventory before handing the images to Manager.

Gateway checks the account and issuer when a phone claims an invitation. Removing the issuing phone also cancels its outstanding invitations. Pairing the same certificate again does not restore those invitations. When approval comes from a phone, Gateway rechecks that phone's authority at the time it saves the approval.

See [Android remote access](../operations/android-remote-access.md). The Gateway socket for the relay accepts TLS 1.3 client proofs and a narrow set of application routes. Approved phones are scoped to the recipient account. The authenticated recipient confirms a claimed device. Removing the device or invalidating the account generation prevents reuse. Browser login, internal management, rollout and arbitrary local connector launch are outside the phone route set. Files and administrative operations continue to use Gateway REST.
