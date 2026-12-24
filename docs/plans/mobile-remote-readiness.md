# Android remote access readiness

**Status:** Active

**Owner:** Kautuka maintainers

**Activation condition:** Android remote access is in preview and needs signed-appliance and live-provider acceptance.

## Goal

An owner can enable private Android access from the local browser on a signed appliance, issue and revoke invitations, and recover without rebuilding the network. Members need only the common app and a confirmed invitation. Preserve the local browser, Gateway authority, Narad sessions, Envoy egress, existing pairings and an installation with no public listener.

## Engineering checks

- [x] Gate relay startup on the signed role, operator policy, local owner consent, Gateway readiness and network boundary.
- [x] Check the documented browser authorization options. Retain the one-time token until Tailscale offers a suitable delegated flow without a hosted intermediary.
- [x] Check interrupted setup, credential replacement, compatible legacy migration and wrong-network refusals with controlled provider responses.
- [x] Check owner and purpose on a denied Gateway CONNECT. Exercise the Envoy TLS listener against the real API without credentials. The isolated probe uses a fixed test route in place of the appliance network controller.

## Android model settings

- [x] Preview 0.0.32 uses the existing administrator-only model discovery endpoint on add and edit. The native picker preserves exact tags. Changing providers clears the old choice and ignores stale responses. Manual entry remains available.
- [x] The Android adapter tests save and reload an agent profile. A separate Gateway test saves My Assistant, switches between Mistral and Nemotron profiles and verifies the actual client invocation on three runs in one session using a test provider. A resumed run still uses its pinned configuration.
- [ ] Verify the combined flow on a paired phone with installed provider tags. The original mismatch was not reproduced in the controlled tests.

## Live acceptance still required

The owner confirmed a real Android connection after invitation and separate approval through the development bridge. The Android 0.0.5 emulator fixture also exercised agent folding, agent settings, opening a Narad thread, force-stop and restart, background and resume, and revocation during an open chat. Gateway rejected the revoked phone and the thread disappeared. These checks used a disposable registry and synthetic settings. Physical device network switching and signed appliance acceptance remain open.

The development bridge completed a live trial on an empty reused network with the exact Kautuka policy. Gateway setup created a restricted client, issued a server key and discovered the registered server through the Envoy test route. The temporary token returned HTTP 401 after revocation. The client also issued a test phone key, successfully revoked it and received an empty active-key inventory. The Linux trial used an isolated credential store. It did not exercise default-policy replacement, the signed appliance supervisor, automatic phone deletion or a physical phone claim.

- [ ] Install a signed six-role test release in a disposable Linux appliance. Verify default-off behavior, denied egress, explicit owner approval for the API, relay startup and restart. Record release digest and redacted authorization decisions.
- [ ] On an unused default tailnet, follow [owner setup](../operations/android-remote-access.md). Confirm the policy, temporary token revocation, narrow OAuth grant and exact server tag. Check no externally published port.
- [ ] Enroll an Android test device by QR, then another by a private invitation with separate confirmation. Verify peer isolation, Narad session continuity and one Gateway settings operation.
- [ ] Revoke a pending key and an active phone. Verify immediate Gateway rejection, durable retries and retained unrelated devices. On a plan with custom posture attributes verify deletion only of the uniquely marked phone.
- [ ] Exercise interrupted server registration and credential rotation live. Test migration on a disposable legacy installation. Verify an old pairing and a fresh invitation before retiring old credentials.

Use only redacted evidence. Never put access tokens, invitations or private keys in logs or source control. The local Envoy smoke test can be repeated on Linux with rootful Podman, OpenSSL, curl, Python and nsenter using `bash scripts/test-mobile-envoy.sh <cached-envoy-image-id>`. It uses an isolated loopback listener, ephemeral certificates and an unauthenticated read.
