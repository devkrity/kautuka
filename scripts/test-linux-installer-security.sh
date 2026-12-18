#!/usr/bin/env bash
set -euo pipefail

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
root_dir="$(cd "$script_dir/.." && pwd)"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT

openssl ecparam -name prime256v1 -genkey -noout -out "$tmp/private.pem"
openssl pkey -in "$tmp/private.pem" -pubout -out "$tmp/public.pem" >/dev/null 2>&1
bash "$script_dir/generate-linux-installer.sh" \
  --output "$tmp/generated-kautuka-install-linux.sh" \
  --version '0.1.20-preview.1' \
  --release-channel preview \
  --artifact-url 'https://github.com/devkrity/kautuka/releases/download/v0.1.20-preview.1/kautuka-linux-amd64.tar.gz' \
  --manifest-url 'https://github.com/devkrity/kautuka/releases/download/v0.1.20-preview.1/kautuka-platform-release.json' \
  --manifest-public-key "$tmp/public.pem"
bash -n "$tmp/generated-kautuka-install-linux.sh"
(
  source "$tmp/generated-kautuka-install-linux.sh"
  images="$tmp/role-fixtures"
  mkdir "$images"
  for role in credentialshost channelhost gateway webhost updateservice; do
    printf 'fixture' > "$images/$role.tar"
  done
  printf '%s\n' '{"applianceDeployment":{"services":{}}}' > "$tmp/local.json"
  printf '%s\n' '{"applianceDeployment":{"services":{"remotehost":{}}}}' > "$tmp/mobile.json"
  validate_appliance_image_payload "$images" "$tmp/local.json"
  expect_rejection() {
    if (validate_appliance_image_payload "$images" "$1") 2>/dev/null; then
      echo 'Installer accepted a mismatched or unsafe relay archive.' >&2
      exit 1
    fi
  }
  expect_rejection "$tmp/mobile.json"
  ln -s gateway.tar "$images/remotehost.tar"
  expect_rejection "$tmp/mobile.json"
  expect_rejection "$tmp/local.json"
  unlink "$images/remotehost.tar"
  printf 'fixture' > "$images/remotehost.tar"
  expect_rejection "$tmp/local.json"
  validate_appliance_image_payload "$images" "$tmp/mobile.json"
)
bash "$script_dir/generate-linux-installer.sh" \
  --output "$tmp/wsl-bootstrap.sh" --version '0.1.20-preview.1' \
  --release-channel preview --release-tag 'v0.1.20-preview.1' --manifest-public-key "$tmp/public.pem"
(
  source "$tmp/wsl-bootstrap.sh"
  require_root() { :; }
  require_command() { :; }
  resolve_github_release_candidate() { fail 'WSL bootstrap must not discover the latest release'; }
  curl() {
    [[ "${!#}" == 'https://github.com/devkrity/kautuka/releases/download/v0.1.20-preview.1/kautuka-platform-release.json' ]] ||
      fail 'WSL bootstrap requested an unexpected URL'
    printf '%s\n' '{"releaseTag":"v0.1.20-preview.2","releaseId":"v0.1.20-preview.2","version":"0.1.20-preview.2","channel":"preview","sourceSha":"0123456789012345678901234567890123456789","signature":{"url":"https://github.com/devkrity/kautuka/releases/download/v0.1.20-preview.2/kautuka-platform-release.sig"},"artifacts":[{"name":"kautuka-linux-amd64.tar.gz","url":"https://github.com/devkrity/kautuka/releases/download/v0.1.20-preview.2/kautuka-linux-amd64.tar.gz"}]}' > "${@: -2:1}"
  }
  base_install_main --yes
) > "$tmp/wsl-bootstrap.log" 2>&1 && {
  echo 'error: WSL bootstrap accepted a different release.' >&2
  exit 1
}
grep -q 'signed release manifest version does not match requested version' "$tmp/wsl-bootstrap.log"
if sh "$tmp/generated-kautuka-install-linux.sh" --help >"$tmp/wrong-shell.stdout" 2>"$tmp/wrong-shell.stderr"; then
  echo 'error: generated Linux installer unexpectedly ran under sh.' >&2
  exit 1
fi
grep -q 'requires Bash' "$tmp/wrong-shell.stderr" || {
  echo 'error: invoking the generated installer through sh did not explain the Bash requirement.' >&2
  cat "$tmp/wrong-shell.stderr" >&2
  exit 1
}
grep -q '^verify_linux_release() {' "$tmp/generated-kautuka-install-linux.sh"
verification_line="$(grep -nF 'verify_linux_release "${verification_args[@]}"' "$tmp/generated-kautuka-install-linux.sh" | head -n 1 | cut -d: -f1)"
mutation_line="$(grep -n 'ensure_service_account "$service_user"' "$tmp/generated-kautuka-install-linux.sh" | tail -n 1 | cut -d: -f1)"
[[ "$verification_line" =~ ^[0-9]+$ && "$mutation_line" =~ ^[0-9]+$ && "$verification_line" -lt "$mutation_line" ]] || {
  echo 'error: generated installer does not verify the signed release before account creation.' >&2
  exit 1
}

