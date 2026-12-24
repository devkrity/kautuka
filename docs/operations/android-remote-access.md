# Android remote access preview

The feature is opt-in. Keep the local browser available during setup and recovery. Use a test installation and a dedicated tailnet until live relay and device checks have passed.

## Publishing an Android preview

Use the latest **Kautuka Android** prerelease on GitHub. Install its APK over the existing preview. If Android reports a conflicting signature, stop and check the signing key. Uninstalling clears pairing. This is a development-signed preview.

1. Increment the Android version code and version name in `src/frontend/mobile/android/app/build.gradle` and bump the npm package and lockfile to the same version. Each published preview uses a fresh version and a separate `mobile-vX.Y.Z-preview.1` tag.
2. Merge the tested changes. **Android Preview Build** runs on mobile changes, or dispatch it manually on main. It tests the client and Go transport, checks dependencies, runs Android lint and builds an unsigned APK. The existing Narad contract checks run in Dotnet Quality.
3. On the original Windows signing machine with a clean checkout of that main commit, Android SDK 37, a JDK, PowerShell 7.4+ and authenticated GitHub CLI, run the following from the repository root. Use the numeric Actions run ID and the last trusted preview APK. Keep the original preview keystore private and backed up. Never upload it to GitHub.

```powershell
./src/frontend/mobile/sign-preview.ps1 -RunId $runId -PreviousApk $previousApk -Publish
```

Omit `-Publish` for a local check. Publication creates a draft and dispatches **Publish Android Preview**. It checks the build commit, original signing certificate, manifest, ABIs, alignment and unsigned payload, attests the APK and publishes it with a SHA-256 checksum. If a check fails, inspect the draft before retrying. A new preview does not replace the latest stable platform release. Production signing remains separate.

## Chats and agent settings

**Home** shows up to six recent conversations and highlights requests that need attention. Use **View all** to browse by agent, or **New chat** to start a conversation.

**Chats** opens with your agents and their conversation counts. Tap an agent to see and search just their conversations. **New chat** here starts a conversation with that agent. If you switch tabs while a conversation is open, returning to **Chats** brings you back to it with your draft intact. Use Back to return to the conversation list and again to see all agents. This navigation history and unsent text stay in memory only while the workspace is open.

Each turn shows the local time. While the agent works, public progress updates, tool calls and approvals appear inline. Tap **Activity** on a completed turn to review its steps. When a provider shares reasoning through Narad, **Reasoning** streams above the answer. Afterward, tap its heading to expand the two-line preview or collapse it again. This also works in saved chats. Redacted messages, raw tool arguments and tool outputs do not populate this panel. The copy icon beneath a response copies the original Markdown. The icon inside a code block copies only that snippet. Token counts and elapsed time appear when Gateway reports them.

**Sending…** means the phone is waiting for Gateway. The accepted message stays visible until its matching Narad message arrives. Send a follow-up during a run to put it in the session queue. Remove a waiting message or clear the displayed queue without stopping the active run. Drafts are held in memory while you switch tabs. The bottom menu hides while you type in chat. Tap the down arrow to return to the latest message.

In **More → Connectors**, expand a saved connector to inspect discovered tools, test the connection or change account enablement. If Office is enabled but missing tools after a bundle change, run **Test connection** as the owner and start a new run. Under an agent’s **Connectors**, select file access and individual tool permissions. **Can edit** includes deleting working files across this agent’s chats. Attachments stay read-only. Under **Built-in tools**, choose **Disabled**, **Ask me first** or **Trusted** for listing files and linking files in the conversation. [Chat links](../architecture/agent-run-decisions.md) follow edits. Linked channels receive the file when sent. Use the browser to manage wildcard and whole-connector approval policies.

Open the settings button in the agent’s conversation list or go to **More → Agents**. Under **More**, each settings category opens its own screen. Tap a row to view its options. Use Back to return to the previous screen. **Main** contains the name, model and instructions. **Persona** controls style, tone, verbosity and response variety. **Runtime** includes time limits and tool concurrency. Changes stay in the form while you switch sections. Save before leaving the editor or changing connector access. Tap a setting to choose its value in the Android dialog. Review and save permission changes before leaving.

Remote access follows the account's existing permissions. If the Gateway does not support skill or channel settings on Android, use the browser until the Gateway is updated.

In **More → Agents → New agent**, choose a name and model and add instructions. The new personal agent starts without attached connectors or skills. Open **Persona** to change its icon, colour and response style. **Runtime** keeps conversation and sandbox controls together. Expand **Advanced limits** for timing and concurrency.

