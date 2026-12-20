from base64 import b64decode
from io import BytesIO

import pytest
from docx import Document
from openpyxl import load_workbook
from PIL import Image
from pptx import Presentation
from pypdf import PdfReader

from kautuka_office import server
from kautuka_office.themes import DEFAULT

STYLE = {"font": "Courier New", "color": "#CC3366", "fill": "#EEFFDD", "italic": True, "size": 18}


def write(tmp_path, ext, ops, **kwargs):
    result = server.execute("write_"+ext, dict(filename="Result."+ext, operations=ops, **kwargs), tmp_path, {}, False)
    assert result.structured_content["feedback"]["action"] == ("revise" if kwargs else "create")
    assert len(result.content) == 2, result.content[0].text
    raw = b64decode(result.content[1].data)
    assert len(raw) <= 120*1024
    assert max(Image.open(BytesIO(raw)).size) <= 960
    Image.open(BytesIO(raw)).verify()
    return BytesIO((tmp_path / result.structured_content["documents"][0]["name"]).read_bytes())


def test_word_styles_and_revision(tmp_path):
    data = write(tmp_path, "docx", [{"op":"paragraph","text":"Alpha"}, {"op":"paragraph","text":"Beta"},
        {"op":"table","rows":[["Home","Away"],["Y","N"]]}])
    (tmp_path/"attachments").mkdir()
    (tmp_path/"attachments"/"A.docx").write_bytes(data.getvalue())
    revised = write(tmp_path,"docx",[
        {"op":"format_paragraph","paragraph_text":"Alpha","run":0,"format":STYLE},
        {"op":"format_cell","table":0,"row":1,"column":0,"format":STYLE}], source="A.docx")
    doc = Document(revised)
    assert doc.paragraphs[0].runs[0].font.name == "Courier New"
    assert not doc.paragraphs[1].runs[0].italic
    assert str(doc.tables[0].cell(1,0).paragraphs[0].runs[0].font.color.rgb) == "CC3366"


def test_range(tmp_path):
    data = write(tmp_path,"xlsx",[{"op":"sheet","sheet":"Costs","headers":["Item","Fee"],
        "rows":[["Pen",2],["Ink",{"formula":"=B6+1"}]],"formats":{"Fee":"0.00"}},
        {"op":"format_range","sheet":"Costs","range":"B7","format":STYLE}])
    sheet = load_workbook(data).active
    assert sheet["B7"].value == "=B6+1"
    assert sheet["B7"].number_format == "0.00"
    assert sheet["B7"].font.italic and not sheet["B6"].font.italic
    assert sheet["B7"].fill.fgColor.rgb == "FFEEFFDD"
    (tmp_path/"attachments").mkdir()
    (tmp_path/"attachments"/"Test.xlsx").write_bytes(data.getvalue())
    result = server.execute("render_document", {"source":"Test.xlsx","sheet":"Costs","range":"A5:B7"}, tmp_path,{},False)
    assert result.content[1].type == "image"


@pytest.mark.parametrize("ext,op",[("pptx","slide"),("pdf","page")])
def test_frame_and_policy(tmp_path,ext,op):
    operation = {"op":op,"title":"Hello","frames":[{"part":"title","box":[10,10,70,30], **STYLE,"font":"Courier"}]}
    data = write(tmp_path,ext,[operation])
    if ext == "pptx":
        font = Presentation(data).slides[0].shapes[0].text_frame.paragraphs[0].font
        assert font.name == "Courier" and str(font.color.rgb) == "CC3366" and font.italic
    else:
        page = PdfReader(data).pages[0]
        assert "Hello" in page.extract_text()
        assert page["/Resources"]["/Font"]["/C0"]["/BaseFont"] == "/Courier-BoldOblique"
    with pytest.raises(ValueError, match="Administrator"):
        server.execute("write_"+ext,dict(filename="Test."+ext,operations=[operation]),tmp_path,DEFAULT,True)


def test_failure_keeps_download(tmp_path,monkeypatch):
    monkeypatch.setattr(server.preview,"WORKER",tmp_path/"missing.py")
    result = server.execute("write_pdf",dict(filename="File.pdf",operations=[{"op":"page","title":"Safe"}]),tmp_path,{},False)
    assert result.structured_content["feedback"]["previewError"]
    assert not result.is_error and len(result.content)==1
    assert (tmp_path / result.structured_content["documents"][0]["name"]).read_bytes().startswith(b"%PDF")


@pytest.mark.parametrize("ext", ["pptx", "xlsx"])
def test_series_colours(tmp_path, ext):
    from zipfile import ZipFile
    colors = ["#6D13E1", "#CE3517"]
    op = ({"op":"slide","layout":"chart","title":"Totals","categories":["A","B"],
           "series":[{"name":"North","values":[1,2]},{"name":"South","values":[3,4]}],"series_colors":colors}
          if ext == "pptx" else
          {"op":"sheet","sheet":"Totals","headers":["Place","North","South"],"rows":[["A",1,3],["B",2,4]],
           "chart":{"category":"Place","series":["North","South"],"series_colors":colors}})
    with ZipFile(write(tmp_path,ext,[op])) as archive:
        chart = archive.read(next(n for n in archive.namelist() if n.endswith("/charts/chart1.xml")))
        assert b"6D13E1" in chart and b"CE3517" in chart
    with pytest.raises(ValueError, match="Administrator"):
        server.execute("write_"+ext,dict(filename="X."+ext,operations=[op]),tmp_path,DEFAULT,True)


@pytest.mark.parametrize("ext,kind,selector", [("pptx", "slide", "slide_text"), ("pdf", "page", "page_text")])
def test_revision_focuses_on_selected_page(tmp_path, ext, kind, selector):
    original = write(tmp_path, ext, [{"op":kind, "title":"Test "+str(n)} for n in range(8)])
    (tmp_path/"attachments").mkdir()
    (tmp_path/"attachments"/("Original."+ext)).write_bytes(original.getvalue())
    result = server.execute("write_"+ext, dict(source="Original."+ext,filename="New."+ext,
        operations=[{"op":"replace_text",selector:"Test 4","old":"Test 4","new":"Best 4"}]),tmp_path,{},False)
    assert result.structured_content["feedback"]["previewPages"] == [5]
