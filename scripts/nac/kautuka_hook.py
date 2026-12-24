#!/usr/bin/env python3
"""
Kautuka OCI Runtime Hook v7
Enforces network access control boundaries on container creation.
Implements Sections 4.3.2 and 4.3.3 of Kautuka NAC v7 specification.
"""
import hashlib
import json
import ipaddress
import os
import stat
import subprocess
import sys
import tempfile
import threading
import time

try:
    import fcntl
except ImportError:
    fcntl = None

_MODULE_THREAD_LOCK = threading.Lock()
HOOK_VERSION = "7.0.0"


def get_xdg_state_home():
    base = os.environ.get("XDG_STATE_HOME")
    if not base:
        base = os.path.expanduser("~/.local/state")
    return os.path.join(base, "kautuka", "nac")


STATE_DIR = get_xdg_state_home()
HOOK_LOG_FILE = os.path.join(STATE_DIR, "hook.log")
HOOK_LOG_MAX_BYTES = 5 * 1024 * 1024
HOOK_LOG_BACKUP_COUNT = 3
_HOOK_LOG_THREAD_LOCK = threading.Lock()
ALLOWLIST_FILE = os.path.join(STATE_DIR, "infra-allowlist.json")
OWNERS_FILE = os.path.join(STATE_DIR, "netns-owners.json")
OWNERS_LOCK_FILE = os.path.join(STATE_DIR, "netns-owners.lock")


def get_pid_start_ticks(pid):
    """
    Reads start_ticks (field 22) from /proc/<pid>/stat when available.
    Returns int start_ticks or None.
    """
    try:
        with open(f"/proc/{pid}/stat", "r", encoding="utf-8") as f:
            data = f.read()
        rparen = data.rfind(")")
        if rparen != -1:
            rest = data[rparen + 2:].split()
            if len(rest) > 19:
                return int(rest[19])
    except Exception:
        pass
    return None


def is_owner_live(entry):
    """
    Checks if an owner entry is still live.
    An entry is live only while /proc/<pid>/ns/net still has that inode
    and /proc/<pid>/stat has the same start_ticks.
    """
    if not isinstance(entry, dict):
        return False
    pid = entry.get("pid")
    expected_inode = entry.get("inode")
    expected_ticks = entry.get("start_ticks")
    if not pid or not isinstance(pid, int) or pid <= 0:
        return False
    try:
        st_net = os.stat(f"/proc/{pid}/ns/net")
        if expected_inode is not None and st_net.st_ino != int(expected_inode):
            return False
        if expected_ticks is not None:
            ticks = get_pid_start_ticks(pid)
            if ticks is None or ticks != int(expected_ticks):
                return False
        return True
    except Exception:
        if not os.path.exists("/proc"):
            if sys.platform == "win32":
                # Never call os.kill(pid, 0) on Windows: signal 0 maps to CTRL_C_EVENT / process termination.
                try:
                    import ctypes
                    kernel32 = ctypes.windll.kernel32
                    PROCESS_QUERY_LIMITED_INFORMATION = 0x1000
                    STILL_ACTIVE = 259
                    handle = kernel32.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, False, int(pid))
                    if not handle:
                        return False
                    try:
                        exit_code = ctypes.c_uint(0)
                        if kernel32.GetExitCodeProcess(handle, ctypes.byref(exit_code)) == 0:
                            return False
                        return exit_code.value == STILL_ACTIVE
                    finally:
                        kernel32.CloseHandle(handle)
                except Exception:
                    return False
            try:
                os.kill(pid, 0)
                return True
            except Exception:
                return False
        return False


