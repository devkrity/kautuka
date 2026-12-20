"""Read bounded files from working storage or the read-only attachments mount."""

import os
import re
import stat
from io import BytesIO
from pathlib import Path
from zipfile import BadZipFile, ZipFile

MAX_FILE = 15 * 1024 * 1024  # ConversationAssetStore and ChatToolResultProcessor
MAIN_PARTS = {"docx": "word/document.xml", "pptx": "ppt/presentation.xml", "xlsx": "xl/workbook.xml"}


def leaf(name: str) -> str:
    if (not isinstance(name, str) or not name or name.strip() != name or name.startswith(".")
            or len(name.encode("utf-16-le")) > 256 or len(name.encode()) > 255
            or re.search(r'[<>:"/\\|?*\x00-\x1f\x7f\u202a-\u202e\u2066-\u2069]', name)
            or re.fullmatch(r"(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])", name.split(".")[0].rstrip(), re.I)):
        raise ValueError("Use an attachment filename without folders or special characters.")
    return name


def _open(folder: Path, name: str) -> int:
    if os.name == "nt":
        # Local Windows development only. Kautuka runs this bundle in Linux.
        path = folder / name
        if any(p.is_symlink() or p.is_junction() for p in (folder, path)):
            raise ValueError("Linked attachments are not supported.")
        return os.open(path, os.O_RDONLY | os.O_BINARY)
    directory = os.open(folder, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
    try:
        return os.open(name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=directory)
    finally:
        os.close(directory)


class Attachments:
    """One read budget per tool invocation. No connector-side writes or shared caches."""

    def __init__(self, workspace: Path):
        self.folder = workspace / "attachments"
        self.remaining = MAX_FILE * 2

    def read(self, source: str, extensions, limit=MAX_FILE) -> bytes:
        if not isinstance(source, str):
            raise ValueError("Use a filename to identify an attachment.")
        identifier = source.removeprefix("/workspace/")
        name = leaf(identifier.removeprefix("attachments/"))
        # Explicit attachment references must never fall through to working storage.
        folder = self.folder
        if not identifier.startswith("attachments/") and (
                source.startswith("/workspace/") or not os.path.lexists(folder / name)):
            folder = self.folder.parent
        ext = name.rpartition(".")[2].lower()
        if "." not in name or ext not in extensions:
            raise ValueError("Expected a file ending in " + ", ".join(sorted(extensions)))
        try:
            with os.fdopen(_open(folder, name), "rb") as stream:
                info = os.fstat(stream.fileno())
                if not stat.S_ISREG(info.st_mode) or info.st_nlink != 1:
                    raise ValueError("Only regular attachments without links are supported.")
                if not 0 < info.st_size <= min(limit, self.remaining):
                    raise ValueError("Empty attachment or file size limit exceeded.")
                data = stream.read(info.st_size + 1)
                after = os.fstat(stream.fileno())
                if len(data) != info.st_size or info.st_mtime_ns != after.st_mtime_ns:
                    raise ValueError("The attachment changed during reading. Inspect it again.")
        except OSError as exc:
            raise ValueError(f"Attachment unavailable ({type(exc).__name__}, errno {exc.errno}). Check its exact name and the helper's Agent Files access. No revision was made.") from exc
        self.remaining -= len(data)
        if ext in MAIN_PARTS:
            validate_package(data, ext)
        elif ext == "pdf" and b"%PDF-" not in data[:1024]:
            raise ValueError("The attachment is not a PDF.")
        elif ext in ("jpg", "jpeg", "png"):
            from PIL import Image

            with Image.open(BytesIO(data), formats=["PNG", "JPEG"]) as image:
                if image.width * image.height > 16_000_000:
                    raise ValueError("Use an image under 16 megapixels.")
                image.verify()
        return data


def validate_package(data: bytes, ext: str):
    """Reject unsafe or unsupported packages before exposing XML to document libraries."""
    try:
        with ZipFile(BytesIO(data)) as package:
            entries = package.infolist()
            names = {i.filename for i in entries}
            if (len(entries) > 2048 or len(names) != len(entries) or MAIN_PARTS[ext] not in names
                    or "[Content_Types].xml" not in names or sum(i.file_size for i in entries) > 64 << 20):
                raise ValueError("Invalid or oversized Office archive.")
            for entry in entries:
                name = entry.filename.lower()
                if (entry.flag_bits & 1 or "\\" in name or ".." in name.split("/") or name.startswith("/")
                        or name.endswith("vbaproject.bin") or name.startswith("_xmlsignatures/")):
                    raise ValueError("Encrypted, signed, macro-enabled or unsafe packages are unsupported.")
                if name.endswith((".xml", ".rels")):
                    content = package.read(entry).replace(b"\x00", b"")
                    if b"<!DOCTYPE" in content or b"<!ENTITY" in content:
                        raise ValueError("Document type declarations are unsupported.")
    except BadZipFile as exc:
        raise ValueError("Invalid or encrypted Office file.") from exc
