"""Optional custom composition, independently of the four default layouts."""

from io import BytesIO

import pytest
from PIL import Image
from pptx import Presentation
from pypdf import PdfReader

from kautuka_office.frames import validate_frames
from kautuka_office.operations import validate
from kautuka_office.server import execute

TITLE = {"part": "title", "box": [4, 8, 72, 24]}
BODY = {"part": "body", "box": [4, 32, 72, 50]}
OP = {"op": "slide", "title": "Review", "body": ["Part one", "Part two"], "frames": [TITLE, BODY]}


def test_normalized_defaults_and_adjacent_edges():
    title, body = validate_frames(OP, "pptx")
    assert title == TITLE | dict(bold=True, size=34, color="foreground", align="left")
    assert body == BODY | dict(bold=False, size=22, color="foreground", align="left")
    assert "fill" not in title and "size" not in TITLE
    title, body = validate_frames(OP | {"op": "page"}, "pdf")
    assert (title["size"], body["size"]) == (32, 14)


@pytest.mark.parametrize("ext", ["pdf", "pptx"])
def test_decorations_draw_behind_content_in_stable_order(ext):
    panel = {"part": "rect", "box": [0, 0, 100, 100], "fill": "foreground"}
    dot = {"part": "ellipse", "box": [90, 90, 5, 5], "fill": "accent"}
    frames = validate_frames(OP | {"frames": [BODY, panel, TITLE, dot]}, ext)
    assert [f["part"] for f in frames] == ["rect", "ellipse", "body", "title"]
    assert frames[2]["color"] == frames[3]["color"] == "background"


@pytest.mark.parametrize("frames", [
    [], [TITLE], [TITLE, TITLE, BODY],
    [TITLE, BODY | {"part": "body:0"}], [TITLE, BODY, BODY | {"part": "body:1"}],
    [TITLE, BODY | {"part": "chart"}], [TITLE, BODY | {"part": "image"}],
    [TITLE, BODY | {"box": [4, 31, 50, 50]}], [TITLE, BODY | {"box": [-1, 33, 20, 60]}],
    [TITLE, BODY | {"box": [4, 33, 99, 60]}], [TITLE, BODY | {"box": [True, 50, 20, 40]}],
    [TITLE, BODY | {"box": [0, 50, 1, 0]}], [TITLE, BODY | {"box": [0, 50, float("nan"), 1]}],
    [TITLE | {"size": 120}, BODY], [TITLE | {"size": 5}, BODY], [TITLE | {"bold": "no"}, BODY],
    [TITLE | {"align": "bottom"}, BODY], [TITLE | {"color": "ff000z"}, BODY],
    [TITLE | {"color": "accent", "fill": "accent"}, BODY], [TITLE | {"text": "Other"}, BODY],
    [{"part": "rect", "box": [0, 0, 100, 100], "fill": "foreground"}, TITLE | {"color": "foreground"}, BODY],
    [{"part": "ellipse", "box": [1, 1, 2, 2]}] * 11 + [TITLE, BODY],
])
def test_invalid_frames_rejected_before_render(frames):
    with pytest.raises(ValueError):
        validate("pptx", [OP | {"frames": frames}])


@pytest.mark.parametrize("ext", ["pdf", "pptx"])
def test_implicit_text_colour_on_dark_panel(ext):
    panel = {"part": "rect", "box": [0, 0, 100, 30], "fill": "foreground"}
    _, title, body = validate_frames(OP | {"frames": [panel, TITLE | {"box": [4, 8, 72, 20]},
                                                       BODY | {"fill": "foreground"}]}, ext)
    assert title["color"] == body["color"] == "background"


def test_incompatible_content_does_not_disappear():
    for extra in ({"layout": "cover"}, {"asset": "ignored.png"}, {"series": []}, {"chart_type": "column"}):
        with pytest.raises(ValueError):
            validate("pptx", [OP | extra])


