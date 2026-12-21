"""Word literal replacement across defined native story parts."""

from io import BytesIO
from zipfile import ZipFile

import pytest
from docx import Document
from docx.enum.section import WD_SECTION_START
from docx.oxml import OxmlElement
from docx.oxml.ns import qn
from docx.shared import Inches

from kautuka_office import word
from kautuka_office.server import execute
from kautuka_office.themes import DEFAULT


def _save(doc):
    stream = BytesIO()
    doc.save(stream)
    return stream.getvalue()


def _replace(data, old="North Pier", new="East Pier", op="replace_all"):
    return word.render(data, [dict(op=op, old=old, new=new)], DEFAULT)


def _part_names(data):
    with ZipFile(BytesIO(data)) as package:
        return {name for name in package.namelist() if name.startswith(("word/header", "word/footer"))}


def test_defined_stories_keep_links_styles_and_repeated_matches(tmp_path):
    doc = Document()
    first = doc.sections[0]
    first.header.paragraphs[0].add_run("North Pier").bold = True
    first.footer.paragraphs[0].add_run("North Pier / North Pier").italic = True
    first.first_page_header.paragraphs[0].text = "First North Pier"
    first.even_page_footer.add_table(1, 1, Inches(3)).cell(0, 0).text = "Even North Pier"
    p = doc.add_paragraph()
    p.add_run("Meet at North").bold = True
    p.add_run(" Pier / North Pier!").italic = True
    grid = doc.add_table(rows=2, cols=2)
    grid.cell(0, 0).merge(grid.cell(1, 1)).text = "North Pier"
    doc.add_section(WD_SECTION_START.CONTINUOUS)
    last = doc.add_section(WD_SECTION_START.NEW_PAGE)
    last.footer.is_linked_to_previous = False
    last.footer.paragraphs[0].text = "Also North Pier"
    data = _save(doc)
    preview = word.inspect(data)
    assert preview["headers"] == [
        {"section": 0, "type": "default", "text": "North Pier"},
        {"section": 0, "type": "first", "text": "First North Pier"},
    ]
    assert [item["section"] for item in preview["footers"]] == [0, 0, 2]
    assert "Even North Pier" in preview["footers"][1]["text"]
    folder = tmp_path / "attachments"
    folder.mkdir()
    source = folder / "Original.docx"
    source.write_bytes(data)
    result = execute("write_docx", dict(filename="Revision.docx", source=source.name, operations=[
        dict(op="replace_all", old="North Pier", new="East Pier")
    ]), tmp_path, {}, False)
    fresh = (tmp_path / result.structured_content["documents"][0]["name"]).read_bytes()
    revised = Document(BytesIO(fresh))
    runs = revised.paragraphs[0].runs
    assert runs[0].bold and runs[0].text == "Meet at East"
    assert runs[1].italic and runs[1].text == " Pier / East Pier!"
    assert revised.tables[0].cell(1, 1).text == "East Pier"
    assert revised.sections[0].header.paragraphs[0].runs[0].bold
    assert revised.sections[1].header.is_linked_to_previous
    assert revised.sections[1].footer.is_linked_to_previous
    assert revised.sections[1].footer.paragraphs[0].text == "East Pier / East Pier"
    assert revised.sections[1].footer.paragraphs[0].runs[0].italic
    assert revised.sections[2].footer.paragraphs[0].text == "Also East Pier"
    assert "North Pier" not in str(word.inspect(fresh))
    assert _part_names(data) == _part_names(fresh)
    assert source.read_bytes() == data
    with ZipFile(BytesIO(data)) as original, ZipFile(BytesIO(fresh)) as updated:
        for name in ("word/styles.xml", "word/_rels/document.xml.rels"):
            assert original.read(name) == updated.read(name)