def read_owners_file(owners_path=OWNERS_FILE):
    """
    Reads and validates netns-owners.json from one opened file descriptor.
    Returns (owners_dict, owners_valid, owners_reason).
    owners_dict maps str(inode) -> entry dict.
    On POSIX, the opened file must have owner-only permissions and be owned by
    the effective user; O_NOFOLLOW prevents accepting a symlink at open time.
    """
    flags = os.O_RDONLY | getattr(os, "O_NOFOLLOW", 0) | getattr(os, "O_NONBLOCK", 0)

    try:
        fd = None
        for attempt in range(5):
            try:
                fd = os.open(owners_path, flags)
                break
            except FileNotFoundError:
                return {}, True, None
            except PermissionError:
                if attempt == 4:
                    raise
                time.sleep(0.01)

        with os.fdopen(fd, "r", encoding="utf-8") as f:
            st = os.fstat(f.fileno())
            if not stat.S_ISREG(st.st_mode):
                return {}, False, "owners_unreadable"
            if hasattr(os, "getuid"):
                if (st.st_mode & 0o077) != 0 or st.st_uid != os.geteuid():
                    return {}, False, "owners_unreadable"
            raw = f.read()

        if not raw or not raw.strip():
            return {}, False, "owners_unreadable"
        data = json.loads(raw, object_pairs_hook=unique_fields)

        owners = {}
        if isinstance(data, list):
            for entry in data:
                ino = entry.get("inode") if isinstance(entry, dict) else None
                if ino is None or str(ino) in owners:
                    return {}, False, "owners_unreadable"
                owners[str(ino)] = entry
        elif isinstance(data, dict):
            for ino, val in data.items():
                if isinstance(val, dict):
                    entry = dict(val)
                    if "inode" not in entry:
                        entry["inode"] = int(ino) if str(ino).isdigit() else ino
                    owners[str(ino)] = entry
                else:
                    owners[str(ino)] = {
                        "inode": int(ino) if str(ino).isdigit() else ino,
                        "id": val,
                        "pid": None,
                        "start_ticks": None,
                    }
        else:
            return {}, False, "owners_unreadable"

        live_owners = {}
        for ino, entry in owners.items():
            pid = entry.get("pid")
            if pid and is_owner_live(entry):
                live_owners[ino] = entry

        return live_owners, True, None
    except Exception:
        return {}, False, "owners_unreadable"


def write_owners_file(new_owners, owners_path=OWNERS_FILE, lock_path=OWNERS_LOCK_FILE):
    """
    Reads and writes netns-owners.json under an exclusive flock on lock_path
    and replaces via temp file + os.replace.
    """
    os.makedirs(os.path.dirname(owners_path), exist_ok=True)
    lock_fd = None
    lock_acquired_thread = False
    try:
        if fcntl:
            flags = os.O_CREAT | os.O_WRONLY | getattr(os, "O_NOFOLLOW", 0) | getattr(os, "O_NONBLOCK", 0)
            lock_fd = os.fdopen(os.open(lock_path, flags, 0o600), "w")
            fcntl.flock(lock_fd.fileno(), fcntl.LOCK_EX)
        else:
            _MODULE_THREAD_LOCK.acquire()
            lock_acquired_thread = True

        existing_owners, valid, _ = read_owners_file(owners_path)
        if not valid:
            raise ValueError("Cannot verify namespace owners")
        for inode, claim in new_owners.items():
            if inode in existing_owners and existing_owners[inode].get("id") != claim["id"]:
                raise ValueError("Namespace already claimed")
        existing_owners.update(new_owners)
        entries = list(existing_owners.values())

        temp_dir = os.path.dirname(owners_path)
        fd, temp_path = tempfile.mkstemp(dir=temp_dir, prefix="owners-", suffix=".tmp")
        with os.fdopen(fd, "w", encoding="utf-8") as f:
            json.dump(entries, f, indent=2)
            f.flush()
            os.fsync(f.fileno())

        if hasattr(os, "chmod") and hasattr(os, "getuid"):
            os.chmod(temp_path, 0o600)

        for attempt in range(5):
            try:
                os.replace(temp_path, owners_path)
                break
            except PermissionError:
                if attempt == 4:
                    raise
                time.sleep(0.01)
    finally:
        if lock_fd:
            try:
                if fcntl:
                    fcntl.flock(lock_fd.fileno(), fcntl.LOCK_UN)
            finally:
                lock_fd.close()
        if lock_acquired_thread:
            _MODULE_THREAD_LOCK.release()