handoff_line="$(grep -nF 'install_verified_release_metadata "$version_root" "$manifest_path" "$signature_path" "$appliance_image_payload"' "$tmp/generated-kautuka-install-linux.sh" | cut -d: -f1)"
activation_line="$(grep -nF 'mv -Tf "$next_link" "$current_link"' "$tmp/generated-kautuka-install-linux.sh" | tail -n 1 | cut -d: -f1)"
[[ "$handoff_line" =~ ^[0-9]+$ && "$activation_line" =~ ^[0-9]+$ && "$verification_line" -lt "$handoff_line" && "$handoff_line" -lt "$activation_line" ]] || {
  echo 'error: Linux installer must pass verified release bytes to Manager before switching versions.' >&2
  exit 1
}
image_validation_line="$(grep -nF 'validate_appliance_image_payload "$tmp_root/extracted/service-images"' "$tmp/generated-kautuka-install-linux.sh" | cut -d: -f1)"
image_handoff_line="$(grep -nF 'install_appliance_image_payload "$tmp_root/extracted/service-images" "$version_root"' "$tmp/generated-kautuka-install-linux.sh" | cut -d: -f1)"
image_prepare_line="$(grep -nF '"$version_root/kautuka-manager" --prepare-appliance-images --candidate-version "$version"' "$tmp/generated-kautuka-install-linux.sh" | cut -d: -f1)"
appliance_stop_line="$(grep -nF 'stop_existing_kautuka_runtime "$service_user" "$service_home" "$xdg_runtime_dir"' "$tmp/generated-kautuka-install-linux.sh" | tail -n 1 | cut -d: -f1)"
helper_install_line="$(grep -nF 'install_apply_release_helper "$tmp_root/extracted"' "$tmp/generated-kautuka-install-linux.sh" | cut -d: -f1)"
[[ "$verification_line" -lt "$image_validation_line" && "$image_validation_line" -lt "$image_handoff_line" &&
   "$image_handoff_line" -lt "$image_prepare_line" && "$image_prepare_line" -lt "$appliance_stop_line" &&
   "$appliance_stop_line" -lt "$helper_install_line" && "$helper_install_line" -lt "$activation_line" ]] || {
  echo 'error: Linux installer must prepare signed appliance images before stopping services and selecting the release.' >&2
  exit 1
}
native_hook_check_line="$(grep -nF "fail 'signed appliance release requires an executable native OCI hook'" "$tmp/generated-kautuka-install-linux.sh" | cut -d: -f1)"
native_hook_registration_line="$(grep -nF " '/opt/kautuka/manager/current/scripts/kautuka-oci-hook' " "$tmp/generated-kautuka-install-linux.sh" | cut -d: -f1)"
[[ "$image_handoff_line" -lt "$native_hook_check_line" && "$native_hook_check_line" -lt "$appliance_stop_line" &&
   "$activation_line" -lt "$native_hook_registration_line" ]] || {
  echo 'error: Linux installer must validate the native hook before shutdown and register it for the selected release.' >&2
  exit 1
}
user_target_line="$(grep -nF 'install_user_target_unit "$unit_dir" "$activation_target_units"' "$tmp/generated-kautuka-install-linux.sh" | cut -d: -f1)"
user_target_owner_line="$(grep -nF 'chown -R "$service_user:$service_group" "$unit_dir"' "$tmp/generated-kautuka-install-linux.sh" | cut -d: -f1)"
appliance_enable_line="$(grep -nF 'systemctl --user enable --now "${installed_units[@]}"' "$tmp/generated-kautuka-install-linux.sh" | cut -d: -f1)"
[[ "$user_target_line" -lt "$user_target_owner_line" && "$user_target_owner_line" -lt "$appliance_enable_line" ]]
(
  source "$tmp/generated-kautuka-install-linux.sh"
  getenforce() { echo Enforcing; }
  restorecon() { return 0; }
  semanage() { printf '%s\n' "$*" >> "$tmp/selinux-contexts"; }
  ensure_selinux_runtime_exec_policy true
  grep -Fxq 'fcontext -a -t container_file_t /run/kautuka-db-writer\.lock' "$tmp/selinux-contexts"
  grep -Fxq 'fcontext -a -t container_file_t /run/kautuka-helper-run\.lock' "$tmp/selinux-contexts"
  grep -Fq "'z /run/kautuka-helper-run.lock - - - -'" "$tmp/generated-kautuka-install-linux.sh"
  grep -Fq "'z /run/kautuka-db-writer.lock - - - -'" "$tmp/generated-kautuka-install-linux.sh"
  mkdir "$tmp/hooks"
  install_oci_hook_registration "$tmp/hooks" '/opt/kautuka/manager/current/scripts/kautuka-oci-hook' "$(id -u)" "$(id -g)"
  python3 - "$tmp/hooks/kautuka_hook.json" <<'PY'
import json
import sys

with open(sys.argv[1], encoding="utf-8") as stream:
    assert json.load(stream) == {
        "version": "1.0.0",
        "hook": {"path": "/opt/kautuka/manager/current/scripts/kautuka-oci-hook", "timeout": 45},
        "when": {"always": True},
        "stages": ["createRuntime"],
    }
PY
)

mock_bin="$tmp/mock-bin"
mkdir -p "$mock_bin"
cat > "$mock_bin/gh" <<'MOCK_GH'
#!/usr/bin/env bash
set -euo pipefail
[[ "$1 $2" == 'attestation verify' && "$4 $5" == '--repo devkrity/kautuka' && "$6 $7" == '--signer-workflow devkrity/kautuka/.github/workflows/release-build-platform-assets.yml' ]]
actual="$(sha256sum "$3" | awk '{print $1}')"
[[ "$actual" == "$EXPECTED_ATTESTED_INSTALLER_SHA256" ]]
MOCK_GH
cat > "$mock_bin/sudo" <<'MOCK_SUDO'
#!/usr/bin/env bash
set -euo pipefail
[[ "$1" == 'bash' ]]
shift
exec bash "$@"
MOCK_SUDO
chmod +x "$mock_bin/gh" "$mock_bin/sudo"
cat > "$tmp/test-installer.sh" <<'INSTALLER'
#!/usr/bin/env bash
printf 'executed\n' > "$EXECUTED_INSTALLER_MARKER"
INSTALLER
attested_installer_hash="$(sha256sum "$tmp/test-installer.sh" | awk '{print $1}')"
PATH="$mock_bin:$PATH" EXPECTED_ATTESTED_INSTALLER_SHA256="$attested_installer_hash" EXECUTED_INSTALLER_MARKER="$tmp/installer-executed" \
  bash "$script_dir/install-verified-linux.sh" "$tmp/test-installer.sh" >/dev/null
