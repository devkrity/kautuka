"""Generated slide themes, including optional independent PowerPoint checks on Windows."""

import os
import subprocess
import sys
from io import BytesIO
from pathlib import Path
from zipfile import ZipFile

import pytest
from PIL import Image
from pptx import Presentation
from pptx.enum.text import MSO_ANCHOR

from kautuka_office import slides
from kautuka_office.server import execute
from kautuka_office.themes import DEFAULT, previous_theme

BEFORE = DEFAULT | {"foreground": "18314A", "accent": "18314A"}
AFTER = {"foreground": "422550", "accent": "B94622", "background": "FFF8ED", "font": "Georgia"}
RESTYLE = [{"op": "restyle"}]


def versions(root):
    folder = root / "attachments"
    folder.mkdir()
    Image.new("RGB", (160, 96), "#127C74").save(folder / "Sample.png")
    operations = [
        dict(op="slide", layout="cover", title="Field notes", body="Spring survey", notes="Welcome."),
        dict(op="slide", title="Visits", body=["Recorded on site", "Two locations"],
             categories=["Hill", "Park"], series=[dict(name="Visits", values=[6, 10])],
             notes="Confirm the dates."),
        dict(op="slide", title="Colour sample", body="Keep the image", asset="Sample.png", frames=[
            dict(part="rect", box=[0, 0, 45, 100], fill="foreground"),
            dict(part="ellipse", box=[5, 10, 7, 12], fill="accent"),
            dict(part="title", box=[5, 30, 36, 22], color="background", size=30),
            dict(part="body", box=[5, 68, 35, 14], color="background", fill="accent", size=16),
            dict(part="image", box=[50, 10, 45, 80]),
        ]),
    ]

    def write(args):
        result = execute("write_pptx", args, root, {}, False)
        file, = result.structured_content["documents"]
        return root / file["name"]

    original = write(dict(filename="Field.pptx", theme=BEFORE, operations=operations))
    content = original.read_bytes()
    revision = write(dict(filename="Edited.pptx", source=original.name, operations=[
        dict(op="replace_text", slide=0, old="Spring", new="Summer"),
        dict(op="update_chart", slide=1, categories=["Hill", "Park"], series=[dict(name="Visits", values=[6, 12])]),
        dict(op="notes", slide=1, text="Verify the dates."),
    ]))
    assert original.read_bytes() == content
    before = revision.read_bytes()
    styled = write(dict(filename="Styled.pptx", theme=AFTER, source=revision.name, operations=RESTYLE))
    assert revision.read_bytes() == before
    return revision, styled


def test_short_comparison_uses_native_value_labels_and_groups_short_brief():
    ops = [
        {"op":"slide", "layout":"chart", "title":"Responses", "categories":["Spring","Autumn"],
         "series":[{"name":"Survey responses", "values":[12, 18]}], "notes":"Discuss both counts."},
        {"op":"slide", "title":"Meet at the library", "body":["Bring the forms.", "Ask for Jo."]},
    ]
    source = slides.render(None, ops, BEFORE)
    deck = Presentation(BytesIO(source))
    title, plot = list(deck.slides[0].shapes)[1:]
    assert title.left + title.width <= plot.left
    assert plot.chart.plots[0].data_labels.show_value
    assert not plot.chart.plots[0].data_labels.show_series_name
    assert plot.chart._chartSpace.xpath("./c:chart/c:autoTitleDeleted")[0].get("val") == "1"
    assert deck.slides[0].notes_slide.notes_text_frame.text == "Discuss both counts."
    brief = deck.slides[1]
    assert brief.shapes[1].text == "Meet at the library"
    assert brief.shapes[2].text == "Bring the forms.\nAsk for Jo."
    assert brief.shapes[1].text_frame.vertical_anchor == MSO_ANCHOR.MIDDLE
    assert brief.shapes[1].left + brief.shapes[1].width <= brief.shapes[2].left
    edited = slides.render(source, [{"op":"update_chart", "slide":0, "categories":["Spring","Summer","Autumn"],
                                    "series":[{"name":"Survey responses", "values":[12, 21, 18]}]}], BEFORE)
    styled = Presentation(BytesIO(slides.render(edited, RESTYLE, AFTER)))
    final = styled.slides[0].shapes[2].chart
    assert list(final.series[0].values) == [12, 21, 18]
    assert final.plots[0].data_labels.font.name == AFTER["font"]
    assert str(final.plots[0].data_labels.font.color.rgb) == AFTER["foreground"]


