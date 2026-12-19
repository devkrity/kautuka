"""Native Word fields with safe identifiers and readable cached results."""
import re
from uuid import uuid4

from docx.opc.constants import RELATIONSHIP_TYPE as RT
from docx.opc.part import Part
from docx.oxml import OxmlElement
from docx.oxml.ns import qn
from lxml import etree as ET

B = "{http://schemas.openxmlformats.org/officeDocument/2006/bibliography}"
DS = "{http://schemas.openxmlformats.org/officeDocument/2006/customXml}"
XML = "{http://www.w3.org/XML/1998/namespace}space"


def _tag(value):
    if not isinstance(value, str) or not re.fullmatch("[a-zA-Z][a-zA-Z0-9_]{0,39}", value):
        raise ValueError("Use a tag starting with a letter, then letters, digits or underscores (40 characters maximum).")
    return value


def _marker(p, kind):
    field = OxmlElement("w:fldChar")
    field.set(qn("w:fldCharType"), kind)
    if kind == "begin":
        field.set(qn("w:dirty"), "true")
    p.add_run()._r.append(field)


def _start(p, code):
    _marker(p, "begin")
    instruction = OxmlElement("w:instrText")
    instruction.set(XML, "preserve")
    instruction.text = f" {code} "
    p.add_run()._r.append(instruction)
    _marker(p, "separate")


def _link(p, tag, label):
    link = OxmlElement("w:hyperlink")
    link.set(qn("w:anchor"), tag)
    run = p.add_run(label)
    run.underline = True
    link.append(run._r)
    p._p.append(link)


def _sources(doc, create=False):
    for rel in doc.part.rels.values():
        if rel.reltype == RT.CUSTOM_XML and not rel.is_external:
            part = rel.target_part
            tree = ET.fromstring(part.blob, ET.XMLParser(resolve_entities=False, no_network=True))
            if tree.tag == B + "Sources":
                return part, tree
    if not create:
        return None, ()
    package = doc.part.package
    part = Part(package.next_partname("/customXml/item%d.xml"), "application/xml", package=package)
    props = ET.Element(DS + "datastoreItem", nsmap={"ds": DS[1:-1]})
    props.set(DS + "itemID", "{" + str(uuid4()).upper() + "}")
    ET.SubElement(ET.SubElement(props, DS + "schemaRefs"), DS + "schemaRef").set(DS + "uri", B[1:-1])
    metadata = Part(package.next_partname("/customXml/itemProps%d.xml"),
                    "application/vnd.openxmlformats-officedocument.customXmlProperties+xml",
                    ET.tostring(props), package)
    part.relate_to(metadata, RT.CUSTOM_XML_PROPS)
    doc.part.relate_to(part, RT.CUSTOM_XML)
    return part, ET.Element(B + "Sources", nsmap={"b": B[1:-1]})


def describe(doc):
    return {
        "bookmarks": [b.get(qn("w:name")) for b in doc.element.iter(qn("w:bookmarkStart"))][:150],
        "citation_tags": [s.findtext(B + "Tag") for s in _sources(doc)[1] if s.tag == B + "Source"][:150],
        "fields": [i.text.strip().split()[0] for i in doc.element.iter(qn("w:instrText"))
                   if i.text and i.text.strip()][:150],
    }


def _bookmark(doc, p, tag):
    marks = list(doc.element.iter(qn("w:bookmarkStart")))
    if any(b.get(qn("w:name"), "").lower() == tag.lower() for b in marks):
        raise ValueError(f"Bookmark already exists: {tag}")
    number = str(1 + max((int(b.get(qn("w:id"))) for b in marks), default=-1))
    start, end = OxmlElement("w:bookmarkStart"), OxmlElement("w:bookmarkEnd")
    start.set(qn("w:name"), tag)
    start.set(qn("w:id"), number)
    end.set(qn("w:id"), number)
    p._p.insert(int(p._p.pPr is not None), start)
    p._p.append(end)


def source(doc, op):
    tag = _tag(op["tag"])
    part, data = _sources(doc, True)
    if any(s.findtext(B + "Tag", "").lower() == tag.lower() for s in data):
        raise ValueError(f"Source already exists: {tag}")
    item = ET.SubElement(data, B + "Source")
    for key, value in (("Tag", tag), ("SourceType", "Misc"), ("Guid", "{" + str(uuid4()).upper() + "}"),
                       ("Title", op["title"]), ("Year", op["year"])):
        ET.SubElement(item, B + key).text = value
    author = ET.SubElement(ET.SubElement(item, B + "Author"), B + "Author")
    ET.SubElement(author, B + "Corporate").text = op["author"]
    # python-docx models custom XML as a generic Part with a read-only blob property.
    part._blob = ET.tostring(data, encoding="UTF-8", xml_declaration=True, standalone=True)


def inline(doc, op):
    index, tag = op["index"], _tag(op["tag"])
    if not 0 <= index < len(doc.paragraphs):
        raise ValueError(f"Unknown paragraph index {index}. Document has {len(doc.paragraphs)} paragraphs. Use a zero-based index or unique paragraph_text.")
    p = doc.paragraphs[index]
    if op["op"] == "bookmark":
        _bookmark(doc, p, tag)
        return
    if op["op"] == "citation":
        if not any(item.findtext(B + "Tag") == tag for item in _sources(doc)[1]):
            raise ValueError(f"Unknown source: {tag}")
        p.add_run(" ")
        _start(p, "CITATION " + tag)
        p.add_run(op["text"])
    else:
        if not any(b.get(qn("w:name")) == tag for b in doc.element.iter(qn("w:bookmarkStart"))):
            raise ValueError(f"Unknown bookmark: {tag}")
        p.add_run(" ")
        _start(p, "REF " + tag + r" \h")
        _link(p, tag, op["text"])
    _marker(p, "end")


def finish(doc, p, kind):
    if kind == "table_of_contents":
        headings = [h for h in doc.paragraphs if h.style and h.style.name in ("Heading 1", "Heading 2", "Heading 3") and h.text.strip()]
        if not headings:
            raise ValueError("A table of contents needs at least one Heading 1, 2 or 3 paragraph.")
        _start(p, r'TOC \o "1-3" \h \z \u')
        for i, heading in enumerate(headings):
            tag = "Toc" + uuid4().hex
            _bookmark(doc, heading, tag)
            if i:
                p.add_run().add_break()
            _link(p, tag, heading.text)
    else:
        sources = [s for s in _sources(doc)[1] if s.tag == B + "Source"]
        if not sources:
            raise ValueError("A bibliography requires registered Word sources.")
        _start(p, "BIBLIOGRAPHY")
        for i, item in enumerate(sources):
            if i:
                p.add_run().add_break()
            author = item.findtext(".//" + B + "Corporate") or item.findtext(".//" + B + "Last", "")
            p.add_run(f"{author} ({item.findtext(B + 'Year', '')}). {item.findtext(B + 'Title', '')}")
    _marker(p, "end")