[[ -f "$tmp/installer-executed" ]]
printf '# substituted\n' >> "$tmp/test-installer.sh"
rm -f "$tmp/installer-executed"
if PATH="$mock_bin:$PATH" EXPECTED_ATTESTED_INSTALLER_SHA256="$attested_installer_hash" EXECUTED_INSTALLER_MARKER="$tmp/installer-executed" \
  bash "$script_dir/install-verified-linux.sh" "$tmp/test-installer.sh" >/dev/null 2>&1; then
  echo 'error: substituted Linux installer unexpectedly passed provenance verification.' >&2
  exit 1
fi
[[ ! -e "$tmp/installer-executed" ]] || { echo 'error: substituted installer executed before provenance rejection.' >&2; exit 1; }

printf 'known release archive bytes\n' > "$tmp/kautuka-linux-amd64.tar.gz"
artifact_hash="$(sha256sum "$tmp/kautuka-linux-amd64.tar.gz" | awk '{print $1}')"
artifact_size="$(stat -c '%s' "$tmp/kautuka-linux-amd64.tar.gz")"
tag='v0.1.20-preview.1'
version='0.1.20-preview.1'
channel='preview'
artifact_url="https://github.com/devkrity/kautuka/releases/download/${tag}/kautuka-linux-amd64.tar.gz"
signature_url="https://github.com/devkrity/kautuka/releases/download/${tag}/kautuka-platform-release.sig"
source_sha='0123456789abcdef0123456789abcdef01234567'

redirect_installer_lock_to_tmp() {
  local installer="$1"
  sed -i "s|/run/kautuka-apply.lock|$tmp/kautuka-apply.lock|" "$installer"
}

write_manifest() {
  local output="$1" manifest_version="${2:-$version}" manifest_channel="${3:-$channel}" manifest_tag="${4:-$tag}" manifest_url="$artifact_url" manifest_signature_url="$signature_url" manifest_source_sha="${7:-$source_sha}"
  if [[ -n "${5:-}" ]]; then manifest_url="$5"; fi
  if [[ -n "${6:-}" ]]; then manifest_signature_url="$6"; fi
  python3 - "$output" "$manifest_version" "$manifest_channel" "$manifest_tag" "$manifest_url" "$manifest_signature_url" "$artifact_hash" "$artifact_size" "$manifest_source_sha" <<'PY'
import json
import sys

output, version, channel, tag, artifact_url, signature_url, sha256, size, source_sha = sys.argv[1:]
manifest = {
    'schemaVersion': 2,
    'releaseId': tag,
    'version': version,
    'channel': channel,
    'releaseTag': tag,
    'sourceSha': source_sha,
    'signature': {'algorithm': 'ecdsa-p256-sha256', 'format': 'base64', 'url': signature_url},
    'artifacts': [{'name': 'kautuka-linux-amd64.tar.gz', 'platform': 'linux-x64', 'url': artifact_url, 'sha256': sha256, 'size': int(size)}],
}
with open(output, 'w', encoding='utf-8') as stream:
    json.dump(manifest, stream, indent=2)
    stream.write('\n')
PY
}

write_manifest "$tmp/manifest.json"
openssl dgst -sha256 -sign "$tmp/private.pem" -out "$tmp/signature.der" "$tmp/manifest.json"
base64 -w0 "$tmp/signature.der" > "$tmp/signature.sig"

run_preflight() {
  local manifest="$1" signature="$2" archive="$3" expected_version="${4:-$version}" expected_channel="${5:-$channel}" expected_tag="${6:-$tag}" expected_url="${7:-$artifact_url}" marker="$8" expected_source_sha="${9:-}"
  env VERIFIER="$script_dir/verify-linux-release.sh" MANIFEST="$manifest" SIGNATURE="$signature" PUBLIC_KEY="$tmp/public.pem" ARCHIVE="$archive" \
    VERSION="$expected_version" CHANNEL="$expected_channel" TAG="$expected_tag" ARTIFACT_URL="$expected_url" SIGNATURE_URL="$signature_url" MARKER="$marker" SOURCE_SHA="$expected_source_sha" \
    bash -c 'source "$VERIFIER"; args=(--manifest "$MANIFEST" --signature "$SIGNATURE" --public-key "$PUBLIC_KEY" --archive "$ARCHIVE" --version "$VERSION" --channel "$CHANNEL" --tag "$TAG" --artifact-name kautuka-linux-amd64.tar.gz --artifact-url "$ARTIFACT_URL" --signature-url "$SIGNATURE_URL"); if [[ -n "$SOURCE_SHA" ]]; then args+=(--source-sha "$SOURCE_SHA"); fi; verify_linux_release "${args[@]}" && touch "$MARKER"'
}

expect_failure_before_mutation() {
  local label="$1" manifest="$2" signature="$3" archive="$4" expected_version="${5:-$version}" expected_channel="${6:-$channel}" expected_tag="${7:-$tag}" expected_url="${8:-$artifact_url}" expected_source_sha="${9:-}"
  local marker="$tmp/${label}.persistent-mutation"
  rm -f "$marker"
  if run_preflight "$manifest" "$signature" "$archive" "$expected_version" "$expected_channel" "$expected_tag" "$expected_url" "$marker" "$expected_source_sha"; then
    echo "error: expected $label to fail before persistent mutation." >&2
    exit 1
  fi
  [[ ! -e "$marker" ]] || { echo "error: $label ran past verification." >&2; exit 1; }
}

run_preflight "$tmp/manifest.json" "$tmp/signature.sig" "$tmp/kautuka-linux-amd64.tar.gz" "$version" "$channel" "$tag" "$artifact_url" "$tmp/valid.marker"
[[ -f "$tmp/valid.marker" ]]
run_preflight "$tmp/manifest.json" "$tmp/signature.sig" "$tmp/kautuka-linux-amd64.tar.gz" "$version" "$channel" "$tag" "$artifact_url" "$tmp/source-sha-valid.marker" "$source_sha"
[[ -f "$tmp/source-sha-valid.marker" ]]

