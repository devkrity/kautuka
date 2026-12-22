from io import BytesIO
from zipfile import ZipFile

import pytest
from docx import Document
from docx.shared import Pt
from pptx import Presentation

from kautuka_office import operations, pdf, slides, word

THEME = dict(accent="00796B", foreground="193447", background="FFFFFF", font="Aptos")


def test_word_edits_cross_styled_runs_without_flattening_the_paragraph():
    document = Document()
    document.sections[0].header.paragraphs[0].text = "Committee copy"
    p = document.add_paragraph()
    p.add_run("Meet at North").bold = True
    p.add_run(" Pier at noon").italic = True
    original = BytesIO()
    document.save(original)
    revision = word.render(original.getvalue(), [
        dict(op="replace_text", old="North Pier", new="East Pier"),
        dict(op="heading", text="Volunteers", after=0),
        dict(op="table", rows=[["Person", "Role"], ["Jo", "Sign-in"]]),
        dict(op="append_row", table=0, values=["Kim", "First aid"]),
    ], THEME)
    result = Document(BytesIO(revision))
    assert result.paragraphs[0].text == "Meet at East Pier at noon"
    assert result.paragraphs[0].runs[0].bold and result.paragraphs[0].runs[1].italic
    assert result.tables[0].cell(2,1).text == "First aid"
    with ZipFile(original) as before, ZipFile(BytesIO(revision)) as after:
        for part in ["word/header1.xml", "word/styles.xml", "word/theme/theme1.xml"]:
            assert before.read(part) == after.read(part)


def test_word_tables_render_text_cells_without_serializing_objects():
    source = word.render(None, [
        dict(op="table", headers=[{"text": "Volunteer"}, "Role"],
             rows=[["{'text': 'literal'}", None], [1, False]]),
    ], THEME)
    before = Document(BytesIO(source)).tables[0]
    revision = word.render(source, [
        dict(op="append_row", table=0, values=[{"text": "Kim"}, {"text": "First Aid"}]),
    ], THEME)
    after = Document(BytesIO(revision)).tables[0]
    assert [[cell.text for cell in row.cells] for row in after.rows] == [
        ["Volunteer", "Role"], ["{'text': 'literal'}", ""], ["1", "False"], ["Kim", "First Aid"],
    ]
    assert after.style.name == before.style.name
    assert len(before.rows) == 3
    for invalid in ({"value": "Kim"}, {"text": ["Kim"]}, {"text": "Kim", "extra": 1}, ["Kim"]):
        with pytest.raises(ValueError, match="Each Word table cell"):
            word.render(source, [dict(op="append_row", table=0, values=[invalid, "First Aid"])], THEME)


def test_chart_update_requires_exact_id_unless_only_one_category_chart():
    from pptx.chart.data import CategoryChartData, XyChartData
    from pptx.enum.chart import XL_CHART_TYPE
    from pptx.util import Inches

    deck = Presentation()
    slide = deck.slides.add_slide(deck.slide_layouts[6])

    def snapshot():
        stream = BytesIO()
        deck.save(stream)
        return stream.getvalue()

    op = dict(op="update_chart", slide=0, categories=["West"], series=[dict(name="Miles", values=[8])])
    operations.validate("pptx", [op])
    xy = XyChartData()
    xy.add_series("Stops").add_data_point(2, 5)
    bounds = [Inches(n) for n in (1, 1, 2, 2)]
    slide.shapes.add_chart(XL_CHART_TYPE.XY_SCATTER, *bounds, xy)
    with pytest.raises(ValueError, match="no editable single-plot category chart"):
        slides.render(snapshot(), [op], THEME)
    data = CategoryChartData()
    data.categories = ["East"]
    data.add_series("Miles", [4])
    first = slide.shapes.add_chart(XL_CHART_TYPE.COLUMN_CLUSTERED, *bounds, data).shape_id
    result = Presentation(BytesIO(slides.render(snapshot(), [op], THEME)))
    assert list(result.slides[0].shapes[1].chart.series[0].values) == [8]
    for wrong in [first - 1, str(first), None, True]:
        with pytest.raises(ValueError, match=f"slide 0: {first}"):
            slides.render(snapshot(), [dict(op, shape=wrong)], THEME)
    second = slide.shapes.add_chart(XL_CHART_TYPE.LINE, *bounds, data).shape_id
    with pytest.raises(ValueError, match=f"slide 0: {first}, {second}"):
        slides.render(snapshot(), [op], THEME)
    result = Presentation(BytesIO(slides.render(snapshot(), [dict(op, shape=second)], THEME)))
    assert list(result.slides[0].shapes[1].chart.series[0].values) == [4]
    assert list(result.slides[0].shapes[2].chart.series[0].values) == [8]


