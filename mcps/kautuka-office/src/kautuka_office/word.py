"""Flow-based Word authoring and targeted changes to existing documents."""

from copy import deepcopy
from io import BytesIO

from .operations import unique_target

from docx import Document
from docx.enum.section import WD_SECTION_START
from docx.enum.text import WD_ALIGN_PARAGRAPH
from docx.oxml import OxmlElement
from docx.oxml.ns import qn
from docx.shared import Inches, Pt, RGBColor


from . import word_fields
from .text_runs import replace_in_text_nodes


def _cell_text(value):
    if value is None:
        return ""
    if isinstance(value, (str, int, float)):
        return str(value)
    if isinstance(value, dict) and value.keys() == {"text"} and isinstance(value["text"], str):
        return value["text"]
    raise ValueError("Each Word table cell needs text, a scalar value, or an object with a single text field")


def _defined_margins(doc):
    """Follow explicit section references only. Accessing a linked header's
    paragraphs through python-docx can create a part in an earlier section.
    """
    parts = doc.part.related_parts
    for index, section in enumerate(doc.sections):
        for ref in section._sectPr.xpath("./w:headerReference|./w:footerReference"):
            header = ref.tag == qn("w:headerReference")
            part = parts.get(ref.get(qn("r:id")))
            root = getattr(part, "element", None)
            if root is None or root.tag != qn("w:hdr" if header else "w:ftr"):
                raise ValueError("Cannot resolve a header or footer in this document")
            yield ("headers" if header else "footers"), index, ref.get(qn("w:type")), root


def inspect(source):
    doc = Document(BytesIO(source))
    margins = {"headers": [], "footers": []}
    for kind, section, variant, root in _defined_margins(doc):
        if len(margins[kind]) < 50:
            text = "\n".join(p.text for p in root.iter(qn("w:p")))
            margins[kind].append({"section": section, "type": variant, "text": text[:1500]})
    return {
        **margins,
        **word_fields.describe(doc),
        "paragraphs": [{"index": i, "style": p.style.name, "text": p.text[:1500]}
                       for i, p in enumerate(doc.paragraphs[:150])],
        "tables": [{"index": i, "rows": len(t.rows),
                    "preview": [[c.text[:250] for c in r.cells[:10]] for r in t.rows[:8]]}
                   for i, t in enumerate(doc.tables[:30])],
        "sections": len(doc.sections),
    }


def _theme(doc, theme):
    root = doc.element
    background = root.find(qn("w:background"))
    if background is None:
        background = OxmlElement("w:background")
        root.insert(0, background)
    background.set(qn("w:color"), theme["background"])
    for name, size, color in (("Normal", 11, "foreground"), ("Title", 34, "foreground"),
                              ("Subtitle", 15, "accent"), ("Heading 1", 21, "accent"),
                              ("Heading 2", 16, "foreground"), ("Heading 3", 13, "foreground")):
        style = doc.styles[name]
        properties = style.element.get_or_add_pPr()
        shading = properties.find(qn("w:shd"))
        if shading is None:
            shading = OxmlElement("w:shd")
            properties.append(shading)
        shading.set(qn("w:fill"), theme["background"])
        style.font.name = theme["font"]
        style.font.size = Pt(size)
        style.font.color.rgb = RGBColor.from_string(theme[color])
        # Remove theme references that take precedence over explicit typefaces.
        fonts = style.element.get_or_add_rPr().rFonts
        for attr in ("asciiTheme", "hAnsiTheme"):
            fonts.attrib.pop(qn("w:" + attr), None)
    title = doc.styles["Title"]
    title.font.bold = True
    title.paragraph_format.space_after = Pt(12)
    for border in title.element.xpath(".//w:pBdr/*"):
        for attr in ("themeColor", "themeTint", "themeShade"):
            border.attrib.pop(qn("w:" + attr), None)
        border.set(qn("w:color"), theme["accent"])
        border.set(qn("w:sz"), "18")
        border.set(qn("w:space"), "9")
    normal = doc.styles["Normal"].paragraph_format
    normal.space_after = Pt(7)
    normal.line_spacing = 1.15