def read_allowlist_file(allowlist_path=ALLOWLIST_FILE):
    """
    Reads infra-allowlist.json.
    Returns (allowlist_map, allowlist_valid, allowlist_reason).
    Supports both {"version": 1, "entries": [...]} and dict-by-id formats.
    """
    try:
        flags = os.O_RDONLY | getattr(os, "O_NOFOLLOW", 0) | getattr(os, "O_NONBLOCK", 0)
        with os.fdopen(os.open(allowlist_path, flags), "r", encoding="utf-8") as stream:
            st = os.fstat(stream.fileno())
            if not stat.S_ISREG(st.st_mode):
                return {}, False, "bad_allowlist_format"
            if hasattr(os, "getuid"):
                if st.st_mode & 0o077:
                    return {}, False, "bad_allowlist_mode"
                if st.st_uid != os.geteuid():
                    return {}, False, "bad_allowlist_owner"
            data = json.load(stream, object_pairs_hook=unique_fields)
        return normalize_allowlist(data), True, None
    except FileNotFoundError:
        return {}, False, "missing_allowlist"
    except (ValueError, TypeError, KeyError):
        return {}, False, "bad_allowlist_format"
    except OSError:
        return {}, False, "allowlist_read_error"


def unique_fields(pairs):
    data = dict(pairs)
    if len(data) != len(pairs):
        raise ValueError("Duplicate property")
    return data


def normalize_allowlist(data):
    if isinstance(data, dict) and "entries" in data:
        data = data["entries"]
        if not isinstance(data, list):
            raise ValueError("Expected entries")
    if isinstance(data, list):
        data = unique_fields([(entry["id"], entry) for entry in data])
    if not isinstance(data, dict):
        raise ValueError("Expected infrastructure map")
    result = {}
    for cid, entry in data.items():
        if not isinstance(cid, str) or not cid or not isinstance(entry, (dict, list)):
            raise ValueError("Invalid infrastructure record")
        result[cid] = entry if isinstance(entry, dict) else {"expected_ipv4": entry}
    return result


def decide(state, ips, allowlist, owners, netns_inode="100", allowlist_valid=True, allowlist_reason=None, owners_valid=True, owners_reason=None):
    """
    Pure decision function unit-testable without Podman.
    Returns (action, reason) where action in ('allow', 'refuse').
    """
    if not state or not isinstance(state, dict):
        return ("refuse", "missing_pid")

    pid = state.get("pid")
    if pid is None or not isinstance(pid, (int, float)) or int(pid) <= 0:
        return ("refuse", "missing_pid")

    if ips is None or not isinstance(ips, list) or len(ips) == 0:
        return ("refuse", "no_ip")

    cid = state.get("id", "")
    annotations = state.get("annotations", {}) or {}
    is_package_proxy = annotations.get("io.kautuka.role") == "package-proxy"

    if not cid or not isinstance(cid, str):
        return ("refuse", "invalid_state")
    if not all(_is_ipv4(ip) for ip in ips):
        return ("refuse", "bad_workload_ip")
    try:
        normalized_allowlist = normalize_allowlist(allowlist)
    except (ValueError, TypeError, KeyError):
        return ("refuse", "bad_allowlist_format")

    # A managed identity cannot become unrelated just because its address changed.
    if not any(ip.startswith("10.247.") for ip in ips):
        if annotations.get("io.kautuka.role") == "workload" or is_package_proxy:
            if not owners_valid:
                return ("refuse", owners_reason or "owners_unreadable")
            return ("refuse", "workload_off_network")
        if cid in normalized_allowlist:
            return ("refuse", "infra_ip_mismatch")
        return ("allow", "outside_boundary")

    if not allowlist_valid:
        return ("refuse", allowlist_reason or "missing_allowlist")

    if cid in normalized_allowlist:
        entry = normalized_allowlist[cid]
        expected = entry.get("expected_ipv4", [])
        if (not isinstance(expected, list) or not expected
                or not all(_is_ipv4(ip) for ip in expected)
                or len(set(expected)) != len(expected)):
            return ("refuse", "infra_ip_mismatch")
        if len(set(ips)) != len(ips):
            return ("refuse", "infra_ip_mismatch")
        accepted_sets = [expected]
        if "expected_ipv4_alternates" in entry:
            alternates = entry["expected_ipv4_alternates"]
            # Only the boundary init container may have the known restart-time
            # address added by its own init command. Keep every accepted state
            # explicit and exact; malformed alternate data fails closed.
            if (entry.get("role") != "egress-boundary"
                    or not isinstance(alternates, list)
                    or len(alternates) != 1
                    or set(expected) != {"10.247.0.2", "10.248.0.2"}
                    or len(expected) != 2):
                return ("refuse", "infra_ip_mismatch")
            for alternate in alternates:
                if (not isinstance(alternate, list) or not alternate
                        or not all(_is_ipv4(ip) for ip in alternate)
                        or len(set(alternate)) != len(alternate)
                        or set(alternate) != set(expected) | {"10.248.0.3"}
                        or len(alternate) != len(expected) + 1):
                    return ("refuse", "infra_ip_mismatch")
                accepted_sets.append(alternate)
        if any(set(ips) == set(candidate) and len(ips) == len(candidate) for candidate in accepted_sets):
            if "10.247.0.3" in ips or is_package_proxy or entry.get("role") == "pkgs-proxy":
                expected_image = entry.get("image_digest")
                if (entry.get("role") != "pkgs-proxy" or expected != ["10.247.0.3"]
                        or not is_package_proxy
                        or not isinstance(expected_image, str) or len(expected_image) != 71
                        or not expected_image.startswith("sha256:")
                        or any(c not in "0123456789abcdef" for c in expected_image[7:])
                        or annotations.get("io.kautuka.image-id") != expected_image):
                    return ("refuse", "package_proxy_identity_mismatch")
                if not owners_valid:
                    return ("refuse", owners_reason or "owners_unreadable")
                return namespace_decision(owners, netns_inode, cid, "package_proxy_rules")
            return ("allow", "infra_allowlisted")
        else:
            return ("refuse", "infra_ip_mismatch")

    # MF8: Corrupt or unreadable owners file refuses every NAC container
    if not owners_valid:
        return ("refuse", owners_reason or "owners_unreadable")

    if any(ip.startswith("10.247.0.") for ip in ips):
        return ("refuse", "reserved_range")
    if len(ips) != 1 or ips[0].endswith(".255"):
        return ("refuse", "bad_workload_ip")
    return namespace_decision(owners, netns_inode, cid, "workload_rules")


