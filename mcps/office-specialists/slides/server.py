from collections import Counter
from pptx.oxml import parse_xml
from pptx.oxml.ns import qn
from pptx.opc.constants import RELATIONSHIP_TYPE as RT
from pptx.enum.shapes import MSO_SHAPE
from preview import receipt, CallToolResult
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
from pptx.enum.chart import XL_CHART_TYPE, XL_LABEL_POSITION
from pptx.enum.dml import MSO_COLOR_TYPE, MSO_FILL
from pptx.errors import PaperRefusal
from pptx.inspect import inspect_text
from pptx.package import patch_save
from pptx.enum.shapes import PP_PLACEHOLDER, MSO_SHAPE_TYPE
from pptx.enum.text import PP_ALIGN, MSO_ANCHOR, MSO_AUTO_SIZE
from pptx.util import Inches, Pt
from pydantic import BaseModel, Field, model_validator
from pptx.oxml.xmlchemy import OxmlElement
from storage.attachments import Attachments, validate_package
from storage.working import save

from discovery import register_lookup
from tool_errors import report_errors

root = Path(os.getenv("KAUTUKA_AGENT_FILES") or "/workspace")
app = MCPServer("slides", extensions=[Skills(Path(__file__).with_name("skills"))])
register_lookup(app, root, ".pptx", "find_presentations")
Theme = Literal["ocean", "plum", "forest", "ink"]
palettes = {
    "ink": ("000000", "1957A5"),
    "ocean": ("103450", "017C86"),
    "plum": ("462547", "A03D5A"),
    "forest": ("14392C", "257446"),
}


class Note(BaseModel, extra="forbid"):
    slide: int = Field(ge=1)
    text: str


class Change(BaseModel, extra="forbid"):
    slide: int = Field(ge=1)
    find: str = Field(min_length=1)
    replace: str


class Point(BaseModel, extra="forbid"):
    label: str = Field(min_length=1)
    value: float = Field(allow_inf_nan=False)


class ChartEdit(BaseModel, extra="forbid"):
    slide: int = Field(ge=1)
    chart: int = Field(
        default=1, ge=1, description="1-based chart number on this slide"
    )
    points: list[Point] = Field(min_length=1)


class Placement(BaseModel, extra="forbid"):
    box: list[float] = Field(
        min_length=4,
        max_length=4,
        description="Left, top, width, height as percentages of slide",
    )

    def bounds(self, prs):
        x, y, w, h = self.box
        if not (0 <= x < x + w <= 100 and 0 <= y < y + h <= 100):
            raise ValueError(f"Box {self.box} must fit inside 0–100 percent.")
        return bounds(prs, *(v / 100 for v in self.box))


class Move(Placement):
    slide: int = Field(ge=1)
    shape: int = Field(ge=1)
    color: str | None = None
    size: float | None = Field(default=None, ge=6, le=300)
    fill: str | None = None


class Element(Placement):
    kind: Literal[
        "text",
        "image",
        "rectangle",
        "ellipse",
        "arrow",
        "chevron",
        "triangle",
        "diamond",
        "chart",
        "table",
    ] = "text"
    text: str | None = None
    chart: list[Point] | None = None
    chart_type: Literal["column", "bar", "line"] | None = None
    table: list[list[str]] | None = None
    image: str | None = None
    fit: Literal["cover", "contain"] = "cover"
    fill: str | None = None
    color: str | None = None
    font: str = "Aptos"
    size: float = Field(default=26, ge=6, le=300)
    bold: bool = False
    align: Literal["left", "center", "right"] = "left"
    rotation: float = Field(default=0, ge=-360, le=360)

    @model_validator(mode="after")
    def check_content(self):
        media = [
            key for key in ("image", "chart", "table") if getattr(self, key) is not None
        ]
        if len(media) > 1:
            raise ValueError("One visual per element.")
        if media:
            if "kind" not in self.model_fields_set:
                self.kind = media[0]
            elif self.kind != media[0]:
                raise ValueError(f"Use kind={media[0]} for this element.")
        return self


def rgb(value):
    try:
        value = value.removeprefix("#").upper()
        if len(value) != 6:
            raise ValueError
        return RGBColor.from_string(value)
    except ValueError:
        raise ValueError(f"Expected six-digit hex colour, got {value!r}.") from None