def _plain_matches(root, old):
    # Walk physical XML paragraphs once, including nested tables. Word exposes
    # the same merged cell at several table coordinates.
    field_depth = 0
    for p in root.iter(qn("w:p"), qn("w:fldChar")):
        if p.tag == qn("w:fldChar"):
            boundary = p.get(qn("w:fldCharType"))
            if boundary == "begin":
                field_depth += 1
            elif boundary == "end":
                field_depth = max(0, field_depth - 1)
            continue
        text = "".join(t.text or "" for t in p.iter(qn("w:t")))
        if old not in text:
            if any(old in (t.text or "") for t in p.iter(qn("w:instrText"), qn("w:delText"))):
                raise ValueError("A match in a field or tracked deletion cannot be safely changed.")
            continue
        parent = p.getparent()
        while parent is not root and parent.tag in (qn("w:tc"), qn("w:tr"), qn("w:tbl")):
            parent = parent.getparent()
        if (field_depth or parent is not root
                or p.xpath("./*[not(self::w:pPr or self::w:r)]|./w:r/*[not(self::w:rPr or self::w:t or self::w:br)]")):
            raise ValueError("A matching paragraph contains a field, link, drawing or other complex content. "
                             "Choose plain text paragraphs only.")
        # A break separates editable lines, even inside a single styled run.
        # Never join words on opposite sides of a break to manufacture a match.
        lines = [[]]
        for node in p.xpath("./w:r/w:t | ./w:r/w:br"):
            if node.tag == qn("w:br"):
                lines.append([])
            else:
                lines[-1].append(node)
        for nodes in lines:
            line = "".join(node.text or "" for node in nodes)
            if old in line:
                yield nodes, line


def _replace(doc, old, new, *, everywhere=False):
    if not old:
        raise ValueError("Supply a nonempty phrase to replace")
    if any(c in old or c in new for c in "\t\n\r"):
        raise ValueError("Use plain text without line breaks or tabs for replacements")
    stories = [doc.element.body]
    if everywhere:
        stories.extend(dict.fromkeys(root for _, _, _, root in _defined_margins(doc)))
    matches = [hit for root in stories for hit in _plain_matches(root, old)]
    count = sum(text.count(old) for _, text in matches)
    if not everywhere and count != 1:
        raise ValueError(f"replace_text found {count} body/table matches and requires exactly one. "
                         "Inspect the file. Use replace_all once to change every occurrence including headers "
                         "and footers, or choose a unique body phrase. Do not append a duplicate.")
    if not count:
        raise ValueError("replace_all found no matching text. Inspect the original wording before retrying.")
    if count * len(new) > 15 * 1024 * 1024:
        raise ValueError("The replacement would insert too much text")
    for nodes, text in matches:
        replace_in_text_nodes(nodes, text, old, new, preserve_space=True)


from .themes import component_color


def _format_paragraph(paragraph, style, theme, run_index=None):
    if not isinstance(style, dict) or set(style) - {"size", "bold", "align", "color", "space_after", "font", "italic", "underline", "fill"}:
        raise ValueError("Paragraph formatting accepts size, bold, align, color and space_after")
    alignments = {"left": WD_ALIGN_PARAGRAPH.LEFT, "center": WD_ALIGN_PARAGRAPH.CENTER,
                  "right": WD_ALIGN_PARAGRAPH.RIGHT}
    if "align" in style:
        if style["align"] not in alignments:
            raise ValueError("Choose left, center or right alignment")
        paragraph.alignment = alignments[style["align"]]
    for key, low, high in (("size", 8, 72), ("space_after", 0, 72)):
        if key in style and (type(style[key]) is not int or not low <= style[key] <= high):
            raise ValueError(f"{key} requires a whole point value from {low} to {high}")
    if "bold" in style and type(style["bold"]) is not bool:
        raise ValueError("Use true or false for bold")
    if run_index is not None and style.keys() & {"align", "space_after"}:
        raise ValueError("Alignment and spacing apply to a whole paragraph.")
    if "space_after" in style:
        paragraph.paragraph_format.space_after = Pt(style["space_after"])
    runs = paragraph.runs
    if run_index is not None:
        if not 0 <= run_index < len(runs):
            raise ValueError("Unknown text run")
        runs = [runs[run_index]]
    if "fill" in style:
        props = paragraph._p.get_or_add_pPr() if run_index is None else runs[0]._r.get_or_add_rPr()
        shade = props.find(qn("w:shd"))
        if shade is None:
            shade = OxmlElement("w:shd")
            props.append(shade)
        shade.set(qn("w:fill"), component_color(theme, style["fill"]))
    for run in runs:
        if "font" in style:
            run.font.name = style["font"]
        for key in ("italic", "underline"):
            if key in style:
                setattr(run.font, key, style[key])
        if "size" in style:
            run.font.size = Pt(style["size"])
        if "bold" in style:
            run.bold = style["bold"]
        if "color" in style:
            run.font.color.rgb = RGBColor.from_string(component_color(theme, style["color"]))


