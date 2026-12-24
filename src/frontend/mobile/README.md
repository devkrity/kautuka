# Kautuka for Android

This React Native app uses an embedded, restricted tsnet node and an Android Keystore client key. The [owner guide](../../../docs/operations/android-remote-access.md) describes pairing. There is no iOS target or public relay.

## Build on Windows

Use Node 22.11 or newer, Git, Go 1.27.5, Android Studio's JDK, Android SDK 37, Build Tools 37.0.0 and NDK 28.2.13676358. Set JAVA_HOME, ANDROID_HOME and ANDROID_NDK_HOME and include the JDK tools in PATH. From this directory in PowerShell:

```powershell
npm ci
npm run type-check
npm run lint
npm test -- --runInBand
../../mobiletransport/build-android.ps1
Set-Location android
./gradlew.bat :app:assemblePreview
```

The build script installs the Go tools pinned in go.mod into the local Android build directory. It runs the transport tests and builds the ignored app/libs/transport.aar for arm64 and x86_64. Rebuild it after changing Go code, dependencies or build tags. The preview APK is in android/app/build/outputs/apk/preview/app-preview.apk. It bundles JavaScript, uses the local Android debug signing key and disables developer support. Keep it for local evaluation. Production signing is intentionally unconfigured. For public previews use the offline signing process below.

The mobile npm project applies the same journal replay patch as the browser. Both clients implement the HTTP binding of narad.sessions/v1 against Gateway. The new session SDK is on the Narad enhancement/session-lifecycle branch. The clients still use the published 0.1.0 reducer while the SDK changes await a release.

## Acceptance checks

- Install on a clean emulator and a real phone. Try an invalid invitation and confirm no lingering private network state. Test scanner availability and paste with the software keyboard visible.
- Check wrong certificate, expired invitation, repeated claim, rejected confirmation, member access, user deactivation, pause, removal during a stream and restoration after a restart.
- Start a conversation in the browser. Continue on a phone, disconnect during an answer, and resume. Check canonical order, cancellation, retry after a lost response, files and pending decisions. Verify owner DM mirroring and source-thread routing in each connected channel.
- Test changing a helper, network access, a provider, a model and a connector. Confirm member limits and rejected writes on the server. Use disposable credentials.
- Transfer a document from a local provider and one with unknown length. Compare downloaded bytes, cancel mid-transfer, try an oversized document and disconnect while the system picker is open. The phone caps transfers at 32 MiB including multipart overhead and Gateway can impose a smaller limit. Uploads use 32 KiB reads and cannot be automatically replayed. Downloads use an unlinked private temporary file until the full response arrives. Allow enough free storage for that file and the destination. The document picker can leave an empty file after a failed transfer.
- Test on home Wi-Fi and cellular with all inbound router ports closed. Collect service health, Gateway audit evidence and Envoy decisions without recording keys or invitation payloads. Restore local-only operation after testing.

## Upgrade checks

Run `./gradlew.bat :app:assemblePreview :app:assembleRelease :app:lintRelease` in android. The release output is unsigned and must stay out of the preview folder. Keep the production signing key outside this repository. After signing, verify the intended signer independently before distribution. For an in-place upgrade from a previously trusted build, run the following from this directory.

```powershell
./verify-apk.ps1 -Apk ./android/app/build/outputs/apk/preview/app-preview.apk -PreviousApk $previousPreview
```

The check verifies signatures, signer continuity, increasing version code, package identity, manifest flags, bundled JS, both transport ABIs and APK alignment. For an independently signed production upgrade supply `-Variant release` and a trusted prior production APK. Never use a preview signer as the production baseline.

## Agent settings on Android

From More → Agents, choose New agent to create a personal agent with a name, model and instructions. The sandbox starts off and the app does not attach connectors or skills. Open an existing agent here or from Chats to edit it.