def draw(prs, page, spec, files):
    if spec.bullets:
        raise ValueError(
            "Put display copy in elements[].text instead of bullets on a custom slide."
        )
    page.name = spec.title
    bg = rgb(spec.background or "FFFFFF")
    page.background.fill.solid()
    page.background.fill.fore_color.rgb = bg
    for kind in ("chart", "table", "image"):
        if getattr(spec, kind) is not None and not any(
            e.kind == kind for e in spec.elements
        ):
            raise ValueError(
                f"Missing {kind} position. Include an element with kind={kind} and box=[left,top,width,height] in percent."
            )
    for e in spec.elements:
        box = e.bounds(prs)
        if e.kind == "image":
            name = e.image or spec.image
            if not name:
                raise ValueError("Supply a PNG or JPEG filename in image.")
            picture(page, name, box, files, e.fit == "cover")
            page.shapes[-1].rotation = e.rotation
            continue
        if e.kind in ("chart", "table"):
            values = getattr(e, e.kind)
            if values is None:
                values = getattr(spec, e.kind)
            if values is None:
                raise ValueError(f"Supply {e.kind} data inside its element.")
            visual = Slide(
                title=spec.title,
                chart_type=e.chart_type or spec.chart_type,
                **{e.kind: values},
            )
            add_visual(page, visual, box, files)
            shape = page.shapes[-1]
            if shape.has_table:
                paint_table(
                    shape.table,
                    rgb(e.color or "132136"),
                    rgb(e.fill or "1957A5"),
                    False,
                )
            elif e.fill:
                paint_chart(shape.chart, rgb(e.fill))
            continue
        if e.kind == "text":
            if not e.text:
                raise ValueError("A text element needs text.")
            shape = page.shapes.add_textbox(*box)
        else:
            shape = page.shapes.add_shape(
                getattr(
                    MSO_SHAPE,
                    {
                        "ellipse": "OVAL",
                        "arrow": "RIGHT_ARROW",
                        "triangle": "ISOSCELES_TRIANGLE",
                    }.get(e.kind, e.kind.upper()),
                ),
                *box,
            )
            shape.line.fill.background()
            shape.shadow.inherit = False
        shape.rotation = e.rotation
        surface = bg
        if e.fill or e.kind != "text":
            surface = rgb(e.fill or "1957A5")
            shape.fill.solid()
            shape.fill.fore_color.rgb = surface
        if e.text:
            frame = shape.text_frame
            frame.text = e.text
            frame.margin_left = frame.margin_top = frame.margin_bottom = (
                frame.margin_right
            ) = 0
            frame.word_wrap = True
            frame.vertical_anchor = MSO_ANCHOR.MIDDLE
            frame.auto_size = MSO_AUTO_SIZE.TEXT_TO_FIT_SHAPE
            contrast = (
                "FFFFFF"
                if sum(c * w for c, w in zip(surface, (0.299, 0.587, 0.114))) < 140
                else "101820"
            )
            for para in frame.paragraphs:
                para.alignment = getattr(PP_ALIGN, e.align.upper())
                para.space_after = Pt(0)
                for run in para.runs:
                    run.font.name = e.font
                    run.font.size = Pt(e.size)
                    run.font.bold = e.bold
                    run.font.color.rgb = rgb(e.color or contrast)


class Slide(BaseModel, extra="forbid"):
    elements: list[Element] | None = Field(
        default=None,
        min_length=1,
        description="Free canvas in paint order. Title is metadata here. Place all visible text explicitly.",
    )
    background: str | None = Field(
        default=None, description="Hex canvas colour for slides with elements"
    )
    notes: str | None = None
    title: str = Field(min_length=1)
    bullets: list[str] = Field(default_factory=list)
    layout: Literal["auto", "standard", "cover", "statement", "split", "steps"] = "auto"
    image: str | None = Field(
        default=None,
        min_length=1,
        description="Existing Agent Files or attachment PNG/JPEG filename",
    )
    chart: list[Point] | None = None
    chart_type: Literal["column", "bar", "line"] = "column"
    table: list[list[str]] | None = None


