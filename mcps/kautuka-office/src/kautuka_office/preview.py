"""Connector-owned preview of the exact download. A failed preview never cancels delivery."""
import json
import os
from pathlib import Path
import signal
import subprocess
import sys
from tempfile import TemporaryDirectory

WORKER = Path(__file__).with_name("preview_worker.py").resolve()


def preview(data, ext, pages=None):
    try:
        with TemporaryDirectory() as folder:
            root = Path(folder)
            (root / ("input." + ext)).write_bytes(data)
            env = {k: os.environ[k] for k in ("SystemRoot", "WINDIR") if k in os.environ}
            env.update(HOME=folder, TMPDIR=folder, TEMP=folder, TMP=folder, RAYON_NUM_THREADS="1")
            with subprocess.Popen([sys.executable, "-I", "-B", str(WORKER), ext, json.dumps(pages)],
                                  env=env, cwd=root, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                                  stderr=subprocess.DEVNULL, start_new_session=os.name == "posix") as proc:
                try:
                    output, _ = proc.communicate(timeout=13)
                except subprocess.TimeoutExpired:
                    if os.name == "posix":
                        os.killpg(proc.pid, signal.SIGKILL)
                    else:
                        proc.kill()
                    proc.communicate()
                    return {"previewError": "Render timed out"}, None
            if proc.returncode:
                return {"previewError": f"Renderer exited with code {proc.returncode}"}, None
            info = json.loads(output)
            if "previewError" in info:
                return info, None
            with (root / "preview.jpg").open("rb") as stream:
                picture = stream.read(120 * 1024 + 1)
            if not picture.startswith(b"\xff\xd8") or len(picture) > 120 * 1024:
                return {"previewError": "Invalid preview size or type"}, None
            return info, picture
    except Exception as error:
        return {"previewError": type(error).__name__}, None

def structure(data, ext):
    from io import BytesIO
    from zipfile import ZipFile
    from .attachments import MAIN_PARTS
    from lxml import etree as xml
    if ext == "pdf":
        from pypdf import PdfReader
        return {"pages": len(PdfReader(BytesIO(data)).pages)}
    with ZipFile(BytesIO(data)) as archive:
        root = xml.fromstring(archive.read(MAIN_PARTS[ext]), xml.XMLParser(resolve_entities=False, no_network=True))
        if ext == "docx":
            body = root.find("{*}body")
            return {"paragraphs": len(body.findall("{*}p")), "tables": len(body.findall("{*}tbl")),
                    "sections": len(body.findall(".//{*}sectPr"))}
        if ext == "pptx":
            return {"slides": len(root.findall("{*}sldIdLst/{*}sldId"))}
        return {"worksheets": len(root.findall("{*}sheets/{*}sheet")),
                "tables": sum(n.startswith("xl/tables/") and n.endswith(".xml") for n in archive.namelist())}


def worksheet(data, sheet, area):
    """Filter a disposable rendering copy. Never modify the saved workbook."""
    from .sheets import Package, S, xl_cell_to_rowcol
    import re
    book = Package(data)
    if sheet not in book.sheets:
        raise ValueError("Choose an existing sheet name.")
    path = book.sheets[sheet]
    workbook = book.xml("xl/workbook.xml")
    sheets = workbook.find(S + "sheets")
    for node in list(sheets):
        if node.get("name") != sheet:
            sheets.remove(node)
        elif node.get("state", "visible") != "visible":
            raise ValueError("Choose a visible worksheet.")
    book.dirty.add("xl/workbook.xml")
    if area:
        if not re.fullmatch(r"[A-Z]{1,3}[1-9]\d{0,6}:[A-Z]{1,3}[1-9]\d{0,6}", area):
            raise ValueError("Use a rectangular A1 range such as B2:F10.")
        (top, left), (bottom, right) = map(xl_cell_to_rowcol, area.split(":"))
        if not (0 <= bottom-top < 100 and 0 <= right-left < 30 and right < 16384 and bottom < 1048576):
            raise ValueError("Choose at most 100 rows and 30 columns within the worksheet.")
        tree = book.xml(path)
        for row in tree.findall(S+"sheetData/"+S+"row"):
            for cell in row.findall(S+"c"):
                r, c = xl_cell_to_rowcol(cell.get("r"))
                if not (top <= r <= bottom and left <= c <= right):
                    row.remove(cell)
            if not len(row):
                row.getparent().remove(row)
        for tag in ("drawing", "tableParts", "mergeCells", "conditionalFormatting", "autoFilter"):
            for child in tree.findall(S+tag):
                tree.remove(child)
        dim = tree.find(S+"dimension")
        if dim is not None:
            dim.set("ref", area)
        book.dirty.add(path)
    return book.save()
