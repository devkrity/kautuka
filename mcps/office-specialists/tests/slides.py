from mcp.server.mcpserver.exceptions import ToolError
import asyncio
from zipfile import ZipFile
from base64 import b64decode
from io import BytesIO
from unittest.mock import patch
from server import ChartEdit, Note, app, presentation_style, preview_presentation, Move
from PIL import Image
from server import (
    Reflow,
    Change,
    Presentation,
    Slide,
    create_presentation,
    edit_presentation,
    inspect_presentation,
    root,
)


def saved(fn):
    def call(*args, **kwargs):
        result = fn(*args, **kwargs)
        assert result.content[-1].type == "image", result.structured_content
        return result.structured_content

    return call


create_presentation = saved(create_presentation)
edit_presentation = saved(edit_presentation)
a = create_presentation(
    "Team",
    [
        Slide(title="Delivery"),
        Slide(title="Milestones", bullets=["Discovery", "Release"]),
        Slide(
            title="Orders",
            chart=[{"label": "January", "value": 4}, {"label": "February", "value": 8}],
        ),
        Slide(title="Teams", table=[["Office", "Leads"], ["North", "2"]]),
        Slide(title="Next", bullets=["Review results"]),
    ],
)
assert a["slides"] == 5
updated = edit_presentation(
    a["filename"],
    charts=[
        ChartEdit(
            slide=3, points=[{"label": "Jan", "value": 4}, {"label": "Feb", "value": 2}]
        )
    ],
    changes=[Change(slide=3, find="Orders", replace="Fewer orders")],
    notes=[Note(slide=3, text="Down")],
)
page = Presentation(root / updated["filename"]).slides[2]
native = next(sh.chart for sh in page.shapes if sh.has_chart)
assert tuple(native.series[0].values) == (4, 2)
assert page.notes_slide.notes_text_frame.text == "Down"
assert page.shapes.title.text == "Fewer orders"

with ZipFile(BytesIO(native.part.chart_workbook.xlsx_part.blob)) as book:
    assert b"<v>2</v>" in book.read("xl/worksheets/sheet1.xml")
b = edit_presentation(a["filename"], theme="plum", clone_slide=3)
assert b["charts"] == 2 and b["slides"] == 6
c = edit_presentation(
    b["filename"], changes=[Change(slide=4, find="Orders", replace="Forecast")]
)
deck = Presentation(root / c["filename"])
assert deck.slides[2].shapes.title.text == "Orders"
assert deck.slides[3].shapes.title.text == "Forecast"
assert str(deck.slides[0].background.fill.fore_color.rgb) == "462547"
charts = [s.chart for p in deck.slides for s in p.shapes if s.has_chart]
assert all(tuple(ch.series[0].values) == (4, 8) for ch in charts)
assert len({ch.part.chart_workbook.xlsx_part.partname for ch in charts}) == 2
assert list(charts[0].plots[0].categories) and [
    c.label for c in charts[0].plots[0].categories
] == ["January", "February"]
assert inspect_presentation(c["filename"])["slides"][1]["text"] == [
    "Milestones",
    "Discovery",
    "Release",
]
d = edit_presentation(
    c["filename"],
    changes=[
        Change(slide=2, find="Discovery", replace="Design"),
        Change(slide=2, find="Release", replace="Launch"),
        Change(slide=4, find="Forecast", replace="Budget"),
    ],
    add_slide=Slide(title="Next steps", bullets=["Approve"]),
)
assert len(list(root.glob("*.pptx"))) == 5
deck = Presentation(root / d["filename"])
assert (
    str(deck.slides[-1].shapes.title.text_frame.paragraphs[0].runs[0].font.color.rgb)
    == "A03D5A"
)
assert deck.slides[1].placeholders[1].text == "Design\nLaunch"
assert deck.slides[3].shapes.title.text == "Budget"
for slide in deck.slides:
    for ph in slide.placeholders:
        assert ph.height > 0 and ph.width > 0
        assert ph.top >= 0 and ph.top + ph.height <= deck.slide_height
        assert ph.left >= 0 and ph.left + ph.width <= deck.slide_width
    assert (
        slide.shapes.title.top + slide.shapes.title.height <= slide.placeholders[1].top
    )