def test_slides_preserve_notes_and_editable_chart_with_insertion():
    initial = slides.render(None, [
        dict(op="slide", title="River Club", body="Volunteers", layout="cover", notes="Welcome"),
        dict(op="slide", title="Collections", categories=["May", "June"],
             series=[dict(name="Bags", values=[22, 35])], notes="Thank the team"),
        dict(op="slide", title="Meet at North Pier"),
    ], THEME)
    shape = next(s for s in slides.inspect(initial)["slides"][1]["shapes"] if s["chart"])
    revision = slides.render(initial, [
        dict(op="update_chart", slide=1, shape=shape["id"], categories=["May","June","July"],
             series=[dict(name="Bags", values=[22,35,41])]),
        dict(op="slide", title="Sort glass and paper", notes="Keep the materials separate", insert_at=2),
    ], THEME)
    deck = Presentation(BytesIO(revision))
    chart = next(sh.chart for sh in deck.slides[1].shapes if sh.has_chart)
    assert [str(c.label) for c in chart.plots[0].categories] == ["May", "June", "July"]
    assert list(chart.series[0].values) == [22,35,41]
    assert deck.slides[1].notes_slide.notes_text_frame.text == "Thank the team"
    assert deck.slides[2].notes_slide.notes_text_frame.text == "Keep the materials separate"
    assert any(sh.has_text_frame and sh.text == "Meet at North Pier" for sh in deck.slides[3].shapes)


def test_pdf_text_order_merge_and_split():
    source = pdf.render(None, [dict(op="page", title=t) for t in ("North Pier","Kits","Packing")], THEME)
    revision = pdf.render(source, [
        dict(op="replace_text", page=1, old="North Pier", new="East Pier"),
        dict(op="pages", order=[3,1]),
        dict(op="merge", asset=pdf.render(None, [dict(op="page",title="Map")], THEME)),
        dict(op="split"),
    ], THEME)
    assert [pdf.inspect(b)["pages"][0]["text"].strip() for b in revision] == ["Packing","East Pier","Map"]
    assert pdf.inspect(source)["pages"][0]["text"] == "North Pier"


def test_pdf_missing_phrase_is_a_failure():
    source = pdf.render(None,[dict(op="page",title="Packing",body="Water and gloves")],THEME)
    with pytest.raises(ValueError, match="unique"):
        pdf.render(source,[dict(op="replace_text",page=1,old="Helmet",new="Hat")],THEME)


def test_word_continuous_columns_and_paragraph_design_survive_a_small_edit():
    from docx.enum.text import WD_ALIGN_PARAGRAPH
    from docx.oxml.ns import qn
    from kautuka_office.operations import validate

    operations = [
        {"op": "title", "text": "Field guide", "format": {"size": 39, "align": "center", "space_after": 16}},
        {"op": "section_break", "start": "continuous", "columns": 2},
        {"op": "paragraph", "text": "Follow the path.", "format": {"color": "accent", "bold": True}},
    ]
    validate("docx", operations)
    original = word.render(None, operations, THEME)
    updated = word.render(original, [{"op": "replace_text", "old": "the path", "new": "the stream"}], THEME)
    result = Document(BytesIO(updated))
    title = result.paragraphs[0]
    assert title.alignment == WD_ALIGN_PARAGRAPH.CENTER
    assert title.runs[0].font.size.pt == 39
    assert title.paragraph_format.space_after.pt == 16
    assert result.sections[1]._sectPr.find(qn("w:cols")).get(qn("w:num")) == "2"
    assert result.paragraphs[-1].runs[0].bold
    assert Document(BytesIO(original)).paragraphs[-1].text == "Follow the path."


def test_new_heading_matches_local_typography_on_edit():
    initial = word.render(None, [
        dict(op="heading", text="Overview", format={"size": 14, "color": "accent"}),
        dict(op="paragraph", text="First section"),
    ], THEME)
    revision = word.render(initial, [dict(op="heading", text="Next section")], THEME)
    d = Document(BytesIO(revision))
    assert d.paragraphs[-1].runs[0].font.size.pt == 14
    assert d.paragraphs[-1].runs[0].font.color.rgb == d.paragraphs[0].runs[0].font.color.rgb


def test_word_table_accepts_explicit_column_headers():
    block = {"op": "table", "headers": ["Name", "Responsibility"], "rows": [["Jo", "Sign-in"], ["Mel", "Equipment"]]}
    operations.validate("docx", [block])
    doc = Document(BytesIO(word.render(None, [block], THEME)))
    table, = doc.tables
    assert [[cell.text for cell in row.cells] for row in table.rows] == [block["headers"], *block["rows"]]
    assert table.rows[0]._tr.xpath("./w:trPr/w:tblHeader")
    with pytest.raises(ValueError, match="rectangular"):
        word.render(None, [block | {"headers": ["Only one header"]}], THEME)