def _inherit_paragraph_format(paragraph, reference):
    """Inherit local design overrides without copying numbering, bookmarks or text."""
    text_runs = [r for r in reference.runs if r.text.strip()]
    if not text_runs:
        return
    properties = reference._p.pPr
    target = paragraph._p.get_or_add_pPr()
    if properties is not None:
        for key in ("keepNext", "keepLines", "pBdr", "shd", "spacing", "ind", "jc"):
            value = properties.find(qn("w:" + key))
            if value is not None:
                target.append(deepcopy(value))
    # A decorated initial or a coloured word is not the paragraph's common style.
    run_properties = [r._r.rPr for r in text_runs]
    for key in ("rFonts", "b", "i", "caps", "smallCaps", "color", "spacing", "sz", "szCs", "u"):
        values = [pr.find(qn("w:" + key)) if pr is not None else None for pr in run_properties]
        first = values[0]
        if first is not None and all(v is not None and v.attrib == first.attrib for v in values):
            paragraph.runs[0]._r.get_or_add_rPr().append(deepcopy(first))


def render(source, operations, theme):
    doc = Document(BytesIO(source)) if source is not None else Document()
    if source is None:
        _theme(doc, theme)
        section = doc.sections[0]
        section.left_margin = section.right_margin = Inches(.95)
    styles = {"title": "Title", "subtitle": "Subtitle", "paragraph": "Normal", "bullet": "List Bullet"}
    pending_fields = []
    for op in operations:
        kind = op["op"]
        anchor = None
        if "after_heading" in op:
            heading = unique_target(((i, p.text) for i, p in enumerate(doc.paragraphs)
                                     if p.style.name.startswith("Heading ")),
                                    op["after_heading"], "heading", exact=True)
            op = dict(op, after=heading)
        if "paragraph_text" in op:
            target = unique_target(((i, p.text) for i, p in enumerate(doc.paragraphs)),
                                   op["paragraph_text"], "paragraph")
            op = dict(op, index=target)
        if "after" in op:
            idx = op["after"]
            if type(idx) is not int or not 0 <= idx < len(doc.paragraphs):
                raise ValueError("Unknown paragraph anchor")
            anchor = doc.paragraphs[idx]._p
        element = None
        if kind == "format_paragraph":
            if not 0 <= op["index"] < len(doc.paragraphs):
                raise ValueError("Unknown paragraph")
            _format_paragraph(doc.paragraphs[op["index"]], op["format"], theme, op.get("run"))
        elif kind == "format_cell":
            if op["table"] >= len(doc.tables):
                raise ValueError("Unknown table")
            table = doc.tables[op["table"]]
            if op["row"] >= len(table.rows) or op["column"] >= len(table.columns):
                raise ValueError("Unknown table cell")
            cell = table.cell(op["row"], op["column"])
            style = dict(op["format"])
            if "fill" in style:
                props = cell._tc.get_or_add_tcPr()
                for old in props.findall(qn("w:shd")):
                    props.remove(old)
                shade = OxmlElement("w:shd")
                shade.set(qn("w:fill"), component_color(theme, style.pop("fill")))
                props.append(shade)
                for para in cell.paragraphs:
                    for old in para._p.xpath("./w:pPr/w:shd"):
                        old.getparent().remove(old)
            for para in cell.paragraphs:
                _format_paragraph(para, style, theme)
        elif kind in styles or kind == "heading":
            style = styles.get(kind) or f"Heading {int(op.get('level', 1))}"
            text = op["text"] if "text" in op else op["title"]
            reference = None
            if source is not None and kind == "heading" and text:
                headings = [(i, p) for i, p in enumerate(doc.paragraphs) if p.style.name == style]
                if headings:
                    location = op.get("after", len(doc.paragraphs))
                    previous = [p for i, p in headings if i <= location]
                    reference = previous[-1] if previous else headings[0][1]
            paragraph = doc.add_paragraph(text, style)
            if reference is not None:
                _inherit_paragraph_format(paragraph, reference)
            if "format" in op:
                _format_paragraph(paragraph, op["format"], theme)
            element = paragraph._p
        elif kind == "callout":
            p = doc.add_paragraph()
            fmt = p.paragraph_format
            fmt.left_indent = Inches(.24)
            fmt.right_indent = Inches(.24)
            fmt.space_before = fmt.space_after = Pt(12)
            text = p.add_run(op["text"])
            text.font.size = Pt(15)
            text.bold = True
            text.font.color.rgb = RGBColor.from_string(theme["foreground"])
            border = OxmlElement("w:pBdr")
            left = OxmlElement("w:left")
            for key, value in {"val": "single", "sz": "26", "space": "10", "color": theme["accent"]}.items():
                left.set(qn("w:" + key), value)
            border.append(left)
            p._p.get_or_add_pPr().append(border)
            element = p._p
        elif kind == "table":
            rows = op["rows"]
            if "headers" in op:
                headers = op["headers"]
                if not isinstance(headers, list) or not headers:
                    raise ValueError("Supply the column headers as a nonempty list")
                rows = [headers, *rows]
            if not rows or not rows[0] or any(len(r) != len(rows[0]) for r in rows):
                raise ValueError("A table requires rectangular rows and a header")
            preceding = doc.paragraphs[-1] if anchor is None and doc.paragraphs else None
            if preceding is not None and preceding._p.getnext() is doc._element.body.sectPr:
                if preceding.style.name.startswith("Heading") or len(preceding.text) <= 100 and preceding.text.endswith(":"):
                    preceding.paragraph_format.keep_with_next = True
            table = doc.add_table(rows=0, cols=len(rows[0]))
            table.style = "Normal Table"
            props = table._tbl.tblPr
            borders = OxmlElement("w:tblBorders")
            for edge in ("top", "left", "bottom", "right", "insideH", "insideV"):
                line = OxmlElement("w:" + edge)
                line.set(qn("w:val"), "single" if edge in ("bottom", "insideH") else "nil")
                line.set(qn("w:sz"), "4")
                line.set(qn("w:color"), "CAD2D6")
                borders.append(line)
            props.append(borders)
            margins = OxmlElement("w:tblCellMar")
            for edge, width in (("top", 95), ("bottom", 95), ("left", 135), ("right", 135)):
                margin = OxmlElement("w:" + edge)
                margin.set(qn("w:w"), str(width))
                margin.set(qn("w:type"), "dxa")
                margins.append(margin)
            props.append(margins)
            for i, row in enumerate(rows):
                table_row = table.add_row()
                table_row._tr.get_or_add_trPr().append(OxmlElement("w:cantSplit"))
                cells = table_row.cells
                for c, value in zip(cells, row):
                    p = c.paragraphs[0]
                    p.paragraph_format.space_after = Pt(0)
                    run = p.add_run(_cell_text(value))
                    run.font.name = theme["font"]
                    run.font.size = Pt(11)
                    if i == 0:
                        p.paragraph_format.keep_with_next = True
                        p.paragraph_format.keep_together = True
                        # A paragraph style may set shading; the header's own fill must win.
                        header_shade = OxmlElement("w:shd")
                        header_shade.set(qn("w:fill"), theme["foreground"])
                        p._p.get_or_add_pPr().append(header_shade)
                        run.bold = True
                        run.font.color.rgb = RGBColor.from_string(theme["background"])
                        shade = OxmlElement("w:shd")
                        shade.set(qn("w:fill"), theme["foreground"])
                        c._tc.get_or_add_tcPr().append(shade)
            table.rows[0]._tr.get_or_add_trPr().append(OxmlElement("w:tblHeader"))
            element = table._tbl
        elif kind == "append_row":
            i = op["table"]
            if type(i) is not int or not 0 <= i < len(doc.tables):
                raise ValueError("Unknown table")
            table = doc.tables[i]
            template = table.rows[-1] if len(table.rows) > 1 else None
            cells = table.add_row().cells
            if len(cells) != len(op["values"]):
                raise ValueError("Row width does not match the table")
            # A merged or repeated header row does not define a body cell per column.
            references = ()
            if template is not None and not template._tr.xpath(".//w:gridSpan|.//w:vMerge|.//w:hMerge|./w:trPr/w:tblHeader"):
                references = template.cells
            for col, (cell, value) in enumerate(zip(cells, op["values"])):
                cell.text = _cell_text(value)
                if len(references) == len(cells) and len(references[col].paragraphs) == 1:
                    prior = references[col].paragraphs[0]
                    paragraph = cell.paragraphs[0]
                    if prior._p.pPr is not None and prior._p.pPr.pStyle is not None:
                        paragraph.style = prior.style
                    _inherit_paragraph_format(paragraph, prior)
        elif kind in ("replace_text", "replace_all"):
            _replace(doc, op["old"], op["new"], everywhere=kind == "replace_all")
        elif kind in ("header", "footer"):
            paragraphs = getattr(doc.sections[0], kind).paragraphs
            if len(paragraphs) != 1 or paragraphs[0]._p.xpath(".//w:drawing|.//w:fldChar|.//w:fldSimple"):
                raise ValueError("Cannot safely rewrite a complex header or footer")
            paragraphs[0].text = op["text"]
        elif kind == "image":
            p = doc.add_paragraph()
            p.add_run().add_picture(BytesIO(op["asset"]), width=Inches(5.7))
            element = p._p
        elif kind == "remove_paragraph":
            i = op["index"]
            if type(i) is not int or not 0 <= i < len(doc.paragraphs):
                raise ValueError("Unknown paragraph")
            p = doc.paragraphs[i]._p
            if p.xpath(".//w:sectPr|.//w:bookmarkStart|.//w:bookmarkEnd|.//w:fldChar|.//w:commentRangeStart|.//w:commentRangeEnd"):
                raise ValueError("Paragraph contains a section, field or reference boundary")
            p.getparent().remove(p)
        elif kind == "remove_row":
            t, i = op["table"], op["index"]
            if type(t) is not int or not 0 <= t < len(doc.tables):
                raise ValueError("Unknown table")
            table = doc.tables[t]
            if type(i) is not int or not 0 <= i < len(table.rows) or len(table.rows) <= 1:
                raise ValueError("Choose a row from a table with multiple rows")
            if table._tbl.xpath(".//w:vMerge"):
                raise ValueError("Rows in vertically merged tables require manual editing")
            row = table.rows[i]._tr
            row.getparent().remove(row)
        elif kind == "section_break":
            starts = {"continuous": WD_SECTION_START.CONTINUOUS, "next_page": WD_SECTION_START.NEW_PAGE}
            section = doc.add_section(starts[op.get("start", "next_page")])
            if "columns" in op:
                columns = op["columns"]
                if type(columns) is not int or not 1 <= columns <= 3:
                    raise ValueError("Use one, two or three columns")
                settings = section._sectPr.find(qn("w:cols"))
                if settings is None:
                    settings = OxmlElement("w:cols")
                    section._sectPr.append(settings)
                for child in list(settings):
                    settings.remove(child)
                settings.set(qn("w:equalWidth"), "1")
                settings.set(qn("w:num"), str(columns))
                settings.set(qn("w:space"), "400")
        elif kind in ("table_of_contents", "bibliography"):
            paragraph = doc.add_paragraph()
            if op.get("title"):
                label = paragraph.add_run(op["title"])
                label.bold = True
                label.add_break()
            pending_fields.append((paragraph, kind))
            element = paragraph._p
        elif kind == "register_source":
            word_fields.source(doc, op)
        elif kind in ("bookmark", "citation", "cross_reference"):
            word_fields.inline(doc, op)
        elif kind == "page_break":
            element = doc.add_page_break()._p
        elif kind == "restyle":
            _theme(doc, theme)
        else:
            raise ValueError(f"Unknown Word operation: {kind}")
        if anchor is not None:
            if element is None:
                raise ValueError("Only new blocks can have an anchor")
            anchor.addnext(element)
    for paragraph, kind in pending_fields:
        word_fields.finish(doc, paragraph, kind)
    out = BytesIO()
    doc.save(out)
    return out.getvalue()
