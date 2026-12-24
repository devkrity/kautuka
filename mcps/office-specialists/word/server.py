import os
from io import BytesIO
from pathlib import Path
from tempfile import TemporaryDirectory
from typing import Literal

from docx import Document
from docx.errors import PaperRefusal
from docx.package import patch_save
from docx.search import find_one
from docx.shared import Inches, Pt, RGBColor
from mcp.extensions.skills.server import Skills
from mcp.server import MCPServer
from pydantic import BaseModel, Field
from storage.attachments import Attachments, validate_package
from storage.working import save

from discovery import register_lookup
from tool_errors import report_errors

root = Path(os.getenv("KAUTUKA_AGENT_FILES") or "/workspace")
app = MCPServer("word", extensions=[Skills(Path(__file__).with_name("skills"))])
register_lookup(app, root, ".docx", "find_documents")


class Text(BaseModel, extra="forbid"):
    text: str
    style: Literal["Normal", "Heading 1", "Heading 2", "List Bullet", "Quote"] = (
        "Normal"
    )
    bold: bool = False


class Table(BaseModel, extra="forbid"):
    rows: list[list[str]] = Field(min_length=1)


def publish(filename, data):
    validate_package(data, "docx")
    check = Document(BytesIO(data))
    return {
        "filename": save(root, filename, data),
        "paragraphs": len(check.paragraphs),
        "tables": len(check.tables),
        "revisions": len(check.revisions),
    }


@app.tool()
@report_errors(PaperRefusal)
def create_document(
    filename: str,
    title: str,
    blocks: list[Text | Table],
    accent: str = "185B70",
    compact: bool = False,
) -> dict:
    """Create a Word report. Title is added automatically. Set bold=true on text blocks for bold type. Accent is RGB hex. Use compact for one-page briefs."""
    doc = Document()
    if compact:
        section = doc.sections[0]
        section.left_margin = section.right_margin = Inches(0.7)
        section.top_margin = section.bottom_margin = Inches(0.65)
        doc.styles["Title"].font.size = Pt(20)
        for key in ("Normal", "List Bullet", "Title", "Heading 1", "Heading 2"):
            fmt = doc.styles[key].paragraph_format
            fmt.space_before = Pt(6 if key.startswith("Heading") else 0)
            fmt.space_after = Pt(3)
            fmt.line_spacing = 1.0
    for key in ("Title", "Heading 1", "Heading 2"):
        doc.styles[key].font.color.rgb = RGBColor.from_string(
            accent.removeprefix("#").upper()
        )
    doc.add_heading(title, 0)
    for block in blocks:
        if isinstance(block, Text):
            p = doc.add_paragraph(block.text, block.style)
            if block.bold:
                for run in p.runs:
                    run.bold = True
        else:
            width = len(block.rows[0])
            if not width or any(len(r) != width for r in block.rows):
                raise ValueError("Supply equally sized nonempty table rows.")
            table = doc.add_table(rows=0, cols=width)
            table.style = "Light Shading Accent 1"
            for row in block.rows:
                for cell, value in zip(table.add_row().cells, row):
                    cell.text = value
    out = BytesIO()
    doc.save(out)
    return publish(filename.removesuffix(".docx") + ".docx", out.getvalue())


@app.tool()
@report_errors(PaperRefusal)
def inspect_document(source: str, start: int = 0, limit: int = 40) -> dict:
    """Read Word text and table rows, including the count of tracked revisions."""
    doc = Document(BytesIO(Attachments(root).read(source, {"docx"})))
    count = len(doc.revisions)
    doc.revisions.accept_all()  # Inspect the current view without rewriting the original.
    stop = start + min(100, max(1, limit))
    return {
        "paragraphs": [p.text for p in doc.paragraphs[start:stop]],
        "bold_paragraphs": [
            i
            for i, p in enumerate(doc.paragraphs[start:stop], start)
            if p.runs and all(r.bold for r in p.runs if r.text)
        ],
        "tables": [
            [[c.text for c in row.cells] for row in t.rows[start:stop]]
            for t in doc.tables[:10]
        ],
        "revisions": count,
    }


class Change(BaseModel, extra="forbid"):
    find: str = Field(min_length=1)
    replace: str
    occurrence: int | None = Field(default=None, ge=1)


@app.tool()
@report_errors(PaperRefusal)
def edit_document(
    source: str, changes: list[Change], tracked: bool = True, author: str = "Kautuka"
) -> dict:
    """Replace exact text, including in table cells. For ambiguous matches give a 1-based occurrence. Save a new revision."""
    if not changes:
        raise ValueError("Provide at least one change.")
    data = Attachments(root).read(source, {"docx"})
    doc = Document(BytesIO(data))
    for change in changes:
        if change.find == change.replace:
            raise ValueError("Replacement is identical to the original.")
        span = find_one(doc, change.find, nth=change.occurrence)
        span.replace(change.replace, tracked=tracked, author=author)
    with TemporaryDirectory() as tmp:
        original, result = Path(tmp) / "original.docx", Path(tmp) / "result.docx"
        original.write_bytes(data)
        patch_save(original, doc, result)
        return dict(
            publish(Path(source).name, result.read_bytes()), changes=len(changes)
        )


if __name__ == "__main__":
    app.run()
