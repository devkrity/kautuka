"""Bounded visual feedback for MCP clients. The original PPTX stays editable."""

import base64
import json
import subprocess
from io import BytesIO
from pathlib import Path
from tempfile import TemporaryDirectory

from mcp.types import CallToolResult, ImageContent, TextContent
from PIL import Image


def contact_sheet(data, pages):
    with TemporaryDirectory() as tmp:
        subprocess.run(
            [
                "node",
                "--max-old-space-size=256",
                str(Path(__file__).with_name("preview.mjs")),
                *map(str, pages),
            ],
            cwd=tmp,
            input=data,
            check=True,
            timeout=15,
            stdout=subprocess.DEVNULL,
        )
        cols = 1 if len(pages) == 1 else 2
        w, h = (880, 510) if cols == 1 else (480, 278)
        sheet = Image.new(
            "RGB", (cols * w, ((len(pages) + cols - 1) // cols) * h), "#CCCCCC"
        )
        for i, n in enumerate(pages):
            with Image.open(Path(tmp) / f"{n}.png") as slide:
                slide.thumbnail((w - 6, h - 6))
                sheet.paste(
                    slide,
                    (
                        (i % cols) * w + (w - slide.width) // 2,
                        (i // cols) * h + (h - slide.height) // 2,
                    ),
                )
        for quality in (85, 60, 35):
            out = BytesIO()
            sheet.save(out, "JPEG", quality=quality)
            if out.tell() <= 245760:
                return ImageContent(
                    type="image",
                    mime_type="image/jpeg",
                    data=base64.b64encode(out.getvalue()).decode("ascii"),
                )
        raise ValueError("Preview exceeds image limit.")


def receipt(data, details, pages):
    content = []
    try:
        content.append(contact_sheet(data, pages))
        details["preview_slides"] = pages
    except (
        OSError,
        ValueError,
        subprocess.SubprocessError,
        Image.DecompressionBombError,
    ) as exc:
        # Failed rendering must never lead to a duplicate save on retry.
        details["preview_error"] = str(exc)
    content.insert(0, TextContent(type="text", text=json.dumps(details)))
    return CallToolResult(content=content, structured_content=details)