* Main and Persona cover the model, instructions, tool exposure, icon, colour and response style.
* Connectors keeps other agents visible. Expand a connector for file access and tool permissions or open Manage connectors to attach or remove one.
* Skills lists installed skills available to the signed-in user. Expand one to review its description, approval mode and file access. Enable the sandbox in Runtime before granting access. A changed package must be reviewed again.
* Runtime contains sandbox and conversation settings. Expand Advanced limits only when needed.
* Channels shows account configuration. For paired Telegram accounts, you can set up a separate bot for this agent or return to the account bot. Leaving Channels discards an unsaved token. A configured Slack bot can still be blocked by network policy.

Use a matching Gateway and rebuild the Android transport when upgrading to preview 14. The phone can install new personal skill archives and configure its own Telegram and Slack registrations. Imports are non-replayable and exclude replacements. The transport sends a conditional update for memory permissions. A stale update must return 412. In the visual fixture, exercise the collapsed panels and switch sections while editing a dummy token. Use a disposable account for live bot changes.

## Agents as tools on Android

In More → Agents, open the agent that will do the work. Under Main, turn on Expose as tool and describe what it does. Save the change. In the calling agent’s Connectors section, Agent Tools lists exposed agents separately from ordinary connectors. Disabled prevents calls, Ask first requires approval, and Trusted allows a call without a separate delegation prompt. Other tool and network policies still apply. An exposed agent cannot delegate to another agent.

The Android settings editor uses the existing Gateway settings API. It reads both agentToolIds and approvalRequiredAgentToolIds, rechecks the caller and target before a grant, and preserves unrelated permissions. In the offline fixture check My Assistant → Connectors → Roller in both themes, inspect the confirmation when changing Ask first to Trusted, and check the delegation restriction in Roller’s own settings.

## Preview 0.0.33

