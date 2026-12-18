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

- Manager requires a signed RemoteHost image and `Kautuka__RemoteAccess__Enabled=true`. Verification mode never activates the relay. Restart Manager to apply the setting.
- Use a customer-owned tailnet with a single server tag `tag:kautuka-remotehost` and single phone tag `tag:kautuka-mobile`. Grant the phone tag TCP 443 to the server tag only. Review all other grants and ACLs because permissions add together.
- For initial enrolment, provision a short-lived, single-use, server-tagged auth key in `<stateRoot>/security/remotehost/auth-key` with mode 0600 and the Manager service account as owner. Remove it after successful enrolment. The relay persists its identity in `<stateRoot>/remotehost/tsnet`. Do not copy that directory between installations. Never pass account-level credentials or OAuth secrets to RemoteHost.
- The relay checks the server tag before opening its listener and verifies the mobile tag for each new connection. Tailnet access alone grants no Kautuka identity. Removing a phone from Kautuka must invalidate Gateway access immediately. Remove the device from the tailnet separately.

## Connect a phone

1. Check that the `kautuka` node appeared in the owner's Tailscale console with only `tag:kautuka-remotehost`. Note its private IPv4 address. Confirm that network rules restrict the mobile tag to this service.
2. Create a separate short-lived, single-use Tailscale auth key with only `tag:kautuka-mobile` for this phone. Never share a reusable or personal account key. This manual provisioning step is currently required for each new phone.
3. Open Remote access in the local Kautuka settings. Enter the private address and phone key. Display the QR code and scan it from the intended phone. Treat the QR code and any invitation text as credentials.
4. Independently compare the confirmation code on both screens. Approve only when the phone, user and code match. An invitation that expires in Kautuka does not invalidate its separate network key. Cancel an unexpected claim and remove the key or enrolled device in Tailscale too.

If the phone cannot connect, check the node's tags, key expiry, membership approval and grants, then check Manager's workload verification and NAC decisions. When the network is unavailable, access Kautuka locally. The Gateway device list reports pairing status and cannot establish external reachability.

## Egress and validation

Tailscale v1.106.7 can dial explicit IP addresses in the relay map. Its `SystemDial` hook excludes DERP. A loopback-only CONNECT adapter inside the dedicated network namespace accepts exact listed names on 443 and forwards TLS only to the synthetic Envoy destination. No proxy port is published. NAC independently verifies the registered workload, SNI and public destination policy. Unlisted hosts fail closed.

`tailscale-hosts.txt` is embedded in both the Go relay and NAC. Review changes to the two control names and the [Tailscale DERP map](https://login.tailscale.com/derpmap/default) before changing it. Use the official map's node hostnames and review additions and removals. Ship both components together. A stale list may reduce availability.

The offline DERP test uses the real upstream dialer and a local pinned certificate. It does not exercise the production network. Before enabling a release, verify image admission, mounts and SELinux, approved control and relay TLS across Envoy, blocked direct UDP and arbitrary destinations, revocation during streaming, and uninterrupted local operation during a tailnet outage. Confirm that disabling the role and restarting Manager stops the relay and removes access to the remote socket.

For a real local proxy hop, put the Envoy binary in PATH and set `KAUTUKA_TEST_ENVOY=1` when running the tagged relay tests on Linux. The test launches Envoy with a loopback listener that accepts only the fixture's reviewed SNI and forwards to a temporary TLS server. It needs no tailnet credentials. The test's local routing table replaces the appliance's synthetic destination and NAC.