@pytest.mark.parametrize("ext", ["pdf", "pptx"])
def test_native_composition_remains_editable(ext, tmp_path):
    folder = tmp_path / "attachments"
    folder.mkdir()
    Image.new("RGB", (240, 120), "#13579B").save(folder / "picture.png")
    op = OP | {
        "op": "page" if ext == "pdf" else "slide",
        "asset": "picture.png",
        "frames": [
            {"part": "rect", "box": [0, 0, 44, 100], "fill": "foreground"},
            {"part": "ellipse", "box": [4, 4, 6, 6]},
            {"part": "title", "box": [4, 14, 36, 24], "size": 30, "color": "background"},
            {"part": "body:0", "box": [4, 46, 36, 38], "color": "background", "size": 16},
            {"part": "image", "box": [47, 6, 49, 54]},
            {"part": "body:1", "box": [47, 66, 49, 25], "align": "center", "bold": True, "fill": "accent"},
        ],
    }
    if ext == "pptx":
        op["notes"] = "Review both items."
    args = {"filename": "Design." + ext, "operations": [op]}
    result = execute("write_" + ext, args, tmp_path, {}, False)
    item, = result.structured_content["documents"]
    data = (tmp_path / item["name"]).read_bytes()
    (folder / item["name"]).write_bytes(data)
    edit = {"op": "replace_text", "old": "Review", "new": "Draft"}
    edit.update({"slide": 0} if ext == "pptx" else {"page": 1})
    revised = execute("write_" + ext, args | {"source": item["name"], "operations": [edit]}, tmp_path, {}, False)
    fresh = BytesIO((tmp_path / revised.structured_content["documents"][0]["name"]).read_bytes())
    if ext == "pptx":
        slide = Presentation(fresh).slides[0]
        assert slide.notes_slide.notes_text_frame.text == "Review both items."
        assert len(slide.shapes) == 6 and slide.shapes[2].text == "Draft"
        assert slide.shapes[4].width / slide.shapes[4].height == pytest.approx(2, abs=0.001)
        assert slide.shapes[3].text == "Part one" and slide.shapes[5].text == "Part two"
    else:
        page = PdfReader(fresh).pages[0]
        assert page.images[0].image.size == (240, 120)
        assert all(s in page.extract_text() for s in ("Draft", "Part one", "Part two"))
    assert (folder / item["name"]).read_bytes() == data


def test_frame_chart_keeps_native_values(tmp_path):
    op = {"op": "slide", "title": "Stock", "categories": ["A", "B"], "series": [{"name": "Stock", "values": [2, 3]}],
          "frames": [TITLE, {"part": "chart", "box": [4, 36, 92, 60]}]}
    result = execute("write_pptx", {"filename": "Stock.pptx", "operations": [op]}, tmp_path, {}, False)
    deck = Presentation(BytesIO((tmp_path / result.structured_content["documents"][0]["name"]).read_bytes()))
    assert tuple(deck.slides[0].shapes[1].chart.series[0].values) == (2, 3)

@pytest.mark.parametrize("ext", ["pdf", "pptx"])
def test_photo_can_fill_a_panel_without_stretching_or_discarding_original(ext, tmp_path):
    folder = tmp_path / "attachments"
    folder.mkdir()
    photo = folder / "river.jpg"
    Image.new("RGB", (400, 150), "#205A81").save(photo)
    panel = {"part": "image", "box": [50, 0, 50, 100], "fit": "cover"}
    op = {
        "op": "page" if ext == "pdf" else "slide", "title": "River", "asset": photo.name,
        "frames": [{"part": "title", "box": [3, 12, 43, 27]}, panel],
    }
    args = {"filename": "River." + ext, "operations": [op]}
    result = execute("write_" + ext, args, tmp_path, {}, False)
    document = BytesIO((tmp_path / result.structured_content["documents"][0]["name"]).read_bytes())
    if ext == "pdf":
        page = PdfReader(document).pages[0]
        assert page["/Resources"]["/XObject"]["/Photo"].get_data() == photo.read_bytes()
        operators = page.get_contents().operations
        index = next(i for i, (_, operator) in enumerate(operators) if operator == b"W")
        assert operators[index - 1][1] == b"re"
        assert list(operators[index - 1][0]) == pytest.approx([297.5, 0, 297.5, 842])
        assert float(operators[index + 2][0][0]) / float(operators[index + 2][0][3]) == pytest.approx(400 / 150)
    else:
        deck = Presentation(document)
        picture = deck.slides[0].shapes[1]
        assert picture.image.blob == photo.read_bytes()
        assert (picture.left, picture.top, picture.width, picture.height) == (
            deck.slide_width // 2, 0, deck.slide_width // 2, deck.slide_height,
        )
        assert picture.crop_left == picture.crop_right and picture.crop_left > 0
        assert picture.crop_top == picture.crop_bottom == 0

    panel["fit"] = "stretch"
    with pytest.raises(ValueError, match="contain or cover"):
        validate_frames(op, ext)


@pytest.mark.parametrize("ext", ["pdf", "pptx"])
@pytest.mark.parametrize("accent,choice", [("1F6F54", "background"), ("FCE3B2", "foreground")])
def test_accent_panel_uses_more_legible_theme_ink(ext, accent, choice):
    theme = dict(accent=accent, background="F7F5EF", foreground="1E2A24")
    panel = {"part": "rect", "box": [0, 0, 100, 32], "fill": "accent"}
    op = OP | {"frames": [panel, TITLE, BODY | {"fill": "accent"}]}
    _, title, body = validate_frames(op, ext, theme)
    assert title["color"] == body["color"] == choice
    op["frames"][1] = TITLE | {"color": "foreground"}
    assert validate_frames(op, ext, theme)[1]["color"] == "foreground"