def test_explicit_theme_keeps_native_content_and_separates_initially_identical_colours(tmp_path):
    before_file, after_file = versions(tmp_path)
    before, after = before_file.read_bytes(), after_file.read_bytes()
    assert previous_theme(before, "pptx") == BEFORE and previous_theme(after, "pptx") == AFTER
    assert slides.inspect(before) == slides.inspect(after)
    deck = Presentation(BytesIO(after))
    cover, chart_slide, custom = deck.slides
    assert str(cover.background.fill.fore_color.rgb) == AFTER["foreground"]
    assert str(cover.shapes[0].fill.fore_color.rgb) == AFTER["accent"]
    assert cover.shapes[2].text == "Summer survey"
    assert cover.shapes[1].text_frame.paragraphs[0].font.name == AFTER["font"]
    chart = chart_slide.shapes[-1].chart
    assert chart.font.name == AFTER["font"]
    assert str(chart.series[0].format.fill.fore_color.rgb) == AFTER["accent"]
    assert list(chart.series[0].values) == [6, 12]
    assert chart_slide.notes_slide.notes_text_frame.text == "Verify the dates."
    assert str(custom.shapes[0].fill.fore_color.rgb) == AFTER["foreground"]
    assert str(custom.shapes[3].fill.fore_color.rgb) == AFTER["accent"]
    assert str(custom.shapes[3].text_frame.paragraphs[0].font.color.rgb) == AFTER["background"]
    with ZipFile(before_file) as prior, ZipFile(after_file) as current:
        changed = {path for path in prior.namelist() if prior.read(path) != current.read(path)}
        assert set(current.namelist()) == set(prior.namelist())
        assert changed == {"docProps/core.xml", "ppt/charts/chart1.xml",
                           *(f"ppt/slides/slide{i}.xml" for i in (1, 2, 3))}
        # A second restyle back to the first theme must recover all native drawing bytes.
        with ZipFile(BytesIO(slides.render(after, RESTYLE, BEFORE))) as restored:
            for path in changed - {"docProps/core.xml"}:
                assert prior.read(path) == restored.read(path)


def test_restyle_with_notes_in_one_revision(tmp_path):
    from kautuka_office.server import execute

    original = slides.render(None, [{"op": "slide", "title": "Start"},
                                    {"op": "slide", "title": "End"}], BEFORE)
    path = tmp_path / "Talk.pptx"
    path.write_bytes(original)
    notes = [{"op": "notes", "slide": i, "text": f"Note {i}"} for i in range(2)]
    args = dict(filename=path.name, source=path.name, theme=AFTER, operations=RESTYLE + notes)
    result = execute("write_pptx", args, tmp_path, {}, False)
    assert path.read_bytes() == original
    assert [d["name"] for d in result.structured_content["documents"]] == ["Talk - Rev 2.pptx"]
    deck = Presentation(tmp_path / "Talk - Rev 2.pptx")
    for i, slide in enumerate(deck.slides):
        assert slide.notes_slide.notes_text_frame.text == f"Note {i}"
        assert str(slide.background.fill.fore_color.rgb) == AFTER["background"]
    with pytest.raises(ValueError, match="separate"):
        slides.render(original, RESTYLE * 2, AFTER)
    with pytest.raises(ValueError, match="Unknown slide"):
        execute("write_pptx", args | {"operations": RESTYLE + [dict(op="notes", slide=5, text="No")]},
                tmp_path, {}, False)
    assert len(list(tmp_path.glob("*.pptx"))) == 2


def test_restyle_refuses_unknown_or_mixed_material_and_changed_drawings():
    created = slides.render(None, [dict(op="slide", title="Source")], BEFORE)
    with pytest.raises(ValueError, match="separate"):
        slides.render(created, RESTYLE + [dict(op="remove_slide", slide=0)], AFTER)
    for modified in (True, False):
        deck = Presentation(BytesIO(created))
        if modified:
            deck.slides[0].shapes[1].left += 100
        else:
            deck.slides.add_slide(deck.slide_layouts[6])
        stream = BytesIO()
        deck.save(stream)
        with pytest.raises(ValueError, match="no matching style record"):
            slides.render(stream.getvalue(), RESTYLE, AFTER)