def deck_theme(prs):
    # Use the latest recognised content heading or cover. For imported decks
    # without a matching palette leave the native master styling alone.
    for slide in reversed(list(prs.slides)):
        title = slide.shapes.title
        if title is None:
            continue
        for run in title.text_frame.paragraphs[0].runs:
            color = run.font.color
            if color.type == MSO_COLOR_TYPE.RGB:
                for name, (_, accent) in palettes.items():
                    if str(color.rgb) == accent:
                        return name
        if slide.background.fill.type == MSO_FILL.SOLID:
            color = slide.background.fill.fore_color
            if color.type == MSO_COLOR_TYPE.RGB:
                for name, (dark, _) in palettes.items():
                    if str(color.rgb) == dark:
                        return name
    return None


def paint_table(table, dark, accent, steps):
    for row, cells in enumerate(table.rows):
        for col, cell in enumerate(cells.cells):
            header = row == 0 and not steps
            number = steps and col == 0
            cell.fill.solid()
            cell.fill.fore_color.rgb = (
                dark
                if header
                else RGBColor.from_string("FAFBFD" if steps or row % 2 else "EFF2F5")
            )
            cell.vertical_anchor = MSO_ANCHOR.MIDDLE
            for p in cell.text_frame.paragraphs:
                for run in p.runs:
                    run.font.name = "Aptos"
                    run.font.bold = header or number
                    run.font.size = Pt(32 if number else 21 if steps else 17)
                    run.font.color.rgb = (
                        RGBColor.from_string("FFFFFF")
                        if header
                        else accent
                        if number
                        else dark
                    )


def paint_chart(chart, accent):
    for series in chart.series:
        if chart.chart_type == XL_CHART_TYPE.LINE_MARKERS:
            series.format.line.color.rgb = accent
            series.format.line.width = Pt(3)
            series.marker.format.fill.solid()
            series.marker.format.fill.fore_color.rgb = accent
            series.marker.format.line.color.rgb = accent
        else:
            series.format.fill.solid()
            series.format.fill.fore_color.rgb = accent


def style(slide, theme, cover=False):
    dark, accent = (RGBColor.from_string(c) for c in palettes[theme])
    highlight = not cover and any(
        ph.placeholder_format.type == PP_PLACEHOLDER.SUBTITLE
        for ph in slide.placeholders
    )
    fill = slide.background.fill
    fill.solid()
    fill.fore_color.rgb = dark if cover else RGBColor.from_string("FAFBFD")
    for shape in slide.shapes:
        if shape.has_table:
            paint_table(shape.table, dark, accent, shape.name == "Steps")
        if shape.has_chart:
            paint_chart(shape.chart, accent)
        if not shape.has_text_frame:
            continue
        heading = shape == slide.shapes.title
        for index, p in enumerate(shape.text_frame.paragraphs):
            lead = highlight and not heading and index == 0
            if lead:
                p.space_after = Pt(16)
            for run in p.runs:
                run.font.name = "Aptos Display" if heading else "Aptos"
                if highlight:
                    size = 52 if lead else 24
                elif heading:
                    size = 46 if cover else 36
                else:
                    size = 21 if cover else 22
                run.font.size = Pt(size)
                run.font.bold = heading or lead
                run.font.color.rgb = (
                    RGBColor.from_string("FFFFFF")
                    if cover
                    else accent
                    if heading
                    else dark
                )


def bounds(prs, left, top, width, height):
    return (
        int(prs.slide_width * left),
        int(prs.slide_height * top),
        int(prs.slide_width * width),
        int(prs.slide_height * height),
    )


def position(shape, prs, *box):
    # A partial transform overrides inherited placeholder dimensions with zeros.
    shape.left, shape.top, shape.width, shape.height = bounds(prs, *box)
    frame = shape.text_frame
    frame.word_wrap = True
    frame.auto_size = MSO_AUTO_SIZE.TEXT_TO_FIT_SHAPE
    frame.vertical_anchor = MSO_ANCHOR.MIDDLE
    for p in frame.paragraphs:
        p.alignment = PP_ALIGN.LEFT


def picture(slide, name, box, files, crop=False):
    data = files.read(name, {"png", "jpg", "jpeg"})
    left, top, width, height = box
    pic = slide.shapes.add_picture(BytesIO(data), left, top)
    fit_picture(pic, box, crop)


def fit_picture(pic, box, crop):
    left, top, width, height = box
    w, h = pic.image.size
    scale = (max if crop else min)(width / w, height / h)
    pic.crop_left = pic.crop_right = max(0, (1 - width / (w * scale)) / 2)
    pic.crop_top = pic.crop_bottom = max(0, (1 - height / (h * scale)) / 2)
    pic.width, pic.height = (
        (width, height) if crop else (int(w * scale), int(h * scale))
    )
    pic.left = left + (width - pic.width) // 2
    pic.top = top + (height - pic.height) // 2


