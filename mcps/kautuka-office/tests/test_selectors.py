"""Targeted edits use content selectors only when exactly one element matches."""

from io import BytesIO

import pytest
from docx import Document
from jsonschema import validate as schema_validate

from kautuka_office import pdf, slides, word
from kautuka_office.operations import operation_schema, validate
from kautuka_office.themes import DEFAULT


def revise(engine, ext, source, ops):
    for op in ops:
        schema_validate(op, operation_schema(ext))
    validate(ext, ops)
    return engine.render(source, ops, DEFAULT)


def test_word_anchors_and_fields_survive_an_insert():
    source = word.render(None, [dict(op="heading", text="Findings"), dict(op="paragraph", text="The sample"),
                                dict(op="paragraph", text="End")], DEFAULT)
    result = revise(word, "docx", source, [
        dict(op="table", after_heading="Findings", rows=[["Header"], ["Data"]]),
        dict(op="paragraph", text="Introduction", after=0),
        dict(op="register_source", tag="Report", author="Lab", title="Results", year="2026"),
        dict(op="citation", paragraph_text="The sample", tag="Report", text="(Lab)"),
        dict(op="bibliography"),
    ])
    doc = Document(BytesIO(result))
    assert doc.tables[0]._tbl.getnext() is doc.paragraphs[2]._p
    assert doc.paragraphs[2].text == "The sample (Lab)"
    assert word.inspect(result)["fields"] == ["CITATION", "BIBLIOGRAPHY"]
    with pytest.raises(ValueError, match="Multiple matching"):
        revise(word, "docx", source, [dict(op="remove_paragraph", paragraph_text="n")])
    with pytest.raises(ValueError, match="No matching"):
        revise(word, "docx", source, [dict(op="paragraph", after_heading="Unknown", text="test")])


@pytest.mark.parametrize("engine,ext,kind,target", [(slides, "pptx", "slide", "slide_text"),
                                                   (pdf, "pdf", "page", "page_text")])
def test_select_unique_page_or_slide(engine, ext, kind, target):
    source = engine.render(None, [dict(op=kind, title=t) for t in ("North Pier", "South Pier")], DEFAULT)
    op = dict(op="replace_text", old="South Pier", new="East Pier")
    result = revise(engine, ext, source, [{**op, target: "South"}])
    assert "East Pier" in str(engine.inspect(result))
    assert "North Pier" in str(engine.inspect(result))
    with pytest.raises(ValueError, match="Multiple matching"):
        revise(engine, ext, source, [{**op, target: "Pier"}])
    with pytest.raises(ValueError, match="Choose either"):
        validate(ext, [{**op, target: "South", kind: 1}])