previous = set(root.iterdir())
try:
    edit_presentation(
        d["filename"],
        changes=[
            Change(slide=2, find="Launch", replace="Ship"),
            Change(slide=4, find="Absent", replace="Ignore"),
        ],
    )
except ToolError as exc:
    assert "Change 2 on slide 4" in str(exc)
else:
    raise AssertionError("Invalid batch must fail")
assert set(root.iterdir()) == previous
try:
    edit_presentation(a["filename"], clone_slide=99)
except ToolError as exc:
    assert "No such slide" in str(exc)
else:
    raise AssertionError("Invalid slide must be rejected")
assert set(root.iterdir()) == previous
Image.new("RGB", (90, 60), "black").save(root / "photo.png")
points = [{"label": "Jan", "value": 10}, {"label": "Feb", "value": 12}]
result = create_presentation(
    "Visual",
    [
        Slide(title="Intro", image="photo.png"),
        Slide(title="How", layout="steps", bullets=["First", "Second"]),
        Slide(title="What", layout="standard", bullets=["One", "Two", "Three"]),
        Slide(title="Sales", chart=points, chart_type="bar"),
        Slide(title="Trend", chart=points, chart_type="line"),
        Slide(title="Result", layout="statement", bullets=["$22"]),
    ],
)
before = inspect_presentation(result["filename"])
assert before["slides"][0]["pictures"] == 1
assert before["slides"][1]["text"] == ["How", "01", "First", "02", "Second"]
assert before["slides"][3]["chart_types"] == ["BAR_CLUSTERED"]
assert before["slides"][4]["chart_types"] == ["LINE_MARKERS"]
revised = edit_presentation(
    result["filename"],
    reflow=[Reflow(slide=3, layout="split")],
    changes=[Change(slide=2, find="Second", replace="Finish")],
    theme="forest",
    add_slide=Slide(title="Image", image="photo.png"),
)
deck = Presentation(root / revised["filename"])
assert (
    deck.slides[2].shapes.title.left + deck.slides[2].shapes.title.width
    <= deck.slides[2].placeholders[1].left
)
assert deck.slides[3].shapes[-1].chart.value_axis.minimum_scale == 0
assert deck.slides[1].shapes[-1].table.cell(1, 1).text == "Finish"
assert inspect_presentation(revised["filename"])["theme"] == "forest"
for i in (0, 6):
    pic = deck.slides[i].shapes[-1]
    assert abs(pic.width / pic.height - 1.5) < 0.001
    assert pic.image.blob == (root / "photo.png").read_bytes()
previous = set(root.iterdir())
for kwargs in (
    dict(reflow=[Reflow(slide=4, layout="split")]),
    dict(add_slide=Slide(title="Escape", image="../photo.png")),
    dict(add_slide=Slide(title="Bad", layout="steps", image="photo.png")),
):
    try:
        edit_presentation(result["filename"], **kwargs)
    except ToolError:
        pass
    else:
        raise AssertionError("Invalid layout or image must fail")
assert set(root.iterdir()) == previous
print(a, b, c, revised)
elements = [
    {"kind": "image", "image": "photo.png", "box": [50, 0, 50, 100]},
    {
        "text": "Impact",
        "box": [6, 14, 40, 35],
        "size": 42,
        "color": "#FFFEEE",
        "font": "Arial",
    },
]
for i, kind in enumerate(
    ["ellipse", "rectangle", "arrow", "triangle", "diamond", "chevron"]
):
    elements.append({"kind": kind, "fill": "DCC134", "box": [5 + i * 7, 70, 5, 9]})