def namespace_decision(owners, inode, cid, reason):
    if inode is None:
        return ("refuse", "missing_netns_inode")
    if isinstance(owners, list):
        owners = {str(entry["inode"]): entry for entry in owners}
    if str(inode) in owners:
        owner = owners[str(inode)]
        if isinstance(owner, dict):
            owner = owner.get("id") or owner.get("cid")
        if owner != cid:
            return ("refuse", "shared_netns")
    return ("allow", reason)


def _is_ipv4(value):
    if not isinstance(value, str):
        return False
    try:
        return isinstance(ipaddress.ip_address(value), ipaddress.IPv4Address)
    except ValueError:
        return False


def canonicalize_nft_json(nft_json_data, required_comments=None, required_workload_ip=None):
    """
    Strips transient runtime state (handle, metainfo, dynamic counter packet/byte counts),
    verifies that all required comment tags and the workload IP are present,
    and returns (canonical_json_string, canonical_hash).
    """
    if isinstance(nft_json_data, str):
        root = json.loads(nft_json_data)
    else:
        root = nft_json_data

    if isinstance(root, dict) and "nftables" in root:
        nftables_list = root["nftables"]
    elif isinstance(root, list):
        nftables_list = root
    else:
        raise ValueError("Unexpected nftables JSON format")

    found_comments = set()
    found_workload_ip = [False]

    def _canonicalize_item(item):
        if isinstance(item, dict):
            if "metainfo" in item:
                return None
            res = {}
            for k in sorted(item.keys()):
                if k == "handle":
                    continue
                v = item[k]
                if k == "comment" and isinstance(v, str):
                    found_comments.add(v.strip())
                if k == "counter":
                    res[k] = {"packets": 0, "bytes": 0}
                    continue
                if isinstance(v, str) and required_workload_ip and required_workload_ip in v:
                    found_workload_ip[0] = True
                canon_v = _canonicalize_item(v)
                res[k] = canon_v
            return res
        elif isinstance(item, list):
            res = []
            for elem in item:
                canon_elem = _canonicalize_item(elem)
                if canon_elem is not None:
                    res.append(canon_elem)
            return res
        else:
            if isinstance(item, str) and required_workload_ip and required_workload_ip in item:
                found_workload_ip[0] = True
            return item

    canonical_list = []
    for elem in nftables_list:
        c = _canonicalize_item(elem)
        if c is not None:
            canonical_list.append(c)

    if required_comments:
        for req in required_comments:
            if req not in found_comments:
                raise ValueError(f"Missing required comment tag '{req}'")

    if required_workload_ip and not found_workload_ip[0]:
        raise ValueError(f"Workload IP '{required_workload_ip}' not found in ruleset")

    canonical_json = json.dumps(canonical_list, sort_keys=True, separators=(",", ":"))
    canonical_hash = hashlib.sha256(canonical_json.encode("utf-8")).hexdigest()
    return canonical_json, canonical_hash


