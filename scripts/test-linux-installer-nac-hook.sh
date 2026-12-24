#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
temp_root="$(mktemp -d)"
trap 'rm -rf "$temp_root"' EXIT

KAUTUKA_INSTALL_MANAGER_RELEASE_SOURCE_ONLY=1 source "$repo_root/scripts/kautuka-install-linux.sh.in"

mkdir -p "$temp_root/payload/scripts"
hook="$temp_root/payload/scripts/kautuka-oci-hook"
if (require_native_hook "$temp_root/payload") 2>/dev/null; then exit 1; fi
ln -s /bin/true "$hook"
if (require_native_hook "$temp_root/payload") 2>/dev/null; then exit 1; fi
unlink "$hook"
install -m 0755 /bin/true "$hook"
require_native_hook "$temp_root/payload"
chmod 0644 "$hook"
if (require_native_hook "$temp_root/payload") 2>/dev/null; then exit 1; fi

# Exercise the installer with isolated paths and no host service mutations.
ensure_subid_entry() { :; }
ensure_rootless_idmap_helpers() { :; }
ensure_nac_prerequisites() { :; }
chown() { :; }
loginctl() { :; }
validate_linger_enabled() { :; }
install_user_manager_restart_dropin() { :; }
systemctl() { :; }
run_as_service_user() { :; }
mkdir -p "$temp_root/runtime"
ensure_rootless_podman_ready "$(id -un)" "$(id -gn)" "$temp_root/home" "$temp_root/runtime"
python3 - "$temp_root/home/.config/containers/containers.conf.d/99-kautuka-hooks.conf" "$temp_root/home/.config/containers/hooks.d" <<'PY'
import sys, tomllib
with open(sys.argv[1], 'rb') as config:
    hooks = tomllib.load(config)['engine']['hooks_dir']
assert hooks == [sys.argv[2], {'append': True}], hooks
PY

# Stop the uninstall after its hook cleanup; record file removals instead of
# touching service files, so this exercises the actual uninstall path safely.
removals="$temp_root/uninstall-removals"
(
  get_service_user_home() { printf '%s\n' "$temp_root/home"; }
  resolve_user_runtime_dir() { printf '%s\n' "$temp_root/runtime"; }
  best_effort_user_systemctl() { :; }
  best_effort_run_as_service_user() { :; }
  best_effort_remove_file() { printf '%s\n' "$1" >> "$removals"; }
  best_effort_remove_dir_if_empty() { exit 0; }
  uninstall_release "$temp_root/install" "$temp_root/state" "$temp_root/visible" kautuka.service "$(id -un)" false
)
grep -Fxq "$temp_root/home/.config/containers/hooks.d/kautuka_workload.nft.json.tmpl" "$removals"
grep -Fxq "$temp_root/home/.config/containers/hooks.d/kautuka_package_proxy.nft.json.tmpl" "$removals"

echo 'Linux installer NAC hook payload checks passed.'
