# RemoteHost

RemoteHost is an optional Linux appliance role. It opens a private TCP 443 listener inside tsnet and copies bytes to `/run/kautuka/gateway-remote/gateway-remote.sock`. Gateway terminates TLS and authenticates mobile device keys. No application token or Gateway key belongs in the relay.

## Build and verify

Use Go 1.27.5 from this directory.

```sh
tags="$(tr -d '\r\n' < build-tags.txt)"
CGO_ENABLED=0 go test -mod=readonly -tags "$tags" ./...
CGO_ENABLED=0 GOOS=linux GOARCH=amd64 go build -mod=readonly -trimpath -buildvcs=false -tags "$tags" -o /tmp/kautuka-remotehost .
```

The executable refuses to start with unrestricted tsnet features. The release builder uses these flags when `KAUTUKA_BUILD_REMOTEHOST=1` and an appliance image prefix and runtime base are supplied. Keep this opt-in until the target updater accepts the optional sixth role. Previous five-role manifests remain valid. The signed deployment pins the image digest. Never publish a build before reviewing the additional Go distribution notices and verifying the appliance image inventory.

## Provisioning contract

- Manager requires a signed RemoteHost image. With `Kautuka__RemoteAccess__Enabled` unset, follow [guided setup](../../docs/operations/android-remote-access.md). Gateway signals owner consent through the read-only relay socket mount and hands off a one-use server key. Verification mode and explicit `false` keep the relay off. The following manual steps require explicit `true` and a Manager restart.
- Use a customer-owned tailnet with a single server tag `tag:kautuka-remotehost` and single phone tag `tag:kautuka-mobile`. Grant the phone tag TCP 443 to the server tag only. Review all other grants and ACLs because permissions add together.
- For initial enrolment, provision a short-lived, single-use, server-tagged auth key in `<stateRoot>/security/remotehost/auth-key` with mode 0600 and the Manager service account as owner. Remove it after successful enrolment. The relay persists its identity in `<stateRoot>/remotehost/tsnet`. Do not copy that directory between installations. Never pass account-level credentials or OAuth secrets to RemoteHost.
- The relay checks the server tag before opening its listener and verifies the mobile tag for each new connection. Tailnet access alone grants no Kautuka identity. Removing a phone from Kautuka must invalidate Gateway access immediately. Remove the device from the tailnet separately.

## One-time owner setup for automatic phone keys

Check that the server node appeared in the owner's Tailscale console with only `tag:kautuka-remotehost`. Note its private IPv4 address. Confirm that the mobile tag can reach only TCP 443 on this server. Each key can enrol one persistent node without a second network approval. Kautuka independently requires confirmation by the recipient.

1. In the owner's Tailscale console create a [dedicated OAuth client](https://tailscale.com/docs/features/oauth-clients) with **only** auth_keys write and **only** the tag `tag:kautuka-mobile`. Protect this credential like an installation secret. It can admit devices with that network tag.
2. Using the Manager account in a private Linux terminal, run the helper in this source directory. Substitute the installation's existing Manager state directory. The helper requires Python 3.10 or later and prompts for the server address, OAuth client ID and masked secret. Keep secrets out of command arguments and shell history.

   ```sh
   python3 setup-mobile.py /absolute/path/to/state
   ```

3. Restart Manager. Open Settings → Remote access in a local admin browser. Select the account and choose **Show QR code for 5 minutes** or create a private away invitation. If prompted by the network policy, review public HTTPS access to `api.tailscale.com` on port 443 for this owner, then retry. No network fields should appear in managed mode.
4. The recipient scans or pastes the invitation and independently compares the number on a trusted signed-in session. Only the recipient can approve it. Cancel any unexpected claim and remove the key or enrolled device from Tailscale too.

The helper writes `<stateRoot>/security/mobile-enrollment.json` with owner-only permissions. It refuses to overwrite existing files. The secret is stored locally in plaintext in that protected file. Manager mounts just this file read-only into Gateway when the signed role is enabled. Exclude it from support bundles. For rotation, revoke the old client in Tailscale, stop Manager, secure the old file outside the mount path, repeat setup and restart. Remove the file and restart to return to manual pairing.

Gateway requests a narrowly scoped OAuth token through the appliance's public-only Envoy transport and then a single-use auth key. The key request is limited to five minutes nearby or 24 hours away. Gateway rejects broader or longer-lived responses. The browser receives the single-use key in the invitation. Cancelling in Kautuka does not revoke a network key or remove a Tailscale node. If the service rejects the requested lifetime or network policy blocks the API, no usable invitation is returned.

## Manual alternative

Without the optional file, create a fresh short-lived Tailscale auth key for the phone with only `tag:kautuka-mobile`. Never use a reusable or personal account key. In the owner's local Remote access settings enter the private server address and key, choose the recipient and share the QR code or private invitation. The manual key goes from browser to phone. Account confirmation is the same in both modes.

If the phone cannot connect, check the node's tags, key expiry, membership approval and grants, then check Manager's workload verification and NAC decisions. When the network is unavailable, access Kautuka locally. The Gateway device list reports pairing status and cannot establish external reachability.

## Egress and validation

Tailscale v1.106.7 can dial explicit IP addresses in the relay map. Its `SystemDial` hook excludes DERP. A loopback-only CONNECT adapter inside the dedicated network namespace accepts exact listed names on 443 and forwards TLS only to the synthetic Envoy destination. No proxy port is published. NAC independently verifies the registered workload, SNI and public destination policy. Unlisted hosts fail closed.

`tailscale-hosts.txt` is embedded in both the Go relay and NAC. Review changes to the two control names and the [Tailscale DERP map](https://login.tailscale.com/derpmap/default) before changing it. Use the official map's node hostnames and review additions and removals. Ship both components together. A stale list may reduce availability.

The offline DERP test uses the real upstream dialer and a local pinned certificate. It does not exercise the production network. Before enabling a release, verify image admission, mounts and SELinux, approved control and relay TLS across Envoy, blocked direct UDP and arbitrary destinations, revocation during streaming, and uninterrupted local operation during a tailnet outage. Confirm that disabling the role and restarting Manager stops the relay and removes access to the remote socket.

For a real local proxy hop, put the Envoy binary in PATH and set `KAUTUKA_TEST_ENVOY=1` when running the tagged relay tests on Linux. The test launches Envoy with a loopback listener that accepts only the fixture's reviewed SNI and forwards to a temporary TLS server. It needs no tailnet credentials. The test's local routing table replaces the appliance's synthetic destination and NAC.

## Embedded tailnet integration test

On Linux, with Envoy in PATH and the build tags above, run:

```sh
KAUTUKA_TEST_ENVOY=1 CGO_ENABLED=0 go test -mod=readonly -tags "$tags,kautuka_tailnet_test" -count=3 -timeout=125s ./...
```

This starts two embedded tsnet peers, a loopback test control server, one local DERP region, a real Envoy and a mutually authenticated TLS endpoint on a Unix socket. The control service accepts fixture tags. Both peers run with the restricted RemoteHost flags so the test can direct DERP through the same proxy. The phone peer requests a session directory over the private listener. The production relay checks the peer tag and copies the encrypted bytes to the socket. This tests the data path independently of Android Keystore, Kestrel and live tailnet authorisation. The Go test control server exists only in the tagged test build.