def add_visual(slide, spec, box, files):
    if spec.image:
        picture(slide, spec.image, box, files)
        return
    if spec.chart is not None:
        if not spec.chart:
            raise ValueError("Supply chart labels and numeric values.")
        data = CategoryChartData()
        data.categories = [point.label for point in spec.chart]
        data.add_series(spec.title, [point.value for point in spec.chart])
        kind = {
            "column": XL_CHART_TYPE.COLUMN_CLUSTERED,
            "bar": XL_CHART_TYPE.BAR_CLUSTERED,
            "line": XL_CHART_TYPE.LINE_MARKERS,
        }[spec.chart_type]
        chart = slide.shapes.add_chart(kind, *box, data).chart
        chart.has_title = False
        chart.has_legend = False
        # PowerPoint otherwise inherits a transparent chart area while the PNG
        # renderer assumes white. paper-pptx has no chart-area fill setter.
        surface = OxmlElement("c:spPr")
        solid = OxmlElement("a:solidFill")
        white = OxmlElement("a:srgbClr")
        white.set("val", "FFFFFF")
        solid.append(white)
        surface.append(solid)
        chart.element.find(qn("c:chart")).addnext(surface)
        ink = rgb("16263C")
        for axis in (chart.value_axis, chart.category_axis):
            axis.tick_labels.font.color.rgb = ink
            axis.format.line.color.rgb = ink
        chart.value_axis.has_major_gridlines = False
        chart.plots[0].has_data_labels = True
        labels = chart.plots[0].data_labels
        labels.show_value = True
        labels.font.size = Pt(16)
        labels.font.color.rgb = ink
        if spec.chart_type == "line":
            labels.position = XL_LABEL_POSITION.ABOVE
        if spec.chart_type != "line":
            if all(point.value >= 0 for point in spec.chart):
                chart.value_axis.minimum_scale = 0
            elif all(point.value <= 0 for point in spec.chart):
                chart.value_axis.maximum_scale = 0
        if spec.chart_type == "bar":
            chart.category_axis.reverse_order = True
        return
    steps = spec.layout == "steps"
    rows = (
        [[f"{i:02}", line] for i, line in enumerate(spec.bullets, 1)]
        if steps
        else spec.table
    )
    if not rows or not rows[0] or any(len(r) != len(rows[0]) for r in rows):
        raise ValueError("Supply equally sized nonempty table rows.")
    shape = slide.shapes.add_table(len(rows), len(rows[0]), *box)
    table = shape.table
    if steps:
        shape.name = "Steps"
        table.columns[0].width = box[2] // 7
        table.columns[1].width = box[2] - table.columns[0].width
    for i, row in enumerate(rows):
        for j, text in enumerate(row):
            table.cell(i, j).text = text


def arrange(prs, slide, split, visual=False):
    title, body = slide.shapes.title, slide.placeholders[1]
    lines = body.text.splitlines()
    if split:
        position(title, prs, 0.055, 0.12, 0.34, 0.76)
        position(body, prs, 0.425, 0.10, 0.52, 0.80)
        box = bounds(prs, 0.425, 0.12, 0.52, 0.76)
    else:
        position(title, prs, 0.06, 0.04, 0.88, 0.19)
        position(body, prs, 0.06, 0.25, 0.32 if visual else 0.88, 0.65)
        box = bounds(prs, 0.42 if lines else 0.06, 0.27, 0.52 if lines else 0.88, 0.62)
    for p in body.text_frame.paragraphs:
        p.space_after = Pt(16 if len(lines) <= 5 else 5)
    return box


class Reflow(BaseModel, extra="forbid"):
    slide: int = Field(ge=1)
    layout: Literal["standard", "split"]


def append(prs, spec, files, first=False):
    if spec.elements:
        slide = prs.slides.add_slide(
            min(prs.slide_layouts, key=lambda layout: len(layout.placeholders))
        )
        draw(prs, slide, spec, files)
        cover = False
    else:
        slide, cover = standard_slide(prs, spec, files, first)
    if spec.notes:
        slide.notes_slide.notes_text_frame.text = spec.notes
    return slide, cover


