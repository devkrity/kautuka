import os
from io import BytesIO
from pathlib import Path
from tempfile import TemporaryDirectory
from typing import Literal

from mcp.extensions.skills.server import Skills
from mcp.server import MCPServer
from pptx import Presentation
from pptx.chart.data import CategoryChartData
from pptx.dml.color import RGBColor
from pptx.edit import replace_text_at
from pptx.enum.chart import XL_CHART_TYPE
from pptx.errors import PaperRefusal
from pptx.inspect import inspect_text
from pptx.package import patch_save
from pptx.util import Inches, Pt
from pydantic import BaseModel, Field
from storage.attachments import Attachments, validate_package
from storage.working import save

from discovery import register_lookup
from tool_errors import report_errors

root = Path(os.getenv("KAUTUKA_AGENT_FILES") or "/workspace")
app = MCPServer("slides", extensions=[Skills(Path(__file__).with_name("skills"))])
register_lookup(app, root, ".pptx", "find_presentations")
Theme = Literal["ocean", "plum", "forest"]
palettes = {
    "ocean": ("103450", "017C86"),
    "plum": ("462547", "A03D5A"),
    "forest": ("14392C", "257446"),
}


class Slide(BaseModel, extra="forbid"):
    title: str = Field(min_length=1)
    bullets: list[str] = Field(default_factory=list)
    chart: dict[str, float] | None = None
    table: list[list[str]] | None = None


def style(slide, theme, cover=False):
    dark, accent = (RGBColor.from_string(c) for c in palettes[theme])
    fill = slide.background.fill
    fill.solid()
    fill.fore_color.rgb = dark if cover else RGBColor.from_string("FAFBFD")
    for shape in slide.shapes:
        if shape.has_chart:
            for series in shape.chart.series:
                series.format.fill.solid()
                series.format.fill.fore_color.rgb = accent
        if not shape.has_text_frame:
            continue
        heading = shape == slide.shapes.title
        for p in shape.text_frame.paragraphs:
            for run in p.runs:
                run.font.name = "Calibri"
                run.font.size = Pt(38 if cover and heading else 28 if heading else 19)
                run.font.bold = heading
                run.font.color.rgb = (
                    RGBColor.from_string("FFFFFF")
                    if cover
                    else accent
                    if heading
                    else dark
                )


def append(prs, spec):
    if spec.chart is not None and spec.table is not None:
        raise ValueError("Choose one chart or table per slide.")
    slide = prs.slides.add_slide(prs.slide_layouts[1])
    slide.shapes.title.text = spec.title
    body = slide.placeholders[1]
    if spec.bullets:
        body.text = "\n".join(spec.bullets)
    if spec.chart is not None or spec.table is not None:
        x = Inches(5.0 if spec.bullets else 0.65)
        body.width = x - Inches(0.6) if spec.bullets else Inches(0.1)
        box = (x, Inches(1.8), prs.slide_width - x - Inches(0.65), Inches(4.8))
        if spec.chart is not None:
            if not spec.chart:
                raise ValueError("Supply chart labels and numeric values.")
            data = CategoryChartData()
            data.categories = list(spec.chart)
            data.add_series(spec.title, list(spec.chart.values()))
            slide.shapes.add_chart(XL_CHART_TYPE.COLUMN_CLUSTERED, *box, data)
        else:
            rows = spec.table
            if not rows or not rows[0] or any(len(r) != len(rows[0]) for r in rows):
                raise ValueError("Supply equally sized nonempty table rows.")
            table = slide.shapes.add_table(len(rows), len(rows[0]), *box).table
            for i, row in enumerate(rows):
                for j, text in enumerate(row):
                    table.cell(i, j).text = text
    return slide


def publish(name, data):
    validate_package(data, "pptx")
    deck = Presentation(BytesIO(data))
    return {
        "filename": save(root, name, data),
        "slides": len(deck.slides),
        "charts": sum(s.has_chart for page in deck.slides for s in page.shapes),
    }


@app.tool()
@report_errors(PaperRefusal)
def create_presentation(
    filename: str, slides: list[Slide], theme: Theme = "ocean"
) -> dict:
    """Create one native slide per list item, including the cover. Chart is a label-to-number object."""
    if not slides:
        raise ValueError("Provide at least one slide.")
    prs = Presentation()
    prs.slide_width = Inches(13.333)
    for i, item in enumerate(slides):
        cover = (
            i == 0
            and item.chart is None
            and item.table is None
            and len(item.bullets) <= 1
        )
        if cover:
            slide = prs.slides.add_slide(prs.slide_layouts[0])
            slide.shapes.title.text = item.title
            slide.placeholders[1].text = " ".join(item.bullets)
        else:
            slide = append(prs, item)
        for ph in slide.placeholders:
            if ph.width >= Inches(8):
                ph.width = prs.slide_width - Inches(1.3)
        style(slide, theme, cover)
    out = BytesIO()
    prs.save(out)
    return publish(filename.removesuffix(".pptx") + ".pptx", out.getvalue())


@app.tool()
@report_errors(PaperRefusal)
def inspect_presentation(source: str) -> dict:
    """List slide numbers, editable text and chart counts."""
    prs = Presentation(BytesIO(Attachments(root).read(source, {"pptx"})))
    return {
        "slides": [
            {
                "slide": i,
                "text": [s.text[:800] for s in page.shapes if s.has_text_frame],
                "charts": sum(s.has_chart for s in page.shapes),
            }
            for i, page in enumerate(prs.slides, 1)
        ]
    }


@app.tool()
@report_errors(PaperRefusal)
def edit_presentation(
    source: str,
    theme: Theme | None = None,
    clone_slide: int | None = None,
    add_slide: Slide | None = None,
    find: str | None = None,
    replace: str | None = None,
    slide: int | None = None,
) -> dict:
    """Clone a 1-based slide immediately after itself, append a slide, replace text on one slide or restyle the deck."""
    data = Attachments(root).read(source, {"pptx"})
    prs = Presentation(BytesIO(data))
    if not any([theme, clone_slide, add_slide, find]):
        raise ValueError("Supply an edit.")
    if clone_slide is not None:
        if not 1 <= clone_slide <= len(prs.slides):
            raise ValueError("No such slide.")
        prs.slides.clone(clone_slide - 1)
    if add_slide:
        style(append(prs, add_slide), theme or "ocean")
    if find is not None or replace is not None or slide is not None:
        if (
            not find
            or replace is None
            or not slide
            or not 1 <= slide <= len(prs.slides)
        ):
            raise ValueError("Supply slide, find and replace together.")
        hits = [b for b in inspect_text(prs.slides[slide - 1]).blocks if find in b.text]
        if len(hits) != 1:
            raise ValueError(
                f"Expected a unique matching text block, found {len(hits)}."
            )
        replace_text_at(prs, hits[0].anchor, find, replace)
    if theme:
        for i, page in enumerate(prs.slides):
            style(page, theme, i == 0 and page.slide_layout == prs.slide_layouts[0])
    with TemporaryDirectory() as tmp:
        original, result = Path(tmp) / "before.pptx", Path(tmp) / "after.pptx"
        original.write_bytes(data)
        patch_save(str(original), prs, str(result))
        return publish(Path(source).name, result.read_bytes())


if __name__ == "__main__":
    app.run()