def test_no_margins_created_and_repeated_source_is_not_reprocessed():
    doc = Document()
    p = doc.add_paragraph("X X")
    p.add_run("X").bold = True
    p.add_run("X")
    table = doc.add_table(rows=2, cols=2)
    table.cell(0, 0).merge(table.cell(1, 1)).text = "X"
    data = _save(doc)
    assert word.inspect(data)["footers"] == []
    assert word.inspect(data)["headers"] == []
    fresh = _replace(data, "X", "XX")
    result = Document(BytesIO(fresh))
    assert result.paragraphs[0].text == "XX XXXXXX"
    assert result.tables[0].cell(1, 1).text == "XX"
    assert not _part_names(fresh)


def test_literal_change_alters_only_target_xml_and_preserves_spaces():
    doc = Document()
    doc.sections[0].footer.paragraphs[0].text = "Go to North Pier"
    doc.add_table(1, 1).cell(0, 0).text = "North Pier"
    data = _save(doc)
    with ZipFile(BytesIO(data)) as before, ZipFile(BytesIO(_replace(data))) as after:
        assert set(before.namelist()) == set(after.namelist())
        for name in before.namelist():
            assert before.read(name).replace(b"North Pier", b"East Pier") == after.read(name)
    padded = Document(BytesIO(_replace(data, new=" East Pier ")))
    node = padded.tables[0].cell(0, 0).paragraphs[0]._p.xpath("./w:r/w:t")[0]
    assert node.text == " East Pier "
    assert node.get(qn("xml:space")) == "preserve"


def test_unique_phrase_keeps_body_scope_and_guides_user_when_ambiguous():
    doc = Document()
    doc.sections[0].footer.paragraphs[0].text = "Footer North Pier"
    doc.add_table(1, 1).cell(0, 0).text = "North Pier"
    single = Document(BytesIO(_replace(_save(doc), op="replace_text")))
    assert single.tables[0].cell(0, 0).text == "East Pier"
    assert single.sections[0].footer.paragraphs[0].text == "Footer North Pier"
    doc.add_paragraph("North Pier")
    with pytest.raises(ValueError, match="2 body/table matches.*replace_all"):
        _replace(_save(doc), op="replace_text")
    with pytest.raises(ValueError, match="0 body/table matches.*replace_all"):
        _replace(_save(doc), old="Footer North Pier", op="replace_text")
    with pytest.raises(ValueError, match="no matching text"):
        _replace(_save(doc), old="Absent")


@pytest.mark.parametrize("complexity", ["field", "across_paragraphs", "link", "tab", "drawing"])
def test_complex_match_prevents_partial_replacement(complexity):
    doc = Document()
    doc.add_paragraph("North Pier")
    story = doc.sections[0].footer
    p = story.paragraphs[0]
    run = p.add_run("North Pier")
    if complexity == "field":
        field = OxmlElement("w:fldSimple")
        field.set(qn("w:instr"), "DATE")
        field.append(run._r)
        p._p.append(field)
    elif complexity == "across_paragraphs":
        before = p.insert_paragraph_before()
        for target, kind in [(before, "begin"), (story.add_paragraph(), "end")]:
            field = OxmlElement("w:fldChar")
            field.set(qn("w:fldCharType"), kind)
            target.add_run()._r.append(field)
    elif complexity == "link":
        link = OxmlElement("w:hyperlink")
        link.append(run._r)
        p._p.append(link)
    elif complexity == "tab":
        run.add_tab()
    else:
        run._r.append(OxmlElement("w:drawing"))
    original = _save(doc)
    with pytest.raises(ValueError, match="complex"):
        word._replace(doc, "North Pier", "East Pier", everywhere=True)
    assert doc.paragraphs[0].text == "North Pier"
    with pytest.raises(ValueError, match="complex"):
        _replace(original)


def test_replace_within_line_preserves_break_and_run_format():
    doc = Document()
    paragraph = doc.add_paragraph("Pier 6\nTime: Mon")
    paragraph.add_run("day").bold = True
    original = _save(doc)
    changed = Document(BytesIO(_replace(original, "Monday", "Friday", "replace_text")))
    assert changed.paragraphs[0].text == "Pier 6\nTime: Friday"
    assert changed.paragraphs[0].runs[-1].bold
    with pytest.raises(ValueError, match="0 body/table matches"):
        _replace(original, "6Time", "Other", "replace_text")