response = asyncio.run(
    app.call_tool(
        "create_presentation",
        {
            "filename": "Design",
            "slides": [
                {
                    "title": "Hero",
                    "elements": elements,
                    "notes": "Say hello",
                    "background": "071A30",
                },
                {
                    "title": "Growth",
                    "elements": [
                        {
                            "kind": "chart",
                            "chart": [{"label": "Q1", "value": 12}],
                            "box": [8, 10, 76, 80],
                            "fill": "FD5522",
                        }
                    ],
                },
                {
                    "title": "Grid",
                    "table": [["Region"], ["South"]],
                    "elements": [{"kind": "table", "box": [10, 10, 80, 80]}],
                },
            ],
        },
    )
)
meta = response.structured_content
assert meta["charts"] == 1 and meta["preview_slides"] == [1, 2, 3], meta
jpeg = b64decode(response.content[-1].data)
assert (
    len(jpeg) < 245760 and Image.open(BytesIO(jpeg)).convert("L").getextrema()[0] < 40
)
path = meta["filename"]
deck = Presentation(root / path)
assert deck.slides[0].notes_slide.notes_text_frame.text == "Say hello"
assert (
    Slide(title="Photo", elements=[dict(image="photo.png", box=[0, 0, 100, 100])])
    .elements[0]
    .kind
    == "image"
)
assert (
    Slide(
        title="Data",
        elements=[dict(chart=[{"label": "Q", "value": 3}], box=[0, 0, 100, 100])],
    )
    .elements[0]
    .kind
    == "chart"
)
chart = deck.slides[1].shapes[0].chart
assert chart.element.find("./{*}spPr/{*}solidFill/{*}srgbClr").get("val") == "FFFFFF"
assert str(chart.category_axis.tick_labels.font.color.rgb) == "16263C"
assert str(chart.plots[0].data_labels.font.color.rgb) == "16263C"
photo = deck.slides[0].shapes[0]
assert photo.crop_left > 0 and photo.crop_left == photo.crop_right
assert len(deck.slides[0].shapes) == 8
style = presentation_style(path)
assert "071A30" in style["used_colors"] and "Arial" in style["used_fonts"]
moved = edit_presentation(
    path,
    notes=[Note(slide=1, text="Updated opening"), Note(slide=2, text="New notes")],
    moves=[
        Move(slide=1, shape=2, box=[10, 10, 40, 30], color="83C902", size=38),
        Move(slide=1, shape=1, box=[0, 0, 100, 100]),
        Move(slide=2, shape=1, box=[10, 10, 80, 80], fill="1957A5"),
    ],
    changes=[Change(slide=1, find="Impact", replace="Result")],
)
edited = Presentation(root / moved["filename"])
assert (
    edited.slides[0].shapes[0].crop_top > 0
    and edited.slides[0].shapes[0].crop_left == 0
)
assert (
    str(edited.slides[0].shapes[1].text_frame.paragraphs[0].runs[0].font.color.rgb)
    == "83C902"
)
assert (
    str(edited.slides[1].shapes[0].chart.series[0].format.fill.fore_color.rgb)
    == "1957A5"
)
view = inspect_presentation(moved["filename"], geometry=True)["slides"][0]
assert view["notes"] == "Updated opening"
assert inspect_presentation(moved["filename"])["slides"][1]["notes"] == "New notes"
assert view["shapes"][1]["box"] == [10, 10, 40, 30] and "Result" in view["text"]
assert preview_presentation(path, [3, 1]).structured_content["preview_slides"] == [3, 1]
with patch("preview.subprocess.run", side_effect=OSError("unavailable")):
    failed = preview_presentation(path, [1])
    assert failed.structured_content["preview_error"] == "unavailable"
before = set(root.iterdir())
for extra in [
    {"box": [25, 25, 90, 20], "text": "Outside"},
    {"kind": "image", "image": "../photo.png", "box": [0, 0, 100, 100]},
]:
    try:
        create_presentation("Invalid", [Slide(title="No", elements=[extra])])
    except ToolError:
        pass
    else:
        raise AssertionError("Unsafe input accepted")
assert before == set(root.iterdir())
print("Canvas, brand, geometry, notes, preview, image crop and file boundaries passed")