def standard_slide(prs, spec, files, first):
    visual = sum(v is not None for v in (spec.image, spec.chart, spec.table))
    if visual > 1:
        raise ValueError("Choose one image, chart or table per slide.")
    if spec.chart is None and spec.chart_type != "column":
        raise ValueError("Supply chart points with chart_type.")
    layout = spec.layout
    lines = spec.bullets
    if layout == "auto":
        if not visual and not lines:
            layout = "cover"
        elif (
            first
            and spec.chart is None
            and spec.table is None
            and len(lines) <= 2
            and sum(map(len, lines)) <= 120
        ):
            layout = "cover"
        elif not visual and len(lines) == 1 and len(lines[0]) <= 80:
            layout = "statement"
        elif (
            not visual
            and len(lines) in (3, 4)
            and len(spec.title) < 45
            and sum(map(len, lines)) < 240
        ):
            layout = "split"
        else:
            layout = "standard"
    if layout == "statement" and not lines:
        layout = "cover"
    if layout in ("cover", "statement"):
        if spec.table is not None or spec.chart is not None:
            raise ValueError("Use a standard slide for a chart or table.")
        slide = prs.slides.add_slide(prs.slide_layouts[0])
        title, body = slide.shapes.title, slide.placeholders[1]
        title.text, body.text = spec.title, "\n".join(lines)
        width = 0.385 if spec.image else 0.85
        if layout == "cover":
            title.name = "Cover title"
            position(title, prs, 0.065, 0.10, width, 0.43 if lines else 0.80)
            if lines:
                title.text_frame.vertical_anchor = MSO_ANCHOR.BOTTOM
                position(body, prs, 0.065, 0.54, width, 0.35)
            else:
                position(body, prs, 0.065, 0.91, width, 0.07)
        else:
            title.name = "Statement title"
            position(title, prs, 0.065, 0.16, width, 0.23)
            position(body, prs, 0.065, 0.40, width, 0.5)
        body.text_frame.vertical_anchor = MSO_ANCHOR.TOP
        if spec.image:
            add_visual(slide, spec, bounds(prs, 0.48, 0, 0.52, 1), files)
        return slide, layout == "cover"
    steps = layout == "steps"
    if steps and (visual or not lines):
        raise ValueError("Use steps with a nonempty list of bullets only.")
    split = layout == "split" or steps
    if split and visual and lines:
        raise ValueError("Use standard layout to combine bullets with a visual.")
    slide = prs.slides.add_slide(prs.slide_layouts[1])
    title, body = slide.shapes.title, slide.placeholders[1]
    title.text = spec.title
    if lines and not steps:
        body.text = "\n".join(lines)
    box = arrange(prs, slide, split, visual)
    if visual or steps:
        if not lines or steps:
            position(body, prs, 0.06, 0.93, 0.88, 0.05)
        add_visual(slide, spec, box, files)
    return slide, False


@app.tool()
@report_errors(PaperRefusal)
def preview_presentation(source: str, slides: list[int]) -> CallToolResult:
    """View one to six numbered slides at a time. Font substitutions are approximate."""
    data = Attachments(root).read(source, {"pptx"})
    count = len(Presentation(BytesIO(data)).slides)
    if not 1 <= len(slides) <= 6 or not all(1 <= n <= count for n in slides):
        raise ValueError(f"Choose one to six slides from 1 to {count}.")
    return receipt(data, {"filename": source}, slides)


@app.tool()
@report_errors(PaperRefusal)
def presentation_style(source: str) -> dict:
    """Read a reference presentation's master palette, typefaces and most-used explicit styling for reuse."""
    prs = Presentation(BytesIO(Attachments(root).read(source, {"pptx"})))
    theme = parse_xml(prs.slide_master.part.part_related_by(RT.THEME).blob)
    colors = {}
    for slot in theme.find(".//" + qn("a:clrScheme")):
        if len(slot):
            colors[slot.tag.split("}")[-1]] = slot[0].get("lastClr") or slot[0].get(
                "val"
            )
    fonts = Counter()
    ink = Counter()
    for page in prs.slides:
        for fill in [
            page.background.fill,
            *(s.fill for s in page.shapes if hasattr(s, "fill")),
        ]:
            if (
                fill.type == MSO_FILL.SOLID
                and fill.fore_color.type == MSO_COLOR_TYPE.RGB
            ):
                ink[str(fill.fore_color.rgb)] += 1
        for shape in page.shapes:
            if shape.has_text_frame:
                for para in shape.text_frame.paragraphs:
                    for run in para.runs:
                        if run.font.name:
                            fonts[run.font.name] += 1
                        if run.font.color.type == MSO_COLOR_TYPE.RGB:
                            ink[str(run.font.color.rgb)] += 1
    return {
        "used_colors": list(dict(ink.most_common(8))),
        "used_fonts": list(dict(fonts.most_common(5))),
        "master_colors": colors,
        "master_fonts": [e.get("typeface") for e in theme.iter(qn("a:latin"))][:2],
    }