def expected_rendered_ruleset_hash(workload_ip, required_comments, package_proxy=False):
    """Hash the independent rendered nft JSON golden for the workload address."""
    template_name = "kautuka_package_proxy.nft.json.tmpl" if package_proxy else "kautuka_workload.nft.json.tmpl"
    template_path = os.path.join(os.path.dirname(os.path.abspath(__file__)), template_name)
    with open(template_path, "r", encoding="utf-8") as template_file:
        template = template_file.read().replace("{{IP}}", workload_ip)
    _, expected_hash = canonicalize_nft_json(
        template,
        required_comments=required_comments,
        required_workload_ip=workload_ip,
    )
    return expected_hash


def render_ruleset(ip, package_proxy=False):
    """
    Renders idempotent, atomic table inet kautuka_workload ruleset (Section 4.3.2).
    """
    proxy_input_rule = "    ip saddr 10.247.0.2 tcp dport 20101 accept\n" if package_proxy else ""
    proxy_reply_rule = "    ct state established,related accept\n" if package_proxy else ""
    return f"""table inet kautuka_workload
delete table inet kautuka_workload
table inet kautuka_workload {{
  chain input {{ type filter hook input priority 0; policy drop;
    iifname "lo" accept
    ct state established,related accept
{proxy_input_rule}    counter drop comment "input_drop"
  }}
  chain output {{ type filter hook output priority 0; policy drop;
    oifname "lo" accept
{proxy_reply_rule}    meta nfproto ipv6 counter drop comment "ipv6_drop"
    oifname != "lo" ip saddr != {ip} counter drop comment "spoof_drop"
    ip daddr 10.247.0.2 tcp dport 15001 accept
    ip daddr 10.247.0.2 meta l4proto {{ udp, tcp }} th dport 53 accept
    ip daddr 10.247.0.0/16 counter drop comment "wl_net_drop"
    ip daddr {{ 169.254.0.0/16, 168.63.129.16 }} counter drop comment "meta_drop"
    meta l4proto udp counter drop comment "udp_drop"
    meta l4proto tcp accept
    counter drop comment "final_drop"
  }}
}}
"""


