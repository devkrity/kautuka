from io import BytesIO

import pytest
from PIL import Image
from pypdf import PdfReader, PdfWriter

from kautuka_office import pdf

FIRST = {"accent": "00796B", "foreground": "193447", "background": "FFFFFF", "font": "Helvetica"}
SECOND = {"accent": "EE9331", "foreground": "352150", "background": "FFF4E0", "font": "Georgia"}
RESTYLE = [{"op": "restyle"}]


def test_palette_and_font_change_preserve_edited_text_picture_and_page_geometry():
    photo = BytesIO()
    Image.new("RGB", (8, 4), "#368088").save(photo, "PNG")
    source = pdf.render(None, [{"op": "page", "title": "Overview", "body": "A quiet walk.",
                                "asset": photo.getvalue()}], FIRST)
    edited = pdf.render(source, [{"op": "replace_text", "page": 1, "old": "quiet", "new": "short"}], FIRST)
    revision = pdf.render(edited, RESTYLE, SECOND)
    old = PdfReader(BytesIO(edited)).pages[0]
    new = PdfReader(BytesIO(revision)).pages[0]
    assert old.extract_text() == new.extract_text()
    assert "short" in new.extract_text()
    assert old.images[0].data == new.images[0].data
    assert old.mediabox == new.mediabox
    assert new["/Resources"]["/Font"]["/F1"]["/BaseFont"] == "/Times-Roman"
    assert old["/Resources"]["/Font"]["/F1"]["/BaseFont"] == "/Helvetica"
    again = pdf.render(revision, RESTYLE, FIRST)
    assert PdfReader(BytesIO(again)).pages[0].extract_text() == old.extract_text()


def test_imported_pages_refuse_global_restyle_even_in_marked_document():
    foreign = PdfWriter()
    foreign.add_blank_page(300, 300)
    buffer = BytesIO()
    foreign.write(buffer)
    mixed = pdf.render(None, [{"op": "page", "title": "First"}, {"op": "merge", "asset": buffer.getvalue()}], FIRST)
    with pytest.raises(ValueError, match="imported"):
        pdf.render(mixed, RESTYLE, SECOND)


def test_wider_font_refuses_overflow():
    source = pdf.render(None, [{"op": "page", "title": "iiiiiiiiiiiiiiiiiiiiiiiiii",
                                "frames": [{"part": "title", "box": [8, 10, 30, 20], "size": 20}]}], FIRST)
    with pytest.raises(ValueError, match="overflow"):
        pdf.render(source, RESTYLE, SECOND | {"font": "Courier"})

def test_insert_authored_page_preserves_order_content_and_position_bounds():
    import pytest
    from hashlib import sha256
    from io import BytesIO
    from pypdf import PdfReader
    from kautuka_office import pdf, themes

    def page(title, **fields):
        return {"op": "page", "title": title, **fields}
    original = pdf.render(None, [page("First", page=1), page("Last")], themes.DEFAULT)
    digest = sha256(original).digest()
    revision = pdf.render(original, [page("Middle", page=2), page("Tail", page=4)], themes.DEFAULT)
    before = PdfReader(BytesIO(original)).pages
    after = PdfReader(BytesIO(revision)).pages
    assert [p.extract_text() for p in after] == ["First", "Middle", "Last", "Tail"]
    assert before[0].get_contents().get_data() == after[0].get_contents().get_data()
    assert before[1].get_contents().get_data() == after[2].get_contents().get_data()
    assert sha256(original).digest() == digest
    for bad in (0, 4, -1, True, 1.5, "2"):
        with pytest.raises(ValueError, match="insertion position"):
            pdf.render(original, [page("Outside", page=bad)], themes.DEFAULT)


def test_short_list_defaults_to_brief_and_reports_overflow_location():
    pages = [{"op": "page", "title": "Fair"},
             {"op": "page", "title": "Packing list", "body": [f"Item {i}" for i in range(10)]}]
    result = PdfReader(BytesIO(pdf.render(None, pages, FIRST)))
    assert len(result.pages) == 2
    assert "Item 9" in result.pages[1].extract_text()
    pages[1]["layout"] = "poster"
    with pytest.raises(ValueError, match=r"operations\[1\] .PDF page 2.*height"):
        pdf.render(None, pages, FIRST)