def publish(name, data):
    validate_package(data, "pptx")
    deck = Presentation(BytesIO(data))
    return receipt(
        data,
        {
            "filename": save(root, name, data),
            "slides": len(deck.slides),
            "charts": sum(s.has_chart for page in deck.slides for s in page.shapes),
        },
        list(range(1, min(6, len(deck.slides)) + 1)),
    )


@app.tool()
@report_errors(PaperRefusal)
def create_presentation(
    filename: str, slides: list[Slide], theme: Theme = "ocean"
) -> CallToolResult:
    """Create editable slides. Use elements to compose freely. Keep chart, image or table data inside its positioned element on custom slides."""
    if not slides:
        raise ValueError("Provide at least one slide.")
    prs = Presentation()
    prs.slide_width = Inches(13.333)
    files = Attachments(root)
    for i, item in enumerate(slides):
        slide, cover = append(prs, item, files, first=i == 0)
        if not item.elements:
            style(slide, theme, cover)
    out = BytesIO()
    prs.save(out)
    return publish(filename.removesuffix(".pptx") + ".pptx", out.getvalue())


@app.tool()
@report_errors(PaperRefusal)
def inspect_presentation(source: str, geometry: bool = False) -> dict:
    """Inspect editable text, speaker notes, chart types, pictures, tables and the deck palette."""
    prs = Presentation(BytesIO(Attachments(root).read(source, {"pptx"})))
    return {
        "theme": deck_theme(prs),
        "slides": [
            {
                "slide": i,
                **(
                    {"notes": page.notes_slide.notes_text_frame.text}
                    if page.has_notes_slide
                    and page.notes_slide.notes_text_frame is not None
                    else {}
                ),
                **(
                    {
                        "shapes": [
                            {
                                "shape": j,
                                "name": sh.name,
                                **(
                                    {"text": sh.text[:100]} if sh.has_text_frame else {}
                                ),
                                "box": [
                                    round(100 * v / d, 1)
                                    for v, d in zip(
                                        (sh.left, sh.top, sh.width, sh.height),
                                        (prs.slide_width, prs.slide_height) * 2,
                                    )
                                ],
                            }
                            for j, sh in enumerate(page.shapes, 1)
                            if None not in (sh.left, sh.top, sh.width, sh.height)
                        ]
                    }
                    if geometry
                    else {}
                ),
                "text": [
                    block.text for block in inspect_text(page).blocks if block.text
                ],
                "charts": sum(s.has_chart for s in page.shapes),
                "chart_types": [
                    s.chart.chart_type.name for s in page.shapes if s.has_chart
                ],
                "pictures": sum(
                    s.shape_type == MSO_SHAPE_TYPE.PICTURE for s in page.shapes
                ),
                "tables": sum(s.has_table for s in page.shapes),
            }
            for i, page in enumerate(prs.slides, 1)
        ],
    }