def _native_geometry(doc, palette, tmp_path, source):
    assert doc.Slides.Count == 3
    assert doc.Slides(1).Shapes(2).TextFrame.TextRange.Font.Name == palette["font"]
    assert doc.Slides(2).Shapes(4).HasChart
    assert doc.Slides(2).NotesPage.Shapes.Placeholders(2).TextFrame.TextRange.Text == "Verify the dates."
    assert doc.Slides(3).Shapes(5).Type == 13
    shapes = []
    for i, slide in enumerate(doc.Slides, 1):
        slide.Export(str(tmp_path / f"{source.stem}-{i}.png"), "PNG", 960, 540)
        for shape in slide.Shapes:
            shapes.append((shape.Type, shape.Left, shape.Top, shape.Width, shape.Height))
            if shape.HasTextFrame and shape.TextFrame.HasText:
                text = shape.TextFrame2.TextRange
                assert text.BoundWidth <= shape.Width + 2
                assert text.BoundHeight <= shape.Height + 2
    return shapes


@pytest.mark.skipif(os.getenv("KAUTUKA_TEST_POWERPOINT") != "1", reason="Opt in with desktop PowerPoint and pywin32")
def test_native_powerpoint_theme_and_bounds(tmp_path):
    # Use a separate COM apartment. Releasing the last PowerPoint proxy raises a
    # handled RPC_E_DISCONNECTED notification inside the Windows COM runtime.
    result = subprocess.run([sys.executable, __file__, str(tmp_path)], timeout=180, check=False)
    if result.returncode == 77:
        pytest.skip("A PowerPoint session is already active")
    result.check_returncode()


def _verify_native(tmp_path):
    import pythoncom
    from win32com.client import DispatchEx, GetActiveObject

    pair = versions(tmp_path)
    try:
        GetActiveObject("PowerPoint.Application")
    except pythoncom.com_error as exc:
        if exc.hresult != -2147221021:
            raise
    else:
        raise SystemExit(77)
    app = DispatchEx("PowerPoint.Application")
    try:
        app.AutomationSecurity = 3
        geometry = []
        for source, palette in zip(pair, (BEFORE, AFTER), strict=True):
            doc = app.Presentations.Open(str(source.resolve()), ReadOnly=True, WithWindow=False)
            try:
                geometry.append(_native_geometry(doc, palette, tmp_path, source))
            finally:
                doc.Close()
                del doc
        assert geometry[0] == geometry[1]
        print("PowerPoint", app.Version, "native theme and geometry", tmp_path)
    finally:
        if app.Presentations.Count == 0:
            app.Quit()


if __name__ == "__main__":
    _verify_native(Path(sys.argv[1]))

def test_preset_sizes_titles_to_keep_long_words_whole_and_selects_full_width():
    theme = DEFAULT | {"font": "Georgia"}
    titles = ["River Cleanup Introduction", "InterdisciplinaryCoordination", "WWWWWWWWWWWWWWW"]
    def brief(title):
        return {"op": "slide", "title": title, "body": "Join the cleanup.", "notes": "Bring water."}
    deck = Presentation(BytesIO(slides.render(None, [brief(t) for t in titles], theme)))
    for i, (slide, title) in enumerate(zip(deck.slides, titles, strict=True)):
        box = next(s for s in slide.shapes if s.has_text_frame and s.text == title)
        assert box.width > deck.slide_width * (.35 if i == 0 else .8)
        assert 14 <= box.text_frame.paragraphs[0].font.size.pt <= 42
        assert slide.notes_slide.notes_text_frame.text == "Bring water."
    with pytest.raises(ValueError, match="too wide"):
        slides.render(None, [brief("W" * 100)], theme)


@pytest.mark.parametrize(("title", "metric", "legend"), [
    ("Progress Report", "Bags Collected", True),
    ("Bags collected in May and June", "Bags Collected", False),
    ("Las Vegas", "gas", True),
])
def test_native_single_series_chart_identifies_metric(title, metric, legend):
    op = {"op": "slide", "title": title, "categories": ["May", "June"],
          "series": [{"name": metric, "values": [22, 35]}], "notes": "Check figures."}
    result = slides.render(None, [op], DEFAULT)
    slide = Presentation(BytesIO(result)).slides[0]
    chart = next(s.chart for s in slide.shapes if s.has_chart)
    assert chart.has_legend is legend
    if legend:
        assert chart.plots[0].vary_by_categories is False
        assert chart.legend.include_in_layout is False
    assert chart.series[0].name == metric and tuple(chart.series[0].values) == (22, 35)
    assert slide.notes_slide.notes_text_frame.text == "Check figures."
