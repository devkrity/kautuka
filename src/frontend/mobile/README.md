# Kautuka for Android

This React Native app uses an embedded, restricted tsnet node and an Android Keystore client key. The [owner guide](../../../docs/operations/android-remote-access.md) describes pairing. There is no iOS target or public relay.

## Build on Windows

Use Node 22.11 or newer, Git, Go 1.27.5, Android Studio's JDK, Android SDK 37, Build Tools 37.0.0 and NDK 28.2.13676358. Set JAVA_HOME, ANDROID_HOME and ANDROID_NDK_HOME and include the JDK tools in PATH. From this directory in PowerShell:

```powershell
npm ci
npm run type-check
npm test -- --runInBand
../../mobiletransport/build-android.ps1
Set-Location android
./gradlew.bat :app:assemblePreview
```

The build script installs the Go tools pinned in go.mod into the local Android build directory. It runs the transport tests and builds the ignored app/libs/transport.aar for arm64 and x86_64. Rebuild it after changing Go code, dependencies or build tags. The preview APK is in android/app/build/outputs/apk/preview/app-preview.apk. It bundles JavaScript, uses the local Android debug signing key and disables developer support. Keep it for local evaluation. Release signing is intentionally unconfigured.

The mobile npm project applies the same journal replay patch as the browser. Both clients implement the HTTP binding of narad.sessions/v1 against Gateway. The new session SDK is on the Narad enhancement/session-lifecycle branch. The clients still use the published 0.1.0 reducer while the SDK changes await a release.

## Acceptance checks

- Install on a clean emulator and a real phone. Try an invalid invitation and confirm no lingering private network state. Test scanner availability and paste with the software keyboard visible.
- Check wrong certificate, expired invitation, repeated claim, rejected confirmation, member access, user deactivation, pause, removal during a stream and restoration after a restart.
- Start a conversation in the browser. Continue on a phone, disconnect during an answer, and resume. Check canonical order, cancellation, retry after a lost response, files and pending decisions. Verify owner DM mirroring and source-thread routing in each connected channel.
- Test changing a helper, network access, a provider, a model and a connector. Confirm member limits and rejected writes on the server. Use disposable credentials. The native bridge buffers files in memory and enforces a 32 MiB limit including multipart overhead.
- Test on home Wi-Fi and cellular with all inbound router ports closed. Collect service health, Gateway audit evidence and Envoy decisions without recording keys or invitation payloads. Restore local-only operation after testing.