printf 'tampered' >> "$tmp/manifest.json"
expect_failure_before_mutation tampered-manifest "$tmp/manifest.json" "$tmp/signature.sig" "$tmp/kautuka-linux-amd64.tar.gz"
write_manifest "$tmp/manifest.json"
printf 'bad-signature\n' > "$tmp/signature.sig"
expect_failure_before_mutation unsigned-manifest "$tmp/manifest.json" "$tmp/signature.sig" "$tmp/kautuka-linux-amd64.tar.gz"
openssl dgst -sha256 -sign "$tmp/private.pem" -out "$tmp/signature.der" "$tmp/manifest.json"
base64 -w0 "$tmp/signature.der" > "$tmp/signature.sig"
printf 'substituted archive\n' > "$tmp/substituted.tar.gz"
expect_failure_before_mutation wrong-digest "$tmp/manifest.json" "$tmp/signature.sig" "$tmp/substituted.tar.gz"

for identity in version channel tag artifact-url; do
  write_manifest "$tmp/manifest.json"
  openssl dgst -sha256 -sign "$tmp/private.pem" -out "$tmp/signature.der" "$tmp/manifest.json"
  base64 -w0 "$tmp/signature.der" > "$tmp/signature.sig"
  case "$identity" in
    version) expect_failure_before_mutation mismatched-version "$tmp/manifest.json" "$tmp/signature.sig" "$tmp/kautuka-linux-amd64.tar.gz" '0.1.20-preview.2' ;;
    channel) expect_failure_before_mutation mismatched-channel "$tmp/manifest.json" "$tmp/signature.sig" "$tmp/kautuka-linux-amd64.tar.gz" "$version" stable ;;
    tag) expect_failure_before_mutation mismatched-tag "$tmp/manifest.json" "$tmp/signature.sig" "$tmp/kautuka-linux-amd64.tar.gz" "$version" "$channel" 'v0.1.20-preview.2' ;;
    artifact-url) expect_failure_before_mutation mismatched-artifact-url "$tmp/manifest.json" "$tmp/signature.sig" "$tmp/kautuka-linux-amd64.tar.gz" "$version" "$channel" "$tag" 'https://github.com/devkrity/kautuka/releases/download/v0.1.20-preview.2/kautuka-linux-amd64.tar.gz' ;;
  esac
done
write_manifest "$tmp/manifest.json"
openssl dgst -sha256 -sign "$tmp/private.pem" -out "$tmp/signature.der" "$tmp/manifest.json"
base64 -w0 "$tmp/signature.der" > "$tmp/signature.sig"
expect_failure_before_mutation mismatched-source-sha "$tmp/manifest.json" "$tmp/signature.sig" "$tmp/kautuka-linux-amd64.tar.gz" "$version" "$channel" "$tag" "$artifact_url" 'fedcba9876543210fedcba9876543210fedcba98'

# Exercise the generated installer's real main path. All persistent system
# commands are replaced with hermetic stubs; groupadd records and stops at the
# first account-mutation boundary. Only the signed valid case may reach it.
main_manifest_url="https://github.com/devkrity/kautuka/releases/download/${tag}/kautuka-platform-release.json"
bash "$script_dir/generate-linux-installer.sh" \
  --output "$tmp/generated-main-installer.sh" \
  --version "$version" \
  --release-channel "$channel" \
  --artifact-url "$artifact_url" \
  --manifest-url "$main_manifest_url" \
  --manifest-public-key "$tmp/public.pem"
redirect_installer_lock_to_tmp "$tmp/generated-main-installer.sh"
bash -n "$tmp/generated-main-installer.sh"

main_mock_bin="$tmp/main-mock-bin"
mkdir -p "$main_mock_bin"
mkdir -p "$tmp/github-release-python-mock"
cat > "$tmp/github-release-python-mock/sitecustomize.py" <<'MOCK_GITHUB_RELEASES'
import io
import json
import os
import urllib.parse
import urllib.request

def mocked_urlopen(request, timeout=None):
    page = urllib.parse.parse_qs(urllib.parse.urlparse(request.full_url).query).get('page', ['1'])[0]
    tag = os.environ['MOCK_GH_RELEASE_TAG']
    rows = [{'tag_name': tag, 'draft': False, 'prerelease': '-preview.' in tag, 'published_at': '2026-10-29T00:00:00Z'}] if page == '1' else []
    return io.BytesIO(json.dumps(rows).encode())

urllib.request.urlopen = mocked_urlopen
MOCK_GITHUB_RELEASES
cat > "$main_mock_bin/curl" <<'MOCK_CURL'
#!/usr/bin/env bash
set -euo pipefail
output=''
url=''
while [[ $# -gt 0 ]]; do
  case "$1" in
    --output) output="$2"; shift 2 ;;
    --*) shift ;;
    *) url="$1"; shift ;;
  esac
done
[[ -n "$output" && -n "$url" ]]
printf '%s\n' "$(dirname "$output")" >> "$MAIN_TMP_ROOT_LOG"
printf '%s\n' "$url" >> "$MAIN_DOWNLOAD_LOG"
case "$url" in
  *.json|*/manifest) cat "$MAIN_MANIFEST_SOURCE" > "$output" ;;
  *.sig) cat "$MAIN_SIGNATURE_SOURCE" > "$output" ;;
  *.tar.gz) cat "$MAIN_ARCHIVE_SOURCE" > "$output" ;;
  *) echo "unexpected test download URL: $url" >&2; exit 90 ;;
