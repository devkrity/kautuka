"""Provision optional one-time mobile enrollment on a Linux appliance."""
import argparse
import getpass
import ipaddress
import json
import os
from pathlib import Path
import stat
import sys
import warnings


def provision(state: Path, peer: str, client: str, secret: str) -> None:
    if not state.is_absolute() or not state.is_dir() or state.resolve() != state:
        raise ValueError("Use the absolute appliance state directory.")
    security = state / "security"
    info = security.lstat()
    if not stat.S_ISDIR(info.st_mode) or info.st_uid != os.geteuid() or info.st_mode & 0o022:
        raise ValueError("Use the Manager account and its protected security directory.")
    try:
        address = ipaddress.IPv4Address(peer)
    except ipaddress.AddressValueError:
        raise ValueError("Enter the server's private Tailscale IPv4 address.") from None
    if address not in ipaddress.ip_network("100.64.0.0/10"):
        raise ValueError("Enter the server's private Tailscale IPv4 address.")
    if not client or not secret.startswith("tskey-client-") or len(secret) <= 13 or any(
        char.isspace() for char in client + secret
    ):
        raise ValueError("Enter a Tailscale OAuth client ID and secret for the mobile tag.")
    config = json.dumps({"peer": peer, "clientId": client, "clientSecret": secret})
    if len(config) > 8192:
        raise ValueError("Check the OAuth client details.")
    # Refuse to overwrite an existing installation or follow an existing link.
    path = security / "mobile-enrollment.json"
    fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
    try:
        with os.fdopen(fd, "w", encoding="ascii") as out:
            out.write(config)
            out.flush()
            os.fsync(out.fileno())
    except OSError:
        path.unlink(missing_ok=True)
        raise


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("state", type=Path, help="Absolute path to Manager's existing state directory")
    args = parser.parse_args()
    if not sys.stdin.isatty() or not sys.platform.startswith("linux"):
        parser.error("Run in a Linux terminal as the Manager account.")
    warnings.simplefilter("error", getpass.GetPassWarning)
    print("Use an OAuth client with only auth_keys write and only tag:kautuka-mobile.")
    try:
        provision(args.state, input("RemoteHost Tailscale IPv4 address: ").strip(),
                  input("OAuth client ID: ").strip(), getpass.getpass("OAuth client secret: ").strip())
    except FileExistsError:
        print("Setup already exists. No changes made.", file=sys.stderr)
        return 1
    except ValueError as error:
        print(str(error), file=sys.stderr)
        return 1
    except (OSError, EOFError, getpass.GetPassWarning):
        print("Check terminal privacy, the state directory and Manager account permissions.", file=sys.stderr)
        return 1
    print("Saved locally. Restart Manager and open Settings → Remote access in Kautuka.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
