"""Publish new Office working files in the connector's mounted workspace."""

import errno
import os
import tempfile
from pathlib import Path

from .attachments import leaf


def save(workspace: Path, filename: str, data: bytes) -> str:
    """Publish complete bytes without replacing a concurrent writer or an upload."""
    name = leaf(filename)
    if workspace.is_symlink() or (os.name == "nt" and workspace.is_junction()):
        raise ValueError("The working directory cannot be a link.")
    stem, ext = name.rsplit(".", 1)
    try:
        with tempfile.NamedTemporaryFile(dir=workspace, prefix=".office-", delete=False) as output:
            temp = Path(output.name)
            try:
                output.write(data)
                output.flush()
                os.fsync(output.fileno())
            except BaseException:
                output.close()
                temp.unlink(missing_ok=True)
                raise
        try:
            for number in range(1, 1001):
                suffix = f" ({number})" if number > 1 else ""
                while stem and (len((stem + suffix + "." + ext).encode()) > 255
                                or len((stem + suffix + "." + ext).encode("utf-16-le")) > 256):
                    stem = stem[:-1]
                candidate = leaf(f"{stem}{suffix}.{ext}")
                if os.path.lexists(workspace / "attachments" / candidate):
                    continue
                try:
                    if os.name == "nt":
                        os.rename(temp, workspace / candidate)
                    else:
                        os.link(temp, workspace / candidate, follow_symlinks=False)
                    return candidate
                except FileExistsError:
                    continue
            raise FileExistsError("Choose a different document name.")
        finally:
            temp.unlink(missing_ok=True)
    except OSError as exc:
        if isinstance(exc, (PermissionError, FileNotFoundError)) or exc.errno == errno.EROFS:
            raise PermissionError(f"{exc}. Office needs Can edit under Agent Files.") from exc
        raise