def log_hook(ts_ns, dur_ms, cid, pid, ips, inode, action, reason, rules_sha, annotations):
    try:
        os.makedirs(STATE_DIR, exist_ok=True)
        rec = {
            "ts_ns": ts_ns,
            "duration_ms": round(dur_ms, 3),
            "id": cid,
            "pid": pid,
            "hook_version": HOOK_VERSION,
            "ips": ips,
            "netns_inode": inode,
            "action": action,
            "reason": reason,
            "rules_sha256": rules_sha,
            "annotations": annotations or {},
        }
        line = (json.dumps(rec) + "\n").encode("utf-8")
        os.makedirs(os.path.dirname(HOOK_LOG_FILE), exist_ok=True)
        lock_fd = None
        thread_locked = False
        try:
            if fcntl:
                lock_fd = os.open(HOOK_LOG_FILE + ".lock", os.O_CREAT | os.O_WRONLY, 0o600)
                os.chmod(HOOK_LOG_FILE + ".lock", 0o600)
                fcntl.flock(lock_fd, fcntl.LOCK_EX)
            else:
                _HOOK_LOG_THREAD_LOCK.acquire()
                thread_locked = True

            try:
                current_size = os.path.getsize(HOOK_LOG_FILE)
                if hasattr(os, "chmod") and hasattr(os, "getuid"):
                    os.chmod(HOOK_LOG_FILE, 0o600)
            except FileNotFoundError:
                current_size = 0
            if current_size and current_size + len(line) > HOOK_LOG_MAX_BYTES:
                oldest = f"{HOOK_LOG_FILE}.{HOOK_LOG_BACKUP_COUNT}"
                if os.path.exists(oldest):
                    os.unlink(oldest)
                for index in range(HOOK_LOG_BACKUP_COUNT - 1, 0, -1):
                    source = f"{HOOK_LOG_FILE}.{index}"
                    if os.path.exists(source):
                        os.replace(source, f"{HOOK_LOG_FILE}.{index + 1}")
                os.replace(HOOK_LOG_FILE, HOOK_LOG_FILE + ".1")

            fd = os.open(HOOK_LOG_FILE, os.O_CREAT | os.O_WRONLY | os.O_APPEND, 0o600)
            try:
                if hasattr(os, "fchmod"):
                    os.fchmod(fd, 0o600)
                with os.fdopen(fd, "ab") as f:
                    f.write(line)
            except Exception:
                os.close(fd)
                raise
        finally:
            if lock_fd is not None:
                try:
                    fcntl.flock(lock_fd, fcntl.LOCK_UN)
                finally:
                    os.close(lock_fd)
            if thread_locked:
                _HOOK_LOG_THREAD_LOCK.release()
    except Exception:
        if action == "allow" and reason.endswith("_rules"):
            raise


def offline_policy():
    # Use the same JSON objects to create the table and verify the kernel readback.
    table = {"family": "inet", "name": "kautuka_offline"}
    objects = [{"table": table}]
    common = {"family": "inet", "table": table["name"]}
    for hook in ("input", "output", "forward"):
        objects.append({"chain": {**common, "name": hook, "hook": hook, "type": "filter",
                                  "prio": 0, "policy": "drop"}})
    for chain, key in (("input", "iifname"), ("output", "oifname")):
        match = {"left": {"meta": {"key": key}}, "op": "==", "right": "lo"}
        objects.append({"rule": {**common, "chain": chain,
                                 "expr": [{"match": match}, {"accept": None}]}})
    return objects


def protect_offline(state, inode, run):
    """Shared development machine only. No inference of permanent isolation from an empty IP list."""
    cid = state["id"]
    annotations = state["annotations"]
    if (state.get("status") != "created" or annotations.get("io.container.manager") != "libpod"
            or any(key.startswith("io.kautuka.") for key in annotations)):
        return None

    allowlist, valid, _ = read_allowlist_file(ALLOWLIST_FILE)
    owners, readable, _ = read_owners_file(OWNERS_FILE)
    if not valid or not readable or cid in allowlist:
        return None
    with open(os.path.join(state["bundle"], "config.json"), encoding="utf-8") as stream:
        spec = json.load(stream, object_pairs_hook=unique_fields)
    networks = [ns for ns in spec["linux"]["namespaces"] if ns["type"] == "network"]
    if networks != [{"type": "network"}]:
        return None
    caps = spec["process"]["capabilities"]
    unsafe = {"CAP_NET_ADMIN", "CAP_NET_RAW", "CAP_SYS_ADMIN", "CAP_BPF"}
    if any(not isinstance(values, list) or unsafe.intersection(values) for values in caps.values()):
        return None

    if str(inode) in owners:
        return None
    links = json.loads(run("ip", "-j", "link", "show"))
    if len(links) != 1 or links[0].get("ifname") != "lo" or links[0].get("link_type") != "loopback":
        return None
    policy = offline_policy()
    batch = [{"create": policy[0]}] + [{"add": item} for item in policy[1:]]
    run("nft", "-j", "-f", "-", data=json.dumps({"nftables": batch}))
    observed = run("nft", "-j", "list", "table", "inet", "kautuka_offline")
    _, digest = canonicalize_nft_json(policy)
    return digest if canonicalize_nft_json(observed)[1] == digest else None


