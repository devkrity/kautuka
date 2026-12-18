# Android remote access preview

The feature is opt-in. Keep the local browser available during setup and recovery. Use a test installation and a dedicated tailnet until live relay and device checks have passed.

## Owner setup

Follow the [RemoteHost provisioning instructions](../../src/remotehost/README.md) to build and provision the optional signed role, configure the two Tailscale tags, and enable Manager. No router rule, public web address or hosted Devkrity service is needed. Keep all existing local socket permissions in place. Do not publish a container port.

1. In the local browser open Settings → Remote access. Choose the intended account. With [one-time owner setup](../../src/remotehost/README.md#one-time-owner-setup-for-automatic-phone-keys), choose the recipient and generate an invitation. Gateway asks Tailscale for a fresh single-use key using a dedicated local OAuth credential. The phone and browser receive only the temporary network key. Without that setup, enter the private server address and a short-lived, single-use mobile-tagged key manually. Review tailnet permissions independently.
2. For a nearby phone show the QR code. For an invitation away from home send the invitation privately. The recipient opens Kautuka on Android and selects **Scan QR code** or **Paste invitation**. The scanner depends on Google Play services. Treat clipboard and invitation history as sensitive.
3. The phone proves possession of its Android Keystore key. The recipient uses an existing authenticated session, under Your Profile → Devices or in the mobile Inbox, to compare the number and confirm. Only the intended account can approve. An owner issuing an invitation for someone else cannot confirm it for them. A first-time member away from home must still have a trusted signed-in session available. Never approve a number supplied solely by the person sending the invitation.
4. A local invitation lasts five minutes and an away invitation lasts up to 24 hours. Once claimed, confirm promptly. If a claim fails after network enrolment, remove the stale tailnet node and issue a new invitation and key. Network keys have a separate lifetime.
5. Remove a lost device from Kautuka and the tailnet. Pause in Kautuka blocks remote application access. It leaves the network process running. Disable the Manager option and restart to turn off the role. Protect the installation certificate, registry and node state during backup. Re-pair after an identity replacement.

## Boundaries

RemoteHost accepts only mobile-tagged peers on its private tsnet listener. It relays TLS bytes to a dedicated Unix socket. Gateway verifies the device certificate against its registry, rechecks user and session generation, applies a route allowlist and invokes ordinary authorization. Browser tokens, cookies and forwarded identity headers do not grant phone access. The device key stays in Android Keystore. The application stores the installation pin and network state in private application storage. Do not copy these between phones.

Use the [Android build and verification guide](../../src/frontend/mobile/README.md) for preview builds. The browser and Android use Narad for session selection and creation, agent messages, replay, live updates and run commands. Settings, device management, files and network policy use Gateway HTTP endpoints. Channel delivery keeps the existing owner-DM and exact source-thread behavior. Review connected channels before sending sensitive information.

## Verification before use

The [private emulator exercise](../../src/frontend/mobile/README.md#private-emulator-exercise) checks Android pairing, a cold restart, Narad history and revocation with disposable test data. It cannot verify your tailnet permissions, appliance network policies, camera or cellular connectivity. Complete those checks separately before relying on remote access.

## Pair an owner's own phone through the browser

Android preview 0.0.2 adds an option for an administrator who also owns the Tailscale network. In the manual setup flow, choose **My account**, then **Sign in to Tailscale on my phone**. Enter the RemoteHost private IPv4 address and create the QR code or away invitation. This invitation contains the installation certificate, address and a single-use pairing secret. Keep it private.

On your phone, scan or paste the invitation. Approve the device named **kautuka-mobile** with only **tag:kautuka-mobile** on the intended network at login.tailscale.com. Return to Kautuka within five minutes. Confirm matching numbers from an existing signed-in Kautuka session as usual. Browser sign-in establishes network membership only. It cannot approve the phone in Gateway.

For a member's phone, use a managed or manually generated single-use key. Members should never sign in as the network owner. If a sign-in succeeds but pairing fails, remove the unused device in Tailscale before repeating setup.

## Windows development listener

The Windows development launcher uses loopback TCP for its existing services. With Kautuka__RemoteAccess__Enabled=true and the default local Gateway binding, the separate mutual TLS listener uses the Unix domain socket gateway-remote/gateway-remote.sock under the native socket root. There is no additional TCP binding. The listener fails to start without Windows AF_UNIX support. An explicit Gateway listen address disables the Windows mobile listener.

This option alone cannot connect a Linux container to a native Windows socket. Development across WSL 2 needs a separate local byte relay between the two socket namespaces. Keep it restricted to the dedicated remote socket and verify that an unpaired certificate gets no account data before connecting a tailnet. The signed Linux appliance uses a direct mount and needs no Windows relay.