@app.tool()
@report_errors(PaperRefusal)
def edit_presentation(
    source: str,
    theme: Theme | None = None,
    clone_slide: int | None = None,
    add_slide: Slide | None = None,
    changes: list[Change] | None = None,
    reflow: list[Reflow] | None = None,
    moves: list[Move] | None = None,
    notes: list[Note] | None = None,
    charts: list[ChartEdit] | None = None,
) -> CallToolResult:
    """Replace single-series chart points in place with charts. Set speaker notes by slide, move or restyle shapes with moves. Clone or append a slide, replace text across slides or restyle. Use one changes list for all replacements. Reflow simple title and body slides. One revision per call."""
    files = Attachments(root)
    data = files.read(source, {"pptx"})
    prs = Presentation(BytesIO(data))
    if not any([theme, clone_slide, add_slide, changes, reflow, moves, notes, charts]):
        raise ValueError("Supply an edit.")
    if clone_slide is not None:
        if not 1 <= clone_slide <= len(prs.slides):
            raise ValueError("No such slide.")
        prs.slides.clone(clone_slide - 1)
    if add_slide:
        inherited = None if theme else deck_theme(prs)
        page, cover = append(prs, add_slide, files)
        if inherited and not add_slide.elements:
            style(page, inherited, cover)
    for number, change in enumerate(changes or [], 1):
        if change.slide > len(prs.slides):
            raise ValueError(f"Change {number}: no slide {change.slide}.")
        blocks = inspect_text(prs.slides[change.slide - 1]).blocks
        hits = [b for b in blocks if change.find in b.text]
        if len(hits) != 1 or hits[0].text.count(change.find) != 1:
            raise ValueError(
                f"Change {number} on slide {change.slide}: expected one match in a single text block, "
                f"found {sum(b.text.count(change.find) for b in hits)}. No revision saved."
            )
        replace_text_at(prs, hits[0].anchor, change.find, change.replace)
    for request in reflow or []:
        if request.slide > len(prs.slides):
            raise ValueError(f"No slide {request.slide}.")
        page = prs.slides[request.slide - 1]
        if (
            page.slide_layout != prs.slide_layouts[1]
            or len(page.shapes) != 2
            or page.shapes.title is None
            or not all(s.is_placeholder and s.has_text_frame for s in page.shapes)
            or not any(ph.placeholder_format.idx == 1 for ph in page.placeholders)
        ):
            raise ValueError(
                f"Slide {request.slide} is not a simple title and body slide."
            )
        arrange(prs, page, request.layout == "split")
    for update in charts or []:
        if update.slide > len(prs.slides):
            raise ValueError(f"No slide {update.slide}.")
        targets = [s.chart for s in prs.slides[update.slide - 1].shapes if s.has_chart]
        if update.chart > len(targets):
            raise ValueError(f"No chart {update.chart} on slide {update.slide}.")
        chart = targets[update.chart - 1]
        if len(chart.series) != 1:
            raise ValueError("Point replacement requires a single-series chart.")
        chart.replace_data_safe(
            [pt.label for pt in update.points],
            [(chart.series[0].name, [pt.value for pt in update.points])],
        )
    for note in notes or []:
        if note.slide > len(prs.slides):
            raise ValueError("No such slide for speaker notes.")
        page = prs.slides[note.slide - 1]
        if page.has_notes_slide:
            page.replace_notes_text(note.text)
        else:
            page.notes_slide.notes_text_frame.text = note.text
    for move in moves or []:
        if move.slide > len(prs.slides) or move.shape > len(
            prs.slides[move.slide - 1].shapes
        ):
            raise ValueError("No such slide or shape.")
        sh = prs.slides[move.slide - 1].shapes[move.shape - 1]
        box = move.bounds(prs)
        if sh.shape_type == MSO_SHAPE_TYPE.PICTURE and (sh.width, sh.height) != box[2:]:
            fit_picture(sh, box, True)
        else:
            sh.left, sh.top, sh.width, sh.height = box
        if move.fill:
            if sh.has_chart:
                paint_chart(sh.chart, rgb(move.fill))
            elif sh.has_text_frame:
                sh.fill.solid()
                sh.fill.fore_color.rgb = rgb(move.fill)
            else:
                raise ValueError("Fill applies to shapes, text boxes or charts.")
        if move.color or move.size:
            if not sh.has_text_frame:
                raise ValueError("Text colour and size require a text shape.")
            for para in sh.text_frame.paragraphs:
                for run in para.runs:
                    if move.color:
                        run.font.color.rgb = rgb(move.color)
                    if move.size:
                        run.font.size = Pt(move.size)
    if theme:
        for i, page in enumerate(prs.slides):
            title = page.shapes.title
            cover = title is not None and (
                title.name == "Cover title"
                or (
                    i == 0
                    and page.slide_layout == prs.slide_layouts[0]
                    and title.name != "Statement title"
                )
            )
            if title is not None:
                style(page, theme, cover)
    with TemporaryDirectory() as tmp:
        original, result = Path(tmp) / "before.pptx", Path(tmp) / "after.pptx"
        original.write_bytes(data)
        patch_save(str(original), prs, str(result))
        return publish(Path(source).name, result.read_bytes())


if __name__ == "__main__":
    app.run()
