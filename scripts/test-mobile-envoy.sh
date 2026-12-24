#!/usr/bin/env bash
# Isolated smoke test. No published port, account, API credential or tailnet mutation.
# Uses the Gateway listener's TLS policy and a single fixed test route in place of NAC.
set -euo pipefail
umask 077
image="${1:?Pass a locally cached Envoy image ID}"
[[ "$image" =~ ^[a-f0-9]{64}$ ]] || exit 2
work=$(mktemp -d)
container=
cleanup() {
    if [[ -n "$container" ]]; then podman rm -f "$container" >/dev/null; fi
    rm -f "$work/proxy"/* "$work"/ca.key "$work"/*.csr "$work"/client.* "$work"/server.*
    rmdir "$work/proxy" "$work"
}
mkdir "$work/proxy"
trap cleanup EXIT
template="$(dirname "$0")/../src/backend/Kautuka.Manager.RuntimeContainer/Hosting/NetworkAccess/envoy.gateway-connect.yaml.tmpl"
ip=$(python3 - <<'PY'
import ipaddress, socket
print(next(a[4][0] for a in socket.getaddrinfo("api.tailscale.com",443,socket.AF_INET)
           if ipaddress.ip_address(a[4][0]).is_global))
PY
)
openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -days 1 -subj /CN=fixture -keyout "$work/ca.key" -out "$work/proxy/gateway-ca.crt" 2>/dev/null
for role in server client; do
    san=URI:spiffe://kautuka.internal/gateway
    [[ "$role" != server ]] || san=IP:127.0.0.1
    openssl req -new -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -subj "/CN=$role" -keyout "$work/$role.key" -out "$work/$role.csr" 2>/dev/null
    openssl x509 -req -in "$work/$role.csr" -CA "$work/proxy/gateway-ca.crt" -CAkey "$work/ca.key" -CAcreateserial -days 1 -extfile <(echo "subjectAltName=$san") -out "$work/$role.crt"
done
mv "$work/server.key" "$work/server.crt" "$work/proxy/"
{
    printf 'static_resources:\n  listeners:\n'
    sed '/^                      typed_per_filter_config:/,$d;s/{{GATEWAY_CONNECT_IP}}/127.0.0.1/;s/{{GATEWAY_CONNECT_PORT}}/15004/;s/{{GATEWAY_STREAM_IDLE_DEADLINE}}/15s/' "$template"
    cat <<EOF
                      routes:
                        - match:
                            connect_matcher: {}
                            headers:
                              - {name: ":authority", string_match: {exact: "api.tailscale.com:443"}}
                              - {name: x-kautuka-user, string_match: {exact: owner}}
                              - {name: x-kautuka-purpose, string_match: {exact: mobile-enrollment}}
                              - {name: x-kautuka-public-only, string_match: {exact: "true"}}
                          route:
                            cluster: tailscale
                            upgrade_configs:
                              - {upgrade_type: CONNECT, connect_config: {}}
                http_filters:
                  - name: envoy.filters.http.router
                    typed_config: {"@type": type.googleapis.com/envoy.extensions.filters.http.router.v3.Router}
  clusters:
    - name: tailscale
      type: STATIC
      connect_timeout: 8s
      load_assignment:
        cluster_name: tailscale
        endpoints:
          - lb_endpoints:
              - endpoint:
                  address:
                    socket_address: {address: "$ip", port_value: 443}
EOF
} > "$work/proxy/proof.yaml"
container=$(podman run --pull=never -d --user 0 --cap-drop=all --read-only --security-opt=no-new-privileges \
    -v "$work/proxy:/etc/kautuka-connect:ro,Z" --entrypoint /usr/local/bin/envoy "$image" \
    -c /etc/kautuka-connect/proof.yaml --concurrency 1 --log-level error)
sleep 1
pid=$(podman inspect "$container" --format '{{.State.Pid}}')
if [[ "$pid" == 0 ]]; then podman logs "$container"; exit 1; fi
probe() {
    nsenter -t "$pid" -n curl --silent --show-error --max-time 15 --noproxy '' --proxy https://127.0.0.1:15004 \
        --proxy-cacert "$work/proxy/gateway-ca.crt" --proxy-cert "$work/client.crt" --proxy-key "$work/client.key" \
        --proxy-header "x-kautuka-user: $1" --proxy-header 'x-kautuka-public-only: true' \
        --proxy-header 'x-kautuka-purpose: mobile-enrollment' --output /dev/null --write-out '%{http_connect} %{http_code}' \
        https://api.tailscale.com/api/v2/tailnet/-/devices
}
denied=$(probe stranger || true)
[[ "$denied" == '404 000' ]] || { echo "Unexpected denial $denied"; exit 1; }
result=$(probe owner)
echo "Unauthenticated API probe, CONNECT and API statuses $result"
[[ "$result" == '200 401' || "$result" == '200 403' ]]