def test_word_appended_row_inherits_column_typography_and_spacing():
    doc = Document()
    table = doc.add_table(rows=2, cols=2)
    table.cell(0, 0).text = "Activity"
    for i, size in enumerate((16, 11)):
        p = table.cell(1, i).paragraphs[0]
        p.paragraph_format.space_after = Pt(2)
        r = p.add_run("Value")
        r.font.size = Pt(size)
        r.font.name = "Georgia"
    src = BytesIO()
    doc.save(src)
    ops = [dict(op="append_row", table=0, values=["Jo", "Sign-in"]), dict(op="heading", title="Next section")]
    operations.validate("docx", ops)
    result = Document(BytesIO(word.render(src.getvalue(), ops, THEME)))
    for i, expected in enumerate((16, 11)):
        p = result.tables[0].rows[2].cells[i].paragraphs[0]
        assert (p.runs[0].font.name, p.runs[0].font.size.pt, p.paragraph_format.space_after.pt) == ("Georgia", expected, 2)
    assert result.paragraphs[-1].style.name == "Heading 1"
    with pytest.raises(ValueError, match="exactly one"):
        operations.validate("docx", [dict(op="heading", title="One", text="Two")])



@pytest.mark.parametrize("field", ["text", "title"])
def test_word_title_accepts_one_unambiguous_text_field(field):
    title = {"op": "title", field: "River Club"}
    operations.validate("docx", [title])
    result = Document(BytesIO(word.render(None, [title], THEME))).paragraphs[0]
    assert (result.style.name, result.text) == ("Title", "River Club")
    for invalid in ({"op": "title"}, {"op": "title", "title": "River Club", "text": "Different"}):
        with pytest.raises(ValueError, match="exactly one"):
            operations.validate("docx", [invalid])

def test_slide_edit_preserves_emphasis_across_runs_and_respects_line_breaks():
    from pptx.util import Inches

    deck = Presentation()
    slide = deck.slides.add_slide(deck.slide_layouts[6])
    paragraph = slide.shapes.add_textbox(Inches(1), Inches(1), Inches(7), Inches(2)).text_frame.paragraphs[0]
    lead = paragraph.add_run()
    lead.text = "Meet at North"
    lead.font.bold = True
    tail = paragraph.add_run()
    tail.text = " Pier at noon"
    tail.font.italic = True
    paragraph.add_line_break()
    paragraph.add_run().text = "On Saturday"
    slide.notes_slide.notes_text_frame.text = "Keep these notes intact."
    original = BytesIO()
    deck.save(original)
    def replace(old, new):
        return slides.render(original.getvalue(), [dict(op="replace_text", slide=0, old=old, new=new)], THEME)

    result = replace("North Pier", "East Pier")
    final = Presentation(BytesIO(result)).slides[0].shapes[0].text_frame.paragraphs[0]
    assert [(r.text, r.font.bold, r.font.italic) for r in final.runs] == [
        ("Meet at East", True, None), (" Pier at noon", None, True), ("On Saturday", None, None)]
    with ZipFile(original) as before, ZipFile(BytesIO(result)) as after:
        assert set(before.namelist()) == set(after.namelist())
        assert [n for n in before.namelist() if before.read(n) != after.read(n)] == ["ppt/slides/slide1.xml"]
    with pytest.raises(ValueError, match="unique phrase"):
        replace("noonOn", "noon on")


def test_pdf_restyle_headings_after_targeted_replacement():
    from pypdf import PdfReader

    data = pdf.render(None, [dict(op="page", title="Market", body=[dict(heading="Dates", text="Monday")])], THEME)
    edited = pdf.render(data, [dict(op="replace_text", page=1, old="Monday", new="Friday")], THEME)
    final = pdf.render(edited, [dict(op="restyle")], THEME | {"accent": "1E40AF"})
    page = PdfReader(BytesIO(final)).pages[0]
    colors = {}

    def record(operator, args, cm, tm):
        if operator == b"rg":
            colors["current"] = "".join(f"{round(float(x)*255):02X}" for x in args)
        if operator == b"Tj":
            colors[str(args[0])] = colors["current"]
        elif operator == b"TJ":
            colors["replacement"] = colors["current"]

    page.extract_text(visitor_operand_before=record)
    assert colors["Dates"] == "1E40AF"
    assert "Friday" in page.extract_text()
    assert colors["replacement"] == THEME["foreground"]


def test_pptx_uniform_background_keeps_cover_legible():
    data = slides.render(None, [dict(op="slide", layout="cover", title="Welcome"),
                                dict(op="slide", title="Details", body=["Short text"])], THEME)
    ops = [dict(op="restyle", uniform_background=True)]
    operations.validate("pptx", ops)
    final = slides.render(data, ops, THEME | {"background":"1E40AF", "foreground":"FFFFFF"})
    deck = Presentation(BytesIO(final))
    assert all(str(s.background.fill.fore_color.rgb) == "1E40AF" for s in deck.slides)
    assert str(deck.slides[1].shapes[0].fill.fore_color.rgb) == "1E40AF"
    for slide in deck.slides:
        assert str(slide.shapes[1].text_frame.paragraphs[0].font.color.rgb) == "FFFFFF"
