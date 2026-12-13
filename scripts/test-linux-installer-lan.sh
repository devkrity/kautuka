#!/usr/bin/env bash
# Run as root on a disposable systemd Linux runner. All traffic stays on a test veth.
set -euo pipefail
script="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/kautuka-install-linux.sh.in"
export KAUTUKA_INSTALL_MANAGER_RELEASE_SOURCE_ONLY=1
source "$script"
port=24229
ns=kautuka-lan-test
address=10.253.247.1
iface=klantest0
[[ ! -e /etc/systemd/system/kautuka-lan.socket && ! -e /etc/systemd/system/kautuka-lan.service && ! -e /etc/kautuka-lan ]]
[[ ! -e /run/netns/$ns && ! -e /sys/class/net/$iface && -z "$(ss -ltnH "sport = :$port")" ]]
[[ -z "$(ip route show 10.253.247.0/30)" ]]
root="$(mktemp -d)"
echo kautuka-lan-ok > "$root/index.html"
server=''
cleanup() {
    configure_lan_access off '' || true
    if [[ -n "$server" ]]; then kill "$server" 2>/dev/null || true; fi
    ip link del "$iface" 2>/dev/null || true
    ip netns del "$ns" 2>/dev/null || true
    rm -f "$root/index.html"
    rmdir "$root"
}
trap cleanup EXIT
ip netns add "$ns"
ip link add "$iface" type veth peer name kclient0 netns "$ns"
ip addr add "$address/30" dev "$iface"
ip link set "$iface" up
ip -n "$ns" link set lo up
ip -n "$ns" addr add 10.253.247.2/30 dev kclient0
ip -n "$ns" link set kclient0 up
python3 -m http.server "$port" --bind 127.0.0.1 --directory "$root" >/dev/null 2>&1 &
server=$!
curl -fsS --noproxy '*' --retry 5 --retry-connrefused "http://127.0.0.1:$port/" >/dev/null
remote() { ip netns exec "$ns" curl -fsS --noproxy '*' --max-time 4 "http://$address:$port/"; }
if remote 2>/dev/null; then fail 'Unexpected LAN access before enabling the listener.'; fi
if resolve_lan_endpoint 127.0.0.1 2>/dev/null || resolve_lan_endpoint 0.0.0.0 2>/dev/null; then fail 'Unsafe address accepted.'; fi
# Exercise the installed-appliance command with a non-default Podman publication.
(get_service_user_home() { echo /var/empty; }; resolve_user_runtime_dir() { echo /run; }
 run_as_service_user() {
     shift 3
     [[ "$*" == 'podman port kautuka-appliance-webhost 20229/tcp' ]] || return 1
     echo "127.0.0.1:$port"
 }
 main --configure-lan "$address")
[[ "$(remote)" == kautuka-lan-ok ]]
# The same physical link can also carry routed clients outside the selected subnet.
ip -n "$ns" addr add 10.253.246.2/32 dev kclient0
ip route add 10.253.246.2/32 dev "$iface"
if ip netns exec "$ns" curl -fsS --noproxy '*' --interface 10.253.246.2 --max-time 2 "http://$address:$port/" 2>/dev/null; then
    fail 'A client outside the selected LAN subnet reached the web UI.'
fi
systemctl is-enabled --quiet kautuka-lan.socket
configure_lan_access "$address" "$port"
[[ "$(remote)" == kautuka-lan-ok ]]
# An affirmative CLI action can also turn off a previous installation's LAN access.
(main --configure-lan off)
if remote 2>/dev/null; then fail 'LAN listener still reachable after disabling it.'; fi
[[ "$(curl -fsS --noproxy '*' "http://127.0.0.1:$port/")" == kautuka-lan-ok ]]
echo 'LAN peer verified loopback isolation, forwarded HTTP, reconfiguration and disable.'