At the bottom of **Main**, open **Revision history** to see when an agent changed. Tap a revision to compare it with the previous one. History is read-only. Remote access requires permission to manage the agent. The app requests comparisons only when you open them.

To reuse an agent’s setup, save any edits and choose **Duplicate agent**. Give the copy a unique name and confirm. Find it in **More → Agents**. The new personal agent keeps the model, instructions and persona. Review instructions for references to tools or files before using the copy. It starts with the defaults for a new agent, with no attached skills, connectors, delegation grants or copied conversations. Duplication requires the original model to be available.

In **Skills**, tap an installed skill to review its permissions. Enable the agent sandbox before granting access. Choose **Ask first** to approve each use. Check the file access separately. If the package changes while you are editing, refresh and review it again. The remote catalogue omits package paths, environment keys and source metadata. Use **More → Skills** to install a new package.

**Channels** shows account configuration. A configured bot may still need network access. After pairing Telegram, you can set a separate bot for one agent or switch back to the account bot. Leaving this section clears an unsaved token. A separate bot uses the paired account address.

## Ask Kautuka

Pair the phone first. Long-press the Kautuka launcher icon and choose **Ask Kautuka**. In apps that offer text selection or sharing, select some text and look for **Ask Kautuka** in the selection menu or the Android share sheet.

After unlocking Kautuka, **Choose agent and chat** lets you continue the named conversation, start a new chat with that agent or choose another agent or chat through **Chats**. The shortcut remembers the last destination you picked with Ask Kautuka or sent a message to on this phone. Until then it offers the first available recent chat. Browsing alone leaves the shortcut unchanged.

When choosing another destination, check the shared text banner above the agent list. Tap its close icon or switch tabs to discard the pending share. The selection in the original app stays unchanged. You can share up to 16,000 characters at once.

The phone saves only the agent and conversation identifiers with the pairing. Unavailable conversations are hidden. Disconnecting the phone clears the preference. Shared text is appended to any unsent draft and stays on the phone until you tap **Send**. Check where replies go before sending. The usual account, phone lock and channel mirroring rules apply.

On phones that offer Kautuka under **Settings → Apps → Default apps → Digital assistant app**, you can choose it to open the same agent picker with the phone's assistant gesture. The gesture and available choices depend on the device. Kautuka does not read the screen or listen for a wake word.

## How chat stays current

While the phone checks for a saved connection, it shows **Reconnecting…**. Wait for that check to finish before starting a new pairing.

The phone replays the selected chat and follows its live Narad event stream. A dropped stream resumes after the last accepted event. If no events or heartbeats arrive for 45 seconds, the phone reconnects. Returning to the app checks for missed events in the open chat without resending your message. Changes in the workspace trigger updates to the chat list and the open queue. The phone also checks Inbox decisions every 30 seconds while idle in the foreground. These include device and network approvals outside the chat stream. Pull down to refresh settings after editing them elsewhere.

## Everyday settings on Android

Open **More** to choose a task. Pull down to refresh a list. Saving a change requires an online connection. When a save cannot be confirmed, refresh before repeating it. In particular, check recent workflow runs and schedules before trying a second time.

* **Memory** starts with personal memories. Edit or delete a personal copy, or select an agent at the top to manage its permissions, copy a note or change sharing for a chat. Sharing includes past and future messages. Stopping sharing leaves previous replies and personal copies intact. If a permission changed elsewhere, refresh and review the latest choices.
* **Workflows** lets you create a single reviewed task. Open a supported workflow to run it or choose **Schedule** for daily or weekday runs. The time uses the installation’s time zone. Scheduled runs require inbox approval. Use the browser to change an existing schedule, edit a workflow graph or start workflows requiring files or unsupported inputs.
* **Skills** lists installed packages. If you have permission to import, choose **Install a skill** and select a trusted ZIP. Installation adds a personal package and grants no agent access. Existing package IDs cannot be replaced here. Manage access in each agent’s **Skills** section. Use the browser for package replacement or removal.
* **Channels** manages your Telegram or Slack registration. For Telegram, create a bot with BotFather and start a private chat. For Slack, enable Socket Mode and install your Slack app before entering the tokens. Send the temporary pairing code to your bot in a private message. Saved tokens are never shown. A configured channel may still need network approval. Use **Send test message** only when you intend to send a real message.
* **Connectors** supports HTTPS servers with no authentication, a bearer token or an API key in the x-api-key header. Choose the type before entering a credential. The app tests the draft before saving. Use the browser for custom headers or more complex authentication.
* **Members** is available to administrators. Review account status and change who can import skills or connectors. Use the browser for invitations, account activation, role changes and installation recovery.

