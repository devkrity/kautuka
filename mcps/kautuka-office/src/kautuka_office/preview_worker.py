"""One disposable process per preview. No document paths or user environment on input."""
import io
import json
import os
from pathlib import Path
import subprocess
import sys


def render(ext, selection):
    if os.name == "posix":
        import resource
        for limit, value in [(resource.RLIMIT_CPU, 9), (resource.RLIMIT_FSIZE, 48 << 20),
                             (resource.RLIMIT_AS, 1536 << 20), (resource.RLIMIT_CORE, 0)]:
            hard = resource.getrlimit(limit)[1]
            cap = value if hard == resource.RLIM_INFINITY else min(value, hard)
            resource.setrlimit(limit, (cap, cap))
    import pypdfium2 as pdf
    from PIL import Image, ImageDraw

    if ext != "pdf":
        from oxidocs import binary_path
        result = subprocess.run([binary_path(), ext + "-to-pdf", "input." + ext, "input.pdf"],
                                stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                                stderr=subprocess.DEVNULL, timeout=10)
        if result.returncode:
            raise ValueError(f"Office conversion exited with code {result.returncode}")
    if Path("input.pdf").stat().st_size > 48 << 20:
        raise ValueError("Converted PDF exceeds 48 MiB")
    with pdf.PdfDocument("input.pdf") as doc:
        count = len(doc)
        if not 1 <= count <= 2000:
            raise ValueError("Expected 1 to 2000 pages")
        pages = selection or (list(range(1, count + 1)) if count <= 6 else [1, 2, 3, count-2, count-1, count])
        if not 1 <= len(pages) <= 6 or any(type(n) is not int or not 1 <= n <= count for n in pages):
            raise ValueError(f"Choose up to six pages from 1 to {count}")
        columns = 1 if len(pages) == 1 else 2
        rows = (len(pages) + columns - 1) // columns
        w, h = 960 // columns, 960 // rows
        tiles = []
        for n in pages:
            page = doc[n-1]
            x, y = page.get_size()
            if not (1 <= x <= 20000 and 1 <= y <= 20000):
                raise ValueError("Unsupported page dimensions")
            bitmap = page.render(scale=min((w-8)/x, (h-30)/y))
            tiles.append(bitmap.to_pil().convert("RGB"))
            bitmap.close()
            page.close()
        w = max(i.width for i in tiles) + 8
        h = max(i.height for i in tiles) + 30
        canvas = Image.new("RGB", (columns*w, rows*h), "#dedede")
        draw = ImageDraw.Draw(canvas)
        for i, tile in enumerate(tiles):
            left, top = i % columns * w, i // columns * h
            draw.text((left+5, top+3), str(pages[i]), fill="black", font_size=16)
            canvas.paste(tile, (left+4, top+25))
        for quality in (80, 65, 50, 35):
            buffer = io.BytesIO()
            canvas.save(buffer, "JPEG", quality=quality, optimize=True)
            if buffer.tell() <= 120 * 1024:
                Path("preview.jpg").write_bytes(buffer.getvalue())
                return {"renderedPages": count, "previewPages": pages}
        raise ValueError("Preview exceeds 120 KiB")


if __name__ == "__main__":
    try:
        print(json.dumps(render(sys.argv[1], json.loads(sys.argv[2]))))
    except Exception as exc:
        print(json.dumps({"previewError": type(exc).__name__ + (": " + str(exc) if type(exc) is ValueError else "")}))