def main():
    t_start = time.perf_counter_ns()
    ts_ns = time.time_ns()
    cid, pid, inode, fd = "", 0, None, None
    annotations, ips = {}, []
    failure = "invalid_state"

    def finish(action, reason, digest=""):
        elapsed = (time.perf_counter_ns() - t_start) / 1_000_000.0
        log_hook(ts_ns, elapsed, cid, pid, ips, inode, action, reason, digest, annotations)
        sys.exit(0 if action == "allow" else 1)

    try:
        state = json.load(sys.stdin, object_pairs_hook=unique_fields)
        cid, pid = state.get("id"), state.get("pid")
        annotations = state.get("annotations", {})
        if type(pid) is not int or pid <= 0:
            finish("refuse", "missing_pid")
        if not isinstance(cid, str) or not cid.strip() or not isinstance(annotations, dict):
            finish("refuse", failure)

        # All inspections, writes and verification use one open namespace, never a re-resolved PID.
        failure = "missing_netns_inode"
        ticks = get_pid_start_ticks(pid)
        fd = os.open(f"/proc/{pid}/ns/net", os.O_RDONLY)
        inode = os.fstat(fd).st_ino
        identity = {"id": cid, "inode": inode, "pid": pid, "start_ticks": ticks}
        if inode == os.stat("/proc/self/ns/net").st_ino:
            finish("refuse", "shared_netns")
        if not ticks or not is_owner_live(identity):
            finish("refuse", "container_identity_changed")

        def run(*args, data=None):
            return subprocess.run(["nsenter", f"--net=/proc/self/fd/{fd}", "--", *args],
                                  pass_fds=(fd,), input=data, capture_output=True, text=True,
                                  timeout=10, check=True).stdout

        failure = "inspection_failed"
        interfaces = json.loads(run("ip", "-j", "-4", "addr", "show"))
        if not isinstance(interfaces, list):
            finish("refuse", failure)
        for interface in interfaces:
            for address in interface.get("addr_info", []):
                if not _is_ipv4(address.get("local")):
                    finish("refuse", failure)
                if address["local"] != "127.0.0.1":
                    ips.append(address["local"])

        if not ips:
            if (len(interfaces) != 1 or interfaces[0].get("ifname") != "lo"
                    or "LOOPBACK" not in interfaces[0].get("flags", [])):
                finish("refuse", "no_ip")
            if sys.argv[1:] != ["--shared-podman"]:
                finish("refuse", "loopback_only")
            failure = "offline_protection_failed"
            digest = protect_offline(state, inode, run)
            if not digest:
                finish("refuse", "loopback_only")
            reason = "offline_rules"
        else:
            allowlist, valid, problem = read_allowlist_file(ALLOWLIST_FILE)
            owners, readable, error = read_owners_file(OWNERS_FILE)
            action, reason = decide(state, ips, allowlist, owners, inode, valid, problem, readable, error)
            if action == "refuse":
                finish(action, reason)
            digest = ""
            if reason in ("workload_rules", "package_proxy_rules"):
                failure = "owners_write_failed"
                write_owners_file({str(inode): identity})
                failure = "apply_failed"
                proxy = reason == "package_proxy_rules"
                run("nft", "-f", "-", data=render_ruleset(ips[0], package_proxy=proxy))
                observed = run("nft", "-j", "list", "table", "inet", "kautuka_workload")
                comments = ["input_drop", "ipv6_drop", "spoof_drop", "wl_net_drop",
                            "meta_drop", "udp_drop", "final_drop"]
                _, digest = canonicalize_nft_json(observed, comments, ips[0])
                if digest != expected_rendered_ruleset_hash(ips[0], comments, package_proxy=proxy):
                    finish("refuse", failure)
            elif reason not in ("infra_allowlisted", "outside_boundary"):
                finish("refuse", "invalid_decision")

        if not is_owner_live(identity):
            finish("refuse", "container_identity_changed")
        failure = "audit_failed"
        finish("allow", reason, digest)
    except Exception:
        finish("refuse", failure)
    finally:
        if fd is not None:
            os.close(fd)


if __name__ == "__main__":
    main()
