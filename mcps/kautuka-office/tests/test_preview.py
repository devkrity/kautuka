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
    assert result.structuredContent["feedback"]["action"] == ("revise" if kwargs else "create")
    assert len(result.content) == 2, result.content[0].text
    raw = b64decode(result.content[1].data)
    assert len(raw) <= 120*1024
    assert max(Image.open(BytesIO(raw)).size) <= 960
    Image.open(BytesIO(raw)).verify()
    return BytesIO(b64decode(result.structuredContent["files"][0]["base64"]))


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
    assert result.structuredContent["feedback"]["previewError"]
    assert not result.isError and len(result.content)==1
    assert b64decode(result.structuredContent["files"][0]["base64"]).startswith(b"%PDF")