esac
MOCK_CURL
cat > "$main_mock_bin/getent" <<'MOCK_GETENT'
#!/usr/bin/env bash
exit 2
MOCK_GETENT
cat > "$main_mock_bin/groupadd" <<'MOCK_GROUPADD'
#!/usr/bin/env bash
set -euo pipefail
printf 'groupadd %s\n' "$*" >> "$MAIN_MUTATION_LOG"
exit 97
MOCK_GROUPADD
for command_name in systemctl loginctl install useradd usermod chown chmod mkdir mv ln; do
  cat > "$main_mock_bin/$command_name" <<'MOCK_MUTATION'
#!/usr/bin/env bash
set -euo pipefail
printf '%s %s\n' "${0##*/}" "$*" >> "$MAIN_MUTATION_LOG"
exit 98
MOCK_MUTATION
done
real_rm_path="$(command -v rm)"
cat > "$main_mock_bin/rm" <<'MOCK_RM'
#!/usr/bin/env bash
set -euo pipefail
for path in "$@"; do
  case "$path" in
    -*) ;;
    "$MAIN_ALLOWED_TMP_ROOT"/*) ;;
    *) printf 'rm %s\n' "$*" >> "$MAIN_MUTATION_LOG"; exit 98 ;;
  esac
done
exec "$REAL_RM_PATH" "$@"
MOCK_RM
for command_name in tar runuser podman sudo; do
  cat > "$main_mock_bin/$command_name" <<'MOCK_FORBIDDEN'
#!/usr/bin/env bash
printf 'unexpected %s invocation\n' "${0##*/}" >&2
exit 99
MOCK_FORBIDDEN
done
chmod +x "$main_mock_bin"/*
mkdir -p "$tmp/main-installer-tmp"

write_manifest "$tmp/main-valid-manifest.json"
openssl dgst -sha256 -sign "$tmp/private.pem" -out "$tmp/main-valid-signature.der" "$tmp/main-valid-manifest.json"
base64 -w0 "$tmp/main-valid-signature.der" > "$tmp/main-valid-signature.sig"

run_generated_main() {
  local manifest="$1" signature="$2" archive="$3"
  run_generated_main_with_installer "$tmp/generated-main-installer.sh" "$manifest" "$signature" "$archive"
}

run_generated_main_with_installer() {
  local generated_installer="$1" manifest="$2" signature="$3" archive="$4"
  shift 4
  local -a runner_command=(env \
    "PATH=$main_mock_bin:$PATH" \
    "PYTHONPATH=$tmp/github-release-python-mock" \
    "MOCK_GH_RELEASE_TAG=$tag" \
    "GENERATED_INSTALLER=$generated_installer" \
    "MAIN_MANIFEST_SOURCE=$manifest" \
    "MAIN_SIGNATURE_SOURCE=$signature" \
    "MAIN_ARCHIVE_SOURCE=$archive" \
    "MAIN_DOWNLOAD_LOG=$tmp/main-downloads.log" \
    "MAIN_TMP_ROOT_LOG=$tmp/main-temp-roots.log" \
    "MAIN_MUTATION_LOG=$tmp/main-mutations.log" \
    "MAIN_ALLOWED_TMP_ROOT=$tmp/main-installer-tmp" \
    "TMPDIR=$tmp/main-installer-tmp" \
    "REAL_RM_PATH=$real_rm_path" \
    bash -c 'set -euo pipefail; source "$GENERATED_INSTALLER"; require_root() { return 0; }; main "$@"' \
    kautuka-installer-test-run \
    --service-user "kautuka-installer-test-$$" \
    "$@")
  "${runner_command[@]}"
}

expect_main_rejected_before_account_mutation() {
  local label="$1" manifest="$2" signature="$3" archive="$4"
  : > "$tmp/main-mutations.log"
  : > "$tmp/main-temp-roots.log"
  if run_generated_main "$manifest" "$signature" "$archive" >/dev/null 2>&1; then
    echo "error: generated installer main accepted $label." >&2
    exit 1
  fi
  [[ ! -s "$tmp/main-mutations.log" ]] || { echo "error: generated installer reached a system mutation for $label." >&2; exit 1; }
  local installer_tmp_root
  installer_tmp_root="$(tail -n 1 "$tmp/main-temp-roots.log")"
  [[ -n "$installer_tmp_root" && ! -e "$installer_tmp_root" ]] || {
    echo "error: generated installer did not clean its temporary directory after rejecting $label." >&2
    exit 1
  }
}

cp "$tmp/main-valid-manifest.json" "$tmp/main-tampered-manifest.json"
printf 'tampered' >> "$tmp/main-tampered-manifest.json"
expect_main_rejected_before_account_mutation \
  tampered-main-manifest "$tmp/main-tampered-manifest.json" "$tmp/main-valid-signature.sig" "$tmp/kautuka-linux-amd64.tar.gz"
printf 'invalid signature\n' > "$tmp/main-invalid-signature.sig"
expect_main_rejected_before_account_mutation \
  unsigned-main-manifest "$tmp/main-valid-manifest.json" "$tmp/main-invalid-signature.sig" "$tmp/kautuka-linux-amd64.tar.gz"
expect_main_rejected_before_account_mutation \
  main-wrong-digest "$tmp/main-valid-manifest.json" "$tmp/main-valid-signature.sig" "$tmp/substituted.tar.gz"

: > "$tmp/main-mutations.log"
: > "$tmp/main-temp-roots.log"
set +e
run_generated_main "$tmp/main-valid-manifest.json" "$tmp/main-valid-signature.sig" "$tmp/kautuka-linux-amd64.tar.gz" >/dev/null 2>&1
valid_main_status=$?
set -e
[[ "$valid_main_status" -eq 97 && "$(wc -l < "$tmp/main-mutations.log")" -eq 1 && "$(head -n 1 "$tmp/main-mutations.log")" == groupadd* ]] || {
  echo 'error: valid signed installer did not reach the mocked first account-mutation boundary.' >&2
  exit 1
}
installer_tmp_root="$(tail -n 1 "$tmp/main-temp-roots.log")"
[[ -n "$installer_tmp_root" && ! -e "$installer_tmp_root" ]] || {
  echo 'error: generated installer did not clean its temporary directory after the mocked mutation stop.' >&2
  exit 1
}

# Exercise the generated installer's public GitHub Releases discovery path. A local
# pointer and exact-tag assets are served by the curl stub. Account commands still
# stop before any real system mutation.
bash "$script_dir/generate-linux-installer.sh" \
  --output "$tmp/generated-github-installer.sh" \
  --version "$version" \
  --release-channel "$channel" \
  --manifest-public-key "$tmp/public.pem"
redirect_installer_lock_to_tmp "$tmp/generated-github-installer.sh"
bash -n "$tmp/generated-github-installer.sh"
write_manifest "$tmp/main-github-valid-manifest.json"
openssl dgst -sha256 -sign "$tmp/private.pem" -out "$tmp/main-github-valid-signature.der" "$tmp/main-github-valid-manifest.json"
base64 -w0 "$tmp/main-github-valid-signature.der" > "$tmp/main-github-valid-signature.sig"
: > "$tmp/main-mutations.log"
: > "$tmp/main-temp-roots.log"
: > "$tmp/main-downloads.log"
set +e
run_generated_main_with_installer "$tmp/generated-github-installer.sh" "$tmp/main-github-valid-manifest.json" "$tmp/main-github-valid-signature.sig" "$tmp/kautuka-linux-amd64.tar.gz" >"$tmp/github-valid.log" 2>&1
valid_github_status=$?
set -e
[[ "$valid_github_status" -eq 97 && "$(wc -l < "$tmp/main-mutations.log")" -eq 1 && "$(head -n 1 "$tmp/main-mutations.log")" == groupadd* ]] && \
  grep -Fq "verified signed release $tag ($channel)" "$tmp/github-valid.log" && \
  grep -Fxq "$main_manifest_url" "$tmp/main-downloads.log" && \
  grep -Fxq "$signature_url" "$tmp/main-downloads.log" && \
  grep -Fxq "$artifact_url" "$tmp/main-downloads.log" || {
  echo 'error: valid signed GitHub Release did not resolve to the exact-tag signature and archive before the mocked first account-mutation boundary.' >&2
  exit 1
}
cp "$tmp/main-github-valid-manifest.json" "$tmp/main-github-tampered-manifest.json"
printf 'tampered' >> "$tmp/main-github-tampered-manifest.json"
: > "$tmp/main-mutations.log"
: > "$tmp/main-temp-roots.log"
if run_generated_main_with_installer "$tmp/generated-github-installer.sh" "$tmp/main-github-tampered-manifest.json" "$tmp/main-github-valid-signature.sig" "$tmp/kautuka-linux-amd64.tar.gz" >"$tmp/github-tampered-manifest.log" 2>&1; then
  echo 'error: GitHub Release installer accepted a tampered signed manifest.' >&2
  exit 1
fi
[[ ! -s "$tmp/main-mutations.log" ]] || { echo 'error: tampered release manifest reached a persistent system mutation.' >&2; exit 1; }
grep -Eq 'JSONDecodeError|signature verification failed|manifest identity is invalid' "$tmp/github-tampered-manifest.log" || {
  echo 'error: tampered release manifest was rejected for an unexpected reason.' >&2
  exit 1
}
installer_tmp_root="$(tail -n 1 "$tmp/main-temp-roots.log")"
[[ -n "$installer_tmp_root" && ! -e "$installer_tmp_root" ]] || { echo 'error: tampered release manifest rejection did not clean its temporary directory.' >&2; exit 1; }

# The local-feed wrapper also writes runtime policy. It must defer that persistent
# configuration until the actual main path has authenticated both manifest and archive.
local_feed_base='https://local-feed.example.test/rehearsal'
local_manifest_url="$local_feed_base/manifest"
local_artifact_url="$local_feed_base/kautuka-linux-amd64.tar.gz"
local_signature_url="$local_manifest_url.sig"
bash "$script_dir/generate-linux-installer.sh" \
  --output "$tmp/generated-local-feed-installer.sh" \
  --version "$version" \
  --release-channel "$channel" \
  --feed-base-url "$local_feed_base" \
  --manifest-public-key "$tmp/public.pem" \
  --local-feed-defaults
redirect_installer_lock_to_tmp "$tmp/generated-local-feed-installer.sh"
bash -n "$tmp/generated-local-feed-installer.sh"
write_manifest "$tmp/local-valid-manifest.json" "$version" "$channel" "$tag" "$local_artifact_url" "$local_signature_url"
openssl dgst -sha256 -sign "$tmp/private.pem" -out "$tmp/local-valid-signature.der" "$tmp/local-valid-manifest.json"
base64 -w0 "$tmp/local-valid-signature.der" > "$tmp/local-valid-signature.sig"

expect_local_wrapper_rejected_before_configuration() {
  local label="$1" manifest="$2" signature="$3" archive="$4"
  : > "$tmp/main-mutations.log"
  : > "$tmp/main-temp-roots.log"
  if run_generated_main_with_installer \
    "$tmp/generated-local-feed-installer.sh" "$manifest" "$signature" "$archive" \
    --internal-state-root "$tmp/local-test-state" --visible-root "$tmp/local-test-state" >/dev/null 2>&1; then
    echo "error: local-feed installer accepted $label." >&2
    exit 1
  fi
  [[ ! -s "$tmp/main-mutations.log" ]] || {
    echo "error: local-feed installer persisted configuration before rejecting $label: $(head -n 1 "$tmp/main-mutations.log")" >&2
    exit 1
  }
  local installer_tmp_root
  installer_tmp_root="$(tail -n 1 "$tmp/main-temp-roots.log")"
  [[ -n "$installer_tmp_root" && ! -e "$installer_tmp_root" ]] || {
    echo "error: local-feed installer did not clean its temporary directory after rejecting $label." >&2
    exit 1
  }
}

cp "$tmp/local-valid-manifest.json" "$tmp/local-tampered-manifest.json"
printf 'tampered' >> "$tmp/local-tampered-manifest.json"
expect_local_wrapper_rejected_before_configuration \
  tampered-local-manifest "$tmp/local-tampered-manifest.json" "$tmp/local-valid-signature.sig" "$tmp/kautuka-linux-amd64.tar.gz"
printf 'invalid signature\n' > "$tmp/local-invalid-signature.sig"
expect_local_wrapper_rejected_before_configuration \
  unsigned-local-manifest "$tmp/local-valid-manifest.json" "$tmp/local-invalid-signature.sig" "$tmp/kautuka-linux-amd64.tar.gz"
expect_local_wrapper_rejected_before_configuration \
  local-wrong-digest "$tmp/local-valid-manifest.json" "$tmp/local-valid-signature.sig" "$tmp/substituted.tar.gz"

: > "$tmp/main-mutations.log"
: > "$tmp/main-temp-roots.log"
local_valid_log="$tmp/local-valid-run.log"
set +e
run_generated_main_with_installer \
  "$tmp/generated-local-feed-installer.sh" "$tmp/local-valid-manifest.json" "$tmp/local-valid-signature.sig" "$tmp/kautuka-linux-amd64.tar.gz" \
  --internal-state-root "$tmp/local-test-state" --visible-root "$tmp/local-test-state" >"$local_valid_log" 2>&1
valid_local_status=$?
set -e
valid_local_mutation="$(head -n 1 "$tmp/main-mutations.log" 2>/dev/null || true)"
[[ "$valid_local_status" -eq 97 && "$(wc -l < "$tmp/main-mutations.log")" -eq 1 && "$valid_local_mutation" == "groupadd --system kautuka-installer-test-"* ]] || {
  echo "error: valid local-feed installer did not reach its first post-validation system mutation (status=$valid_local_status; mutation=$valid_local_mutation)." >&2
  cat "$local_valid_log" >&2
  exit 1
}
installer_tmp_root="$(tail -n 1 "$tmp/main-temp-roots.log")"
[[ -n "$installer_tmp_root" && ! -e "$installer_tmp_root" ]] || {
  echo 'error: local-feed installer did not clean its temporary directory after the mocked mutation stop.' >&2
  exit 1
}

socket_installer="$tmp/generated-socket-installer.sh"
socket_tmpfiles="$tmp/kautuka-sockets.conf"
grep -Fq "local tmpfiles_path='/usr/lib/tmpfiles.d/kautuka-sockets.conf'" "$tmp/generated-local-feed-installer.sh"
sed "s|local tmpfiles_path='/usr/lib/tmpfiles.d/kautuka-sockets.conf'|local tmpfiles_path='$socket_tmpfiles'|" \
  "$tmp/generated-local-feed-installer.sh" > "$socket_installer"
if ! env GENERATED_SOCKET_INSTALLER="$socket_installer" SOCKET_TMPFILES="$socket_tmpfiles" bash -c '
  set -euo pipefail
  source "$GENERATED_SOCKET_INSTALLER"
  declare -A known_accounts=([kautuka]=1 [kautuka-gateway]=1 [kautuka-channelhost]=1 [kautuka-credentials]=1)
  declare -A known_groups=([kautuka-credentials-client]=1)
  awk() { echo "installer helper unexpectedly required awk" >&2; return 97; }
  id() { [[ -n "${known_accounts[$1]:-}" ]] || { echo "test account lookup missing $1" >&2; return 1; }; }
  getent() {
    case "$1" in
      group)
        [[ -n "${known_groups[$2]:-}" ]] || { echo "test group lookup missing $2" >&2; return 1; }
        ;;
      passwd)
        [[ "$2" == kautuka ]] || { echo "test passwd lookup missing $2" >&2; return 1; }
        printf "kautuka:x:990:989::/var/lib/kautuka:/usr/sbin/nologin\n"
        ;;
      *) return 1 ;;
    esac
  }
  groupadd() { known_groups["$2"]=1; }
  usermod() { [[ -n "${known_groups[$3]:-}" ]] || { echo "test usermod missing group $3" >&2; return 1; }; }
  install() { :; }
  systemd-tmpfiles() { [[ "$1" == --create && -s "$SOCKET_TMPFILES" ]] || { echo "test tmpfiles create failed for $SOCKET_TMPFILES" >&2; return 1; }; }
  install_socket_runtime_dirs kautuka
  for group in kautuka-manager-client kautuka-updateservice-client kautuka-gateway-client kautuka-channelhost-client; do
    [[ -n "${known_groups[$group]:-}" ]] || { echo "missing created client group $group" >&2; exit 1; }
  done
  subid_file="$(mktemp)"
  printf "alice:0000000000000100000:000000000000065536\nbob:165536:65536\nbob-extra:231072:65536" > "$subid_file"
  ensure_subid_entry "$subid_file" new-user
  [[ "$(cat "$subid_file")" == "$(printf "alice:0000000000000100000:000000000000065536\nbob:165536:65536\nbob-extra:231072:65536\nnew-user:296608:65536")" ]] \
    || { echo "sub-ID allocation mishandled ranges, long leading zeros, or an unterminated final line" >&2; cat "$subid_file" >&2; exit 1; }
  remove_subid_entry "$subid_file" bob
  [[ "$(cat "$subid_file")" == "$(printf "alice:0000000000000100000:000000000000065536\nbob-extra:231072:65536\nnew-user:296608:65536")" ]] \
    || { echo "sub-ID removal did not preserve similarly named users" >&2; cat "$subid_file" >&2; exit 1; }
  rm -f "$subid_file"
  boundary_file="$(mktemp)"
  printf "last-valid-range:4294836224:65536" > "$boundary_file"
  boundary_before_file="$(mktemp)"
  cp "$boundary_file" "$boundary_before_file"
  if (ensure_subid_entry "$boundary_file" no-room) >/dev/null 2>&1; then
    echo "sub-ID allocation should reject a range that would include the reserved all-ones ID" >&2
    exit 1
  fi
  cmp -s "$boundary_file" "$boundary_before_file" \
    || { echo "sub-ID exhaustion failure modified the allocation file" >&2; cat "$boundary_file" >&2; exit 1; }
  printf "invalid-range:4294901760:65536" > "$boundary_file"
  cp "$boundary_file" "$boundary_before_file"
  if (ensure_subid_entry "$boundary_file" no-room) >/dev/null 2>&1; then
    echo "sub-ID allocation should reject an existing range that includes the reserved all-ones ID" >&2
    exit 1
  fi
  cmp -s "$boundary_file" "$boundary_before_file" \
    || { echo "invalid sub-ID range failure modified the allocation file" >&2; cat "$boundary_file" >&2; exit 1; }
  removal_file="$(mktemp)"
  printf "keep:100000:65536\nbob-extra:165536:65536\nbob:231072:65536" > "$removal_file"
  remove_subid_entry "$removal_file" bob
  [[ "$(cat "$removal_file")" == "$(printf "keep:100000:65536\nbob-extra:165536:65536")" ]] \
    || { echo "sub-ID removal mishandled an unterminated final record" >&2; cat "$removal_file" >&2; exit 1; }
  rm -f "$boundary_file" "$boundary_before_file" "$removal_file"
  [[ "$(get_service_user_home kautuka)" == /var/lib/kautuka ]] || { echo "passwd home parsing failed" >&2; exit 1; }
  grep -q "^d /run/kautuka/networkaccess-envoy 0710 kautuka kautuka -$" "$SOCKET_TMPFILES" || { cat "$SOCKET_TMPFILES" >&2; exit 1; }
  grep -q "^d /run/kautuka/manager 2750 kautuka kautuka-manager-client -$" "$SOCKET_TMPFILES" || { cat "$SOCKET_TMPFILES" >&2; exit 1; }
  grep -q "^d /run/kautuka/updateservice 2750 kautuka kautuka-updateservice-client -$" "$SOCKET_TMPFILES" || { cat "$SOCKET_TMPFILES" >&2; exit 1; }
  install_socket_runtime_dirs kautuka kautuka true
  for role in manager updateservice gateway credentialshost channelhost; do
    grep -Fxq "d /run/kautuka/$role 0700 kautuka kautuka -" "$SOCKET_TMPFILES"
  done
  if grep -Eq "^d /run/kautuka/.* 2750 " "$SOCKET_TMPFILES"; then exit 1; fi
'; then
  echo 'error: generated installer did not provision clean-host client socket groups before tmpfiles validation.' >&2
  exit 1
fi

(
  source "$tmp/generated-kautuka-install-linux.sh"
  write_manager_user_unit "$tmp/kautuka-manager.service" /opt/kautuka/manager /var/lib/kautuka false true 23084
  grep -Fxq 'Environment=Kautuka__Appliance__Enabled=true' "$tmp/kautuka-manager.service"
  grep -Fxq 'Environment=Kautuka__Appliance__PublishedWebPort=23084' "$tmp/kautuka-manager.service"
  get_service_user_home() { echo /var/lib/kautuka; }
  run_as_service_user() {
    shift 3
    if [[ "$1" == systemctl && "${!#}" == 'kautuka-manager.service' ]]; then
      echo active
    else
      [[ "$1" == /opt/kautuka/manager/current/kautuka-manager && "$2" == --check-appliance-ready ]]
    fi
  }
  systemctl() { echo "unexpected legacy host unit query: $*" >&2; exit 99; }
  curl() {
    local url="${!#}"
    while [[ "$1" != --output ]]; do shift; done
    case "$url" in
      http://localhost:23084/api/runtime/system-health)
        echo '{"lifecycle":{"coreReady":true},"workspace":{"status":"healthy"}}' > "$2" ;;
      http://localhost:23084/api/auth/setup/status)
        echo '{"needsSetup":true}' > "$2" ;;
      *) return 1 ;;
    esac
    printf '200'
  }
  confirm_first_admin_setup() {
    [[ "$1" == 'http://localhost:23084' && "$2" == '/var/lib/kautuka/gateway/setup-token' ]] || return 1
    touch "$tmp/appliance-setup-ready"
  }
  wait_for_web_ui "$(id -un)" http://localhost:23084 2 true /opt/kautuka/manager/current/kautuka-manager
  [[ -f "$tmp/appliance-setup-ready" ]]
  confirm_first_admin_setup() { fail 'delegated admin setup must not prompt or read the token'; }
  wait_for_web_ui "$(id -un)" http://localhost:23084 2 true /opt/kautuka/manager/current/kautuka-manager true
)

(
  source "$tmp/wsl-bootstrap.sh"
  mkdir -p "$tmp/user.slice/user-997.slice"
  id() { [[ "$1" == '-u' && "$2" == 'kautuka' ]] && printf '997\n'; }
  getent() { return 2; }
  systemctl() { return 3; }
  usermod() {
    [[ "$1" == '--uid' && "$2" -ge 20000 && "$2" -le 52767 && "$3" == 'kautuka' ]]
    printf '%s\n' "$2" > "$tmp/assigned-uid"
  }
  printf 'populated 0\n' > "$tmp/user.slice/user-997.slice/cgroup.events"
  avoid_wsl_service_uid_conflict kautuka "$tmp/user.slice"
  [[ ! -e "$tmp/assigned-uid" ]]
  printf 'populated 1\n' > "$tmp/user.slice/user-997.slice/cgroup.events"
  avoid_wsl_service_uid_conflict kautuka "$tmp/user.slice"
  [[ -s "$tmp/assigned-uid" ]]
)

echo 'Linux installer trust checks rejected tampering, unsigned manifests, digest mismatch, and candidate identity mismatches for both production-default and local-feed wrappers; neither wrapper mutated before authentication, and each valid path reached its mocked first persistent boundary.'
