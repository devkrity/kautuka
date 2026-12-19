"""Test native fields after opening and saving a revision, including missing XML parts."""
from io import BytesIO
from zipfile import ZipFile

import pytest
from docx import Document
from docx.opc.constants import RELATIONSHIP_TYPE as RT
from docx.oxml.ns import qn
from lxml import etree as ET

from kautuka_office import word
from kautuka_office.themes import DEFAULT

SOURCE = {"op": "register_source", "tag": "Demo2025", "author": "Example & Co", "year": "2025", "title": "Fixture <A>"}


@pytest.mark.parametrize("has_store", [True, False])
def test_fields_round_trip(has_store):
    doc = Document()
    if not has_store:
        doc.part.drop_rel(next(key for key, rel in doc.part.rels.items() if rel.reltype == RT.CUSTOM_XML))
    doc.add_paragraph("Report", "Title")
    doc.add_heading("Findings", level=1)
    doc.add_paragraph("Untouched").runs[0].bold = True
    doc.add_paragraph("Evidence")
    stream = BytesIO()
    doc.save(stream)
    before = stream.getvalue()
    result = word.render(before, [
        SOURCE, {"op": "citation", "tag": "Demo2025", "index": 3, "text": "(Example, 2025)"},
        {"op": "bookmark", "tag": "Results", "index": 1},
        {"op": "cross_reference", "tag": "Results", "index": 3, "text": "Findings"},
        {"op": "table_of_contents", "after": 0, "title": "Contents"}, {"op": "bibliography"},
    ], DEFAULT)
    result = word.render(result, [{"op": "paragraph", "text": "End"}], DEFAULT)
    assert word.inspect(result)["citation_tags"] == ["Demo2025"]
    assert word.inspect(result)["fields"] == ["TOC", "CITATION", "REF", "BIBLIOGRAPHY"]
    assert not word.inspect(before)["fields"]
    revised = Document(BytesIO(result))
    assert revised.paragraphs[3].runs[0].bold and revised.paragraphs[3].text == "Untouched"
    assert revised.paragraphs[1].text == "Contents\nFindings"
    assert revised.paragraphs[-2].text == "Example & Co (2025). Fixture <A>"
    links = {x.get(qn("w:anchor")) for x in revised.element.iter(qn("w:hyperlink"))}
    assert links == set(word.inspect(result)["bookmarks"]) and len(links) == 2
    with ZipFile(BytesIO(result)) as z:
        assert z.testzip() is None
        root = ET.fromstring(z.read("word/document.xml"))
        assert [x.get(qn("w:fldCharType")) for x in root.iter(qn("w:fldChar"))] == ["begin", "separate", "end"] * 4
        assert b'TargetMode="External"' not in z.read('word/_rels/document.xml.rels')


@pytest.mark.parametrize("bad", [
    {"op": "citation", "tag": "Unknown", "index": 0, "text": "test"},
    {"op": "cross_reference", "tag": "Unknown", "index": 0, "text": "test"},
    {"op": "bookmark", "tag": 'name "bad"', "index": 0},
    {"op": "bookmark", "tag": "mark", "index": 42},
    {"op": "bibliography"}, {"op": "table_of_contents"},
])
def test_invalid_fields_fail_without_a_download(bad):
    with pytest.raises(ValueError):
        word.render(None, [{"op": "paragraph", "text": "Body"}, bad], DEFAULT)