## Owner setup

### Guided setup for an unused Tailscale network

Gateway checks setup, enrollment and cleanup requests against the user's network policy before opening a public-only connection through Envoy. If cleanup cannot reach Tailscale, local revocation still takes effect immediately. Gateway retries pending device cleanup at startup and every minute.

Guided setup requires a signed Linux appliance release containing RemoteHost, CredentialsHost and Gateway network permission for public HTTPS to `api.tailscale.com`. With the Manager remote access setting unset, a local administrator can start setup in Settings. Manager waits for Gateway to signal a saved owner grant before starting the relay. Explicit `false` disables setup and the relay. Explicit `true` retains manual provisioning. Windows development bridges keep manual pairing.

[Tailscale OAuth clients](https://tailscale.com/docs/features/oauth-clients) use the client credentials flow. A normal device login does not grant network administration. Use the temporary administrator token only in the local browser.

1. Use a new, dedicated Tailscale network. Leave its default access policy unchanged and keep it empty. Avoid adding another device during setup.
2. Sign in to the local Kautuka browser as an administrator. Open **Settings → Remote access**. In the [Tailscale keys console](https://login.tailscale.com/admin/settings/keys), create an administrator API access token with the shortest lifetime available. It carries your administrative privileges. Keep it out of chat, screenshots, logs and support bundles.
3. Enter the token in the local setup form. Review the network check. Setup refuses an occupied network, other active keys and incompatible access rules. The installer can resume from the exact Kautuka policy when the network is still empty. Applying setup changes the entire default policy to permit only the mobile tag to reach the server tag on TCP 443. A concurrent change prevents overwriting the policy.
4. Choose whether to enable automatic Tailscale device removal. Basic setup retains permission to issue and revoke phone registration keys and read device inventory. Automatic removal also requires device administration and custom device posture permissions. These grant significant authority in the dedicated network. [Tailscale limits custom attributes to Premium and Enterprise](https://tailscale.com/docs/features/device-posture). Keep this option off for other plans.
5. Confirm the change. Gateway creates a restricted OAuth client in Tailscale, saves its secret in CredentialsHost and hands RemoteHost a short-lived, single-use server key. RemoteHost never receives the administrator token or OAuth secret. Refresh the device list after the server joins. Kautuka discovers the private address and can then issue invitations for the owner and members.
6. Verify revocation of the setup token in Tailscale. Revoke it yourself after a cancelled inspection, failed operation or uncertain outcome. A lost response can leave credentials in the console. Review any unused Kautuka credentials before retrying. An applied policy can remain in place after later steps fail. Do not reset a shared network to recover setup.

**Removing access.** Gateway blocks a removed phone locally first. A background job checks revoked, disabled or expired registrations every minute and retries failed network cleanup across restarts. Basic setup revokes unused keys. Remove already registered phones separately in the Tailscale console. With automatic removal, Gateway requires a unique matching enrollment marker and checks the device identity and tag again before deletion. Ambiguous matches stay pending. Manual or existing phones without a marker require manual removal in either mode.

### Recovery and migration

- **Repair connection** checks the original network using a new temporary token. The check reads policy, devices and, for older grants, client metadata. Confirm only after checking the intended operation. Revoke the temporary token on cancellation or error.
- If a server key expired before registration, Kautuka can replace it after ten minutes on an empty network if the original tagged client still exists and works. A missing runtime key can also be replaced. The relay keeps its saved node identity. A corrupt or partially written tsnet identity requires operator recovery.
- For an enrolled server, Kautuka verifies the saved node ID, address, server tag, connection, expected policy and any stored server marker. Other devices must have only the phone tag. Kautuka can rotate a revoked credential when the stored node ID proves the installation. Earlier grants without a node ID require the original active tagged client. No recovery path edits access rules or deletes devices.
- **Migrate existing setup** is for the previous owner-only JSON credential file on a manually enabled appliance. It requires a matching active tagged client and server address on a network with the exact Kautuka policy. The encrypted grant takes precedence after successful migration. Test a new invitation, then revoke the previous OAuth client in Tailscale and retire the old file. Keep the existing server state. Older phones remain paired and require manual network removal.
- If the checks fail, keep the existing network intact. A shared network, a hand-configured phone without a saved issuer, or multiple server candidates need a separate migration plan. Do not delete live phones or reset a network to bypass refusal.

### Existing networks and manual provisioning

Follow the [RemoteHost provisioning instructions](../../src/remotehost/README.md) to build and provision the optional signed role, configure the two Tailscale tags, and enable Manager. No router rule, public web address or hosted Devkrity service is needed. Keep all existing local socket permissions in place. Do not publish a container port.

1. In the local browser open Settings → Remote access. Choose the intended account. With [one-time owner setup](../../src/remotehost/README.md#one-time-owner-setup-for-automatic-phone-keys), choose the recipient and generate an invitation. Gateway asks Tailscale for a fresh single-use key using a dedicated local OAuth credential. The phone and browser receive only the temporary network key. Without that setup, enter the private server address and a short-lived, single-use mobile-tagged key manually. Review tailnet permissions independently.
2. For a nearby phone show the QR code. For an invitation away from home send the invitation privately. The recipient opens Kautuka on Android and selects **Scan QR code** or **Paste invitation**. The scanner depends on Google Play services. Treat clipboard and invitation history as sensitive.
3. The phone proves possession of its Android Keystore key. The recipient uses an existing authenticated session, under Your Profile → Devices or in the mobile Inbox, to compare the number and confirm. Only the intended account can approve. An owner issuing an invitation for someone else cannot confirm it for them. A first-time member away from home must still have a trusted signed-in session available. Never approve a number supplied solely by the person sending the invitation.
4. A local invitation lasts five minutes and an away invitation lasts up to 24 hours. Once claimed, confirm promptly. If a claim fails after network enrolment, remove the stale tailnet node and issue a new invitation and key. Network keys have a separate lifetime.
5. Remove a lost device from Kautuka and the tailnet. Pause in Kautuka blocks remote application access. It leaves the network process running. Disable the Manager option and restart to turn off the role. Protect the installation certificate, registry and node state during backup. Re-pair after an identity replacement.

## Open a private invitation on Android

Prefer **Scan QR code** from inside Kautuka when both devices are nearby. If the owner sent a private invitation and the messaging app makes it tappable, choose Kautuka to open it. If it appears as plain text, copy the complete invitation, open Kautuka yourself and select **Paste invitation**. Never paste it into a web search, URL shortener or support request.

An opened link shows **Review invitation**. Verify the displayed address with the owner through a trusted channel. The address alone cannot identify the owner. Choose **Dismiss invitation** for an unexpected request or if a member is asked to sign in as the network owner. Choose **Connect this phone** only after verification. Then compare the six digits in your existing Kautuka session. Opening a link by itself does not join a network or approve a device. A review closes after five minutes. Reopen the invitation if it is still valid. A phone waiting for approval or already paired will keep its current account.

The custom scheme `kautuka://pair#…` has [no verified app association](https://developer.android.com/privacy-and-security/risks/unsafe-use-of-deeplinks). Another app may register for it, and messaging apps and the operating system can retain links. If a link opens an unexpected app, revoke the invitation and the associated Tailscale key, review network devices and create a fresh invitation. The in-app scanner avoids routing the invitation through an external link handler. A future [verified Android App Link](https://developer.android.com/training/app-links) would require an HTTPS domain with a signing certificate association and a safe browser fallback.

The Android receiver checks the route, payload format, network address and certificate before presenting a review. The app keeps the direct invitation in process memory and passes an opaque reference to the review screen. The certificate in an invitation is supplied by its sender. These checks cannot verify who sent it.

## Appearance

Open **More → This phone → Theme**. Choose **System** to follow Android, or **Light** or **Dark** to override it on this phone. The choice is stored locally and restored when the app opens. It does not change the browser or other devices.

## Lock this phone

Under **More → This phone**, enable **App lock** and verify with Android. Returning to the app requires [biometrics or the device screen lock](https://developer.android.com/identity/sign-in/biometric-auth). Anyone who knows that screen lock can unlock Kautuka. This protects the screen. It does not disconnect the private network or pause notifications.

## Background notifications

Enable **More → This phone → Notifications** to receive generic alerts for the currently followed chat finishing, failing or stopping, new Inbox requests and revoked access. **Connection alerts** are off by default. If you enable them, Kautuka checks Gateway separately when a background refresh fails. It waits for at least three failed checks over at least 90 seconds before notifying you once. A successful check clears the alert. Android can delay or stop the background process. Kautuka uses the existing Narad stream and periodically checks for changes while the process is running. It cannot deliver events over a lost connection. Reopen the app to catch up. Existing channel notifications can help for conversations already shared with those channels. Do not rely on a phone alert for time-sensitive approval requests.

| Option | Delivery and operational cost |
| --- | --- |
| Direct connection while the app is open | Continue using authenticated Narad events and catch up when the phone reconnects. [Android Doze](https://developer.android.com/training/monitoring-device-state/doze-standby) can suspend background networking, so an idle socket cannot guarantee timely delivery. |
| Periodic direct checks | [WorkManager](https://developer.android.com/develop/background-work/background-tasks/persistent/getting-started/define-work#schedule-periodic-work) can schedule authenticated checks with no external server. Its minimum periodic interval is 15 minutes. Battery and connectivity constraints can delay checks further. Each check may need to reconnect to the private network. |
| User-started sync session | A visible foreground service could keep a connection active for a bounded session. Android 15 and later [limit dataSync services](https://developer.android.com/develop/background-work/services/fgs/timeout) for apps targeting API 35 or higher to six hours of background use per 24 hours. Bringing the app to the foreground resets that timer. This cannot provide a permanent listener. |
| Firebase Cloud Messaging | [FCM requires a trusted sender](https://firebase.google.com/docs/cloud-messaging/server-environment) authorized for the app’s Firebase project. A shared publisher sender would introduce middleware. A self-managed project would require matching app configuration and secure sender setup on each installation. Never distribute a shared project credential to phones or customer installations. |

Request [notification permission on Android 13 and later](https://developer.android.com/develop/ui/views/notifications/notification-permission) only when the user enables them. Keep lock-screen text generic, verify the paired account and fetch the current state before displaying private details. Require in-app confirmation for decisions. Stop checks and clear alerts on disconnect or confirmed revocation.

## Boundaries

RemoteHost accepts only mobile-tagged peers on its private tsnet listener. It relays TLS bytes to a dedicated Unix socket. Gateway rejects invalid TLS hosts, methods and routes before dispatching to the device endpoint. It strips untrusted identity headers before checking the certificate. Only the pairing claim can use an unregistered device certificate. For every other allowed route, Gateway checks the certificate fingerprint against its registry, verifies the active owner and revocation state, then invokes ordinary authorization. Browser tokens, cookies and forwarded identity headers do not grant phone access. The device key stays in Android Keystore. The application stores the installation pin and network state in private application storage. Do not copy these between phones.

Use the [Android build and verification guide](../../src/frontend/mobile/README.md) for preview builds. The browser and Android use Narad for session selection and creation, agent messages, replay, live updates and run commands. Settings, device management, files and network policy use Gateway HTTP endpoints. Channel delivery keeps the existing owner-DM and exact source-thread behavior. Review connected channels before sending sensitive information.

## Verification before use

The [private emulator exercise](../../src/frontend/mobile/README.md#private-emulator-exercise) checks Android pairing, a cold restart, Narad history and revocation with disposable test data. It cannot verify your tailnet permissions, appliance network policies, camera or cellular connectivity. Complete those checks separately before relying on remote access.

For Android invitation handling, install the current emulatorTest APK on an unlocked, unpaired disposable portrait emulator. In `src/frontend/mobile/android` run `pwsh -File ./test-invitation.ps1 -Serial emulator-5560` using the emulator’s actual serial. This separate exercise sends synthetic intents only to the fixture package. It checks startup, dismissal, malformed links, replacement attempts and the two invitation modes without making a claim.

## Pair an owner's own phone through the browser

Android preview 0.0.2 adds an option for an administrator who also owns the Tailscale network. In the manual setup flow, choose **My account**, then **Sign in to Tailscale on my phone**. Enter the RemoteHost private IPv4 address and create the QR code or away invitation. This invitation contains the installation certificate, address and a single-use pairing secret. Keep it private.

On your phone, scan or paste the invitation. Approve the device named **kautuka-mobile** with only **tag:kautuka-mobile** on the intended network at login.tailscale.com. Return to Kautuka within five minutes. Confirm matching numbers from an existing signed-in Kautuka session as usual. Browser sign-in establishes network membership only. It cannot approve the phone in Gateway.

For a member's phone, use a managed or manually generated single-use key. Members should never sign in as the network owner. If a sign-in succeeds but pairing fails, remove the unused device in Tailscale before repeating setup.

## Windows development listener

The Windows development launcher uses loopback TCP for its existing services. With Kautuka__RemoteAccess__Enabled=true and the default local Gateway binding, the separate mutual TLS listener uses the Unix domain socket gateway-remote/gateway-remote.sock under the native socket root. There is no additional TCP binding. The listener fails to start without Windows AF_UNIX support. An explicit Gateway listen address disables the Windows mobile listener.

This option alone cannot connect a Linux container to a native Windows socket. Development across WSL 2 needs a separate local byte relay between the two socket namespaces. Keep it restricted to the dedicated remote socket and verify that an unpaired certificate gets no account data before connecting a tailnet. The signed Linux appliance uses a direct mount and needs no Windows relay.