Android previews now use an independent GitHub release channel. This update preserves the package and preview signing identity and updates the SVG selector dependencies. See [Android release instructions](../../../docs/operations/android-remote-access.md#publishing-an-android-preview).

## Preview 0.0.32

Administrators can choose exact provider tags when adding or editing a model, or enter them manually. Channels shows when Slack or Telegram network access is off or blocked. Review service permissions under **Settings → Advanced → Service network access** in the browser.

## Preview 0.0.31

Choose **Isolated** or **In agent sandbox** for skills. Isolated skills offer **No access**, **Can read** and **Can edit** separately from approvals. The matching Gateway migrates older isolated skill file grants to **Can edit**. Shared chat links follow edits.

## Preview 0.0.30

Agent settings expose built-in tool permissions and separate read and edit access for connector files. Read file starts at Ask me first. Reading a file sends its contents to the model. Send files to chat controls publication separately.

## Preview 0.0.29

Failed replies show the public Gateway error in the conversation, including after reconnecting or loading older messages. Install over the existing preview to keep pairing.

## Preview 0.0.28

Model settings show supported reasoning options. Agents inherit the model setting unless you choose an override. Selecting a different model clears the override. The matching Gateway must be installed for discovery.

## Preview 0.0.27

Connector file access follows the Gateway modes. Unknown legacy modes display as no file access. Choosing read access permits reading this person’s files for the agent across conversations. Office delivers edits as separate files.

## Preview 0.0.26

When the root message closes, Android shows Finishing until Narad confirms success, failure or cancellation. If the outcome is missing after 1.2 seconds, Android checks for later events and retries once four seconds later. This also covers runs that produced no text fragments.

## Preview 0.0.25

An unfinished reply that stops advancing checks for missing events after four quiet seconds and once more twelve seconds later. Heartbeats do not postpone recovery. New text restarts the quiet period. Healthy replies and idle chats do not poll history.

## Preview 0.0.24

A live reasoning preview shows the latest words without taking over the conversation. Tap Reasoning to read the full text. In the offline stream fixture, prefix the playback gaps with essay: to simulate 507 reasoning fragments followed by answer fragments.

## Preview 0.0.23

Agent turn numbering starts at 1 for each reply in live and saved conversations. Nested agents have their own counts.

## Preview 0.0.22

Administrators can choose a unique provider ID and a local model ID when adding entries. For example, use local-ollama as the provider, office-gemma as the local model name and gemma4:12b as the exact model ID supplied by Ollama. Existing IDs and agent assignments stay unchanged.

## Preview 0.0.21

Open a long chat twice and try **Load older messages** at the top. Check that the reply grows live and completes after a background transition. The [streaming report](../../../docs/architecture/android-streaming.md) describes the same-run browser and Android fixture and remaining performance checks.

## Offline visual review

Use a disposable x86_64 Android emulator and the dependencies above. This package has a separate app ID, synthetic accounts and an in-memory client. Its manifest removes internet access and the pairing handler. Only its own activity and choice dialog allow screenshots. Never enter private data or distribute this APK.

```powershell
../../mobiletransport/build-emulator-fixture.ps1
Set-Location android
./gradlew.bat :app:assembleVisual -PkautukaVisual=true -PreactNativeArchitectures=x86_64
adb -e install -r app/build/outputs/apk/visual/app-visual.apk
$component = 'dev.devkrity.kautuka.visual/dev.devkrity.kautuka.VisualActivity'
adb -e shell am start -W -n $component
# Once Home appears, reset the fixture at any time
adb -e shell am start -n $component --es page running
```

To measure streaming, load a fresh stream scene, open the first conversation in the fixture and then start playback. These commands use the same component as above.

```powershell
adb -e shell am start -W -n $component --es page stream
# Open the first conversation before starting playback.
$gaps = (@('20') * 300) -join '_'
adb -e shell am start -W -n $component --es playback $gaps
adb -e logcat -s VisualStream:I
```

Each number specifies the delay in milliseconds before the next synthetic fragment. The probe caps input at 900 fragments and 3 seconds per gap. Reload the stream scene for each run. Compare each `send` time to the first `draw` with an equal or higher number. Verify that the final draw matches the requested count. Several fragments can share a draw. These are Android view tree observations, not proof of pixel presentation. The probe exercises the native event bridge, Narad reducer and chat UI. It bypasses history, networking, SSE parsing and the provider. Use only synthetic input, never conversation text or invitations.

The visual Gradle property disables all other variants. Omit it to build the protected preview. Inspect the merged permissions with Android's aapt and confirm the visual package has no INTERNET permission.

For **Ask Kautuka**, put the visual app in the background. In Android Settings search, type `simple`, select that word and choose **Ask Test** from the Android selection toolbar. Verify **Choose agent and chat** opens. Choose another agent or chat and check that `simple` appears in the banner in **Chats**. Pick an existing conversation and check that the text appears in the composer without sending. Repeat from a cold start and check that the dialog offers to continue with the same agent and chat. Use the system toolbar for this check because targeting the launcher activity directly skips the caller's request for a result. The visual build substitutes a sample sentence for all inputs except the test words `simple` and `Sample`.

Use `adb -e shell cmd uimode night yes` and `no` on the emulator. Restore the previous setting afterwards. With PowerShell 7.4 or later use `adb -e exec-out screencap -p > screen.png` while the synthetic activity is visible. Inspect actual pixels in each theme, including the following states.

* Use `home` for recent chats, grouped sessions, search, new chat, inbox, More, each settings group and all six agent sections. Compare agent identities across surfaces. Expand tool inputs and check the original before confirming.
* Open the first conversation from `home`, `history` and `running`. Check the keyboard, delayed send, file chips, live actions, queue, stop confirmation and jump to latest.
* Use `alerts`, `empty` and `offline` for phone preferences, empty lists and unavailable actions.
* Use `unpaired`, `review`, `pairing`, `confirm`, `connecting` and `revoked` for onboarding and recovery.

The fixture is for presentation. Saves, approvals, transfers, scanning, real biometric challenges and transport still require separate functional tests.

## Private emulator exercise

Use a disposable x86_64 Android emulator. This build has package suffix `.fixture` and a loopback-only control URL. Never install it as a preview. The preview, debug and release variants use the normal transport. The test uses real Android Keystore, tsnet, Envoy, RemoteHost, Gateway admission, Kestrel and Narad with a temporary registry, synthetic account and seeded event. Settings replies and the Tailscale control service are fixtures.

1. After the normal build, run `../../mobiletransport/build-emulator-fixture.ps1` from this directory. In android run `./gradlew.bat :app:assembleEmulatorTest -PkautukaEmulatorTest=true -PreactNativeArchitectures=x86_64`. Install app/build/outputs/apk/emulatorTest/app-emulatorTest.apk on the emulator.
2. On Linux build the integration project in Debug and prepare the [tagged RemoteHost test](../../remotehost/README.md#embedded-tailnet-integration-test). In both Linux shells export the same fresh directory in KAUTUKA_EMULATOR_FIXTURE created with `mktemp -d /tmp/kautuka-emulator.XXXXXXXX`. The directory must be private and the path short enough for a Unix socket.
3. With Envoy in PATH start the following from src/remotehost. The fixture binds only loopback for control and DERP. Gateway listens on the private socket.

```sh
tags=$(cat build-tags.txt)
KAUTUKA_TEST_ENVOY=1 CGO_ENABLED=0 go test -mod=readonly -tags "$tags,kautuka_tailnet_test" -run '^TestEmbeddedTailnet$' -count=1 -timeout=600s .
```

4. On the ADB host that can reach these loopback listeners, run the following for the selected emulator. These are temporary links to test network infrastructure only.

```sh
adb reverse tcp:24561 tcp:24561
adb reverse tcp:24562 tcp:24562
```

5. From the repository root in the other Linux shell run the explicit test.

```sh
dotnet src/tests/Kautuka.IntegrationTests/bin/Debug/net10.0/Kautuka.IntegrationTests.dll -explicit on -method Kautuka.IntegrationTests.RemoteAdmissionTests.AndroidClaimsConfirmsReadsAndRevokes
```

6. Paste the temporary directory's invitation file contents into the fixture app within five minutes. Write the six digits displayed on the emulator to the confirm file in the same directory. After approved appears tap **I approved this phone**. Open **Thread** and verify **Hello from Gateway**. Force-stop the fixture, reopen it and check the same conversation. Create the empty file revoke while the conversation is open. Check that revoked appears, Gateway denies subsequent reads and the app replaces the conversation with **Access unavailable**. Only then create finish and verify both processes pass. These UI observations are manual checks. The harness times out after eight minutes.
7. Remove both ADB reverse rules with `adb reverse --remove tcp:24561` and `adb reverse --remove tcp:24562`. Uninstall dev.devkrity.kautuka.fixture and discard the temporary fixture directory. Keep invitations out of test reports.

## Isolated owner sign-in test

For an attended physical-device test, use a separate test network, the normal preview APK and a restricted RemoteHost. Keep the demo registry and data separate from installed Kautuka. Set KAUTUKA_TEST_OWNER_BROWSER=1 only for the explicit AndroidClaimsConfirmsReadsAndRevokes test. Provide a fresh private Linux directory in KAUTUKA_EMULATOR_FIXTURE containing a peer file with the private server IPv4 address and a gateway subdirectory. Mount only that subdirectory read-only at /run/kautuka/gateway-remote in the relay. Grant its UID or group access to gateway-remote.sock and verify its TLS certificate against the invitation.

Send the temporary invitation through a private channel. The test uses a disposable admin and an hour-long timeout. The underlying remote invitation expires with the registry or after 24 hours, whichever comes first. After a claim, the test replaces the invitation with a private compare file. Verify its six digits with the phone owner independently. Only after a match and explicit approval, write the matching digits to confirm within five minutes. Follow the same revoke and finish checks as the emulator test. Discard all copies of the invitation and stop the test containers. Remove the temporary identities from Tailscale. This exercise uses a real network but synthetic conversations, settings and account data.
