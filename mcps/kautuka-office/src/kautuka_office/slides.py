"""Native editable PowerPoint layouts, charts and incremental edits."""

from hashlib import sha256
from io import BytesIO

from .operations import unique_target
from math import isfinite
import re
from textwrap import wrap
from unicodedata import east_asian_width

from lxml import etree
from pptx import Presentation
from pptx.chart.data import CategoryChartData
from pptx.chart.plot import BubblePlot, XyPlot
from pptx.dml.color import RGBColor
from pptx.enum.chart import XL_CHART_TYPE, XL_LABEL_POSITION, XL_LEGEND_POSITION, XL_TICK_LABEL_POSITION
from pptx.enum.shapes import MSO_SHAPE
from pptx.enum.text import MSO_ANCHOR, PP_ALIGN
from pptx.util import Inches, Pt

from .operations import normalize_slide_layout
from .text_runs import replace_in_text_nodes


# Keep role order separate from RGB values. A two-colour theme may use the same
# colour for the foreground and accent but a subsequent theme can separate them.
_STYLE = "kautuka-slide-v1:"
from .themes import component_color

_ROLES = {"x": None, "a": "accent", "f": "foreground", "b": "background"}


def _style_digest(slide, roles):
    """Detect structural drift, not authorship. Never read paths or selectors from a marker."""
    digest = sha256(roles.encode("ascii"))
    for root in _drawing_parts(slide):
        digest.update(etree.tostring(root, method="c14n", with_comments=False))
    return digest.hexdigest()


def _drawing_parts(slide):
    yield slide._element
    for shape in slide.shapes:
        if shape.has_chart:
            yield shape.chart._chartSpace


def _remember_style(slide, roles):
    for comment in slide._element.xpath("./comment()"):
        if comment.text.startswith(_STYLE):
            slide._element.remove(comment)
    slide._element.append(etree.Comment(f"{_STYLE}{roles}:{_style_digest(slide, roles)}"))


def _known_style(slide):
    markers = [c.text for c in slide._element.xpath("./comment()") if c.text.startswith(_STYLE)]
    if len(markers) == 1:
        roles, _, digest = markers[0][len(_STYLE):].partition(":")
        if roles and set(roles) <= _ROLES.keys() and digest == _style_digest(slide, roles):
            return roles
    return None


def _restyle(deck, theme, uniform_background=False):
    for index, slide in enumerate(deck.slides):
        roles = _known_style(slide)
        colours = slide._element.xpath(".//a:solidFill/a:srgbClr")
        if not roles or len(roles) != len(colours):
            raise ValueError(f"Slide {index} has no matching style record. "
                             "Restyle requires an entire deck of supported connector-generated slides.")
        # A preset cover inverts ink and paper. Swap both to preserve contrast.
        if uniform_background and roles.startswith("f"):
            roles = roles.translate(str.maketrans("fb", "bf"))
        # The brief preset draws an inverted title panel beside the body.
        if uniform_background and roles.startswith("bfb") and slide.shapes[0].name == "Brief title panel":
            roles = "bbf" + roles[3:]
        for colour, role in zip(colours, roles, strict=True):
            if role != "x":
                colour.set("val", theme[_ROLES[role]])
        for root in _drawing_parts(slide):
            for font in root.xpath(".//a:defRPr/a:latin"):
                font.set("typeface", theme["font"])
            if root is not slide._element:
                for colour in root.xpath(".//c:ser/c:spPr//a:solidFill/a:srgbClr"):
                    colour.set("val", theme["accent"])
                for colour in root.xpath(".//c:txPr//a:defRPr/a:solidFill/a:srgbClr"):
                    colour.set("val", theme["foreground"])
        _remember_style(slide, roles)


def _shape_summary(shape):
    result = {"id": shape.shape_id, "name": shape.name, "chart": shape.has_chart,
              "text": shape.text[:1000] if shape.has_text_frame else ""}
    if shape.has_chart:
        chart = shape.chart
        result["chart_type"] = str(chart.chart_type)
        if len(chart.plots) == 1 and hasattr(chart.plots[0], "categories"):
            result["categories"] = [str(c.label) for c in list(chart.plots[0].categories)[:100]]
        result["series"] = [{"name": s.name, "values": list(s.values[:100])} for s in list(chart.series)[:12]]
    if shape.has_table:
        result["table"] = [[c.text[:250] for c in list(row.cells)[:10]]
                           for row in list(shape.table.rows)[:10]]
    return result


def inspect(source):
    deck = Presentation(BytesIO(source))
    return {"count": len(deck.slides), "slides": [
        {"index": i, "notes": s.notes_slide.notes_text_frame.text[:1200]
         if s.has_notes_slide and s.notes_slide.notes_text_frame is not None else "",
         "shapes": [_shape_summary(sh) for sh in list(s.shapes)[:50]]}
        for i, s in enumerate(list(deck.slides)[:80])]}


def _plain_text_groups(paragraph):
    """Keep line breaks and dynamic fields outside searchable text runs."""
    group = []
    for child in paragraph._p:
        if child.tag == "{http://schemas.openxmlformats.org/drawingml/2006/main}r":
            group.extend(child.xpath("./a:t"))
        elif group:
            yield group
            group = []
    if group:
        yield group


def _chart_for_update(slide, op):
    candidates = {}
    for shape in slide.shapes:
        if not shape.has_chart:
            continue
        plots = shape.chart.plots
        if len(plots) == 1 and not isinstance(plots[0], (BubblePlot, XyPlot)):
            candidates[shape.shape_id] = shape.chart
    if not candidates:
        raise ValueError(f"Slide {op['slide']} has no editable single-plot category chart.")
    if "shape" not in op and len(candidates) == 1:
        return next(iter(candidates.values()))
    if type(op.get("shape")) is int and op["shape"] in candidates:
        return candidates[op["shape"]]
    ids = ", ".join(map(str, candidates))
    raise ValueError(f"Set shape to an inspected chart id on slide {op['slide']}: {ids}. "
                     "Use the id, not the shape position or display name.")


def _series_colors(chart, op, theme):
    for index, color in enumerate(op.get("series_colors", [])):
        style = chart.series[index].format
        rgb = RGBColor.from_string(component_color(theme, color))
        style.fill.solid()
        style.fill.fore_color.rgb = rgb
        style.line.color.rgb = rgb


def _chart_data(op):
    cats = op["categories"]
    if not isinstance(cats, list) or not 0 < len(cats) <= 50 or not op["series"]:
        raise ValueError("Supply chart categories and series")
    data = CategoryChartData()
    data.categories = cats
    for series in op["series"]:
        values = series["values"]
        if len(values) != len(cats) or any(type(v) not in (float, int) or not isfinite(v) for v in values):
            raise ValueError("Supply one finite numeric value per category")
        data.add_series(series["name"], values)
    return data


def _title_size(title, width, preferred):
    # Measure the longest unbroken word in ems with room for font substitution.
    # Wide Latin letters and full-width characters need more space than average.
    def advance(c):
        if c in "MW@%&#" or east_asian_width(c) in ("W", "F"):
            return 1.15
        if c in "ilI.,:;!'|":
            return .46
        return .83

    longest = max((sum(advance(c) for c in word) for word in title.split()), default=0)
    if not longest:
        return preferred
    return min(preferred, int(width / 12700 / longest))


def _role(key):
    return key[0] if key in ("foreground", "background", "accent") else "x"


def _text(slide, box, paragraphs, size, theme, color, bold=False, align="left", fill=None, fixed=False,
          centered_vertically=False, italic=None):
    x, y, w, h = box
    # Reduce the type size only when the supplied copy needs more lines.
    minimum = size if fixed else 14
    while size >= minimum:
        columns = max(1, int(w / 12700 / (size * .56)))
        lines = sum(max(1, len(wrap(line, columns))) for p in paragraphs for line in p.split("\n"))
        if lines * size * 1.28 + len(paragraphs) * 7 <= h / 12700:
            break
        size -= 1
    else:
        raise ValueError("Slide content is too long; distribute it across slides")
    shape = slide.shapes.add_textbox(x, y, w, h)
    if fill:
        shape.fill.solid()
        shape.fill.fore_color.rgb = RGBColor.from_string(component_color(theme, fill))
    frame = shape.text_frame
    frame.margin_top = frame.margin_bottom = frame.margin_left = frame.margin_right = 0
    frame.word_wrap = True
    if centered_vertically:
        frame.vertical_anchor = MSO_ANCHOR.MIDDLE
    for idx, value in enumerate(paragraphs):
        p = frame.paragraphs[0] if idx == 0 else frame.add_paragraph()
        p.text = value
        p.alignment = {"left": PP_ALIGN.LEFT, "center": PP_ALIGN.CENTER, "right": PP_ALIGN.RIGHT}[align]
        p.space_after = Pt(7)
        p.font.name = theme["font"]
        p.font.size = Pt(size)
        p.font.bold = bold
        if italic is not None:
            p.font.italic = italic
        p.font.color.rgb = RGBColor.from_string(component_color(theme, color))
    return (_role(fill) if fill else "") + _role(color) * len(paragraphs)


def _visual(slide, kind, op, bounds, theme, comparison=False, fit="contain", preset=False):
    if kind == "chart":
        types = {"column": XL_CHART_TYPE.COLUMN_CLUSTERED, "bar": XL_CHART_TYPE.BAR_CLUSTERED,
                 "line": XL_CHART_TYPE.LINE_MARKERS}
        chart = slide.shapes.add_chart(types[op.get("chart_type","column")], *bounds, _chart_data(op)).chart
        chart.has_legend = len(op["series"]) > 1
        chart.chart_style = 10
        chart.font.name = theme["font"]
        chart.font.size = Pt(14)
        plot_format = chart.series[0].format
        plot_format.fill.solid()
        plot_format.fill.fore_color.rgb = RGBColor.from_string(theme["accent"])
        plot_format.line.color.rgb = RGBColor.from_string(theme["accent"])
        _series_colors(chart, op, theme)
        if preset and len(op["series"]) == 1:
            metric = chart.series[0].name.strip()
            if metric and not re.search(r"(?<!\w)" + re.escape(metric) + r"(?!\w)", op["title"], re.IGNORECASE):
                chart.has_legend = True
                chart.plots[0].vary_by_categories = False
                chart._chartSpace.xpath("./c:chart/c:autoTitleDeleted")[0].set("val", "1")
                legend = chart.legend
                legend.position = XL_LEGEND_POSITION.BOTTOM
                legend.include_in_layout = False
                legend.font.name = theme["font"]
                legend.font.size = Pt(16)
                legend.font.color.rgb = RGBColor.from_string(theme["foreground"])
        if comparison:
            # PowerPoint otherwise invents a chart title from the only series name.
            chart._chartSpace.xpath("./c:chart/c:autoTitleDeleted")[0].set("val", "1")
            chart.font.size = Pt(20)
            chart.font.color.rgb = RGBColor.from_string(theme["foreground"])
            plot = chart.plots[0]
            plot.has_data_labels = True
            labels = plot.data_labels
            labels.show_value = True
            labels.show_category_name = labels.show_series_name = False
            labels.position = XL_LABEL_POSITION.ABOVE if op.get("chart_type") == "line" else XL_LABEL_POSITION.OUTSIDE_END
            labels.font.name = theme["font"]
            labels.font.size = Pt(26)
            labels.font.bold = True
            labels.font.color.rgb = RGBColor.from_string(theme["foreground"])
            chart.value_axis.has_major_gridlines = False
            chart.value_axis.tick_label_position = XL_TICK_LABEL_POSITION.NONE
    elif kind == "image":
        pic = slide.shapes.add_picture(BytesIO(op["asset"]), bounds[0], bounds[1])
        if fit == "cover":
            source_aspect = pic.width / pic.height
            frame_aspect = bounds[2] / bounds[3]
            if source_aspect > frame_aspect:
                pic.crop_left = pic.crop_right = (1 - frame_aspect / source_aspect) / 2
            else:
                pic.crop_top = pic.crop_bottom = (1 - source_aspect / frame_aspect) / 2
            pic.width, pic.height = bounds[2:]
            return
        scale = min(bounds[2]/pic.width, bounds[3]/pic.height)
        pic.width, pic.height = int(pic.width*scale), int(pic.height*scale)
        pic.left += (bounds[2]-pic.width)//2
        pic.top += (bounds[3]-pic.height)//2


def _inherited_brief(deck, op):
    """Use the neighbouring slide master and its placeholders for an external deck."""
    pos = op.get("insert_at", len(deck.slides))
    if type(pos) is not int or not 0 <= pos <= len(deck.slides):
        raise ValueError("Unknown insertion position")
    reference = deck.slides[min(pos, len(deck.slides)-1)]
    layout = reference.slide_layout
    if not any(p.placeholder_format.idx == 0 for p in layout.placeholders):
        return None
    body = op.get("body", [])
    others = [p for p in layout.placeholders if p.placeholder_format.idx != 0 and p.has_text_frame
              and p.placeholder_format.idx < 10]
    if body and not others:
        return None
    slide = deck.slides.add_slide(layout)
    slide.shapes.title.text = op["title"]
    if body:
        target = slide.placeholders[others[0].placeholder_format.idx]
        target.text = body if isinstance(body, str) else "\n".join(body)
    return slide


def _add(deck, op, theme, external):
    if "frames" not in op and external and len(deck.slides) and op.get("layout", "brief") == "brief" and "series" not in op and "asset" not in op:
        slide = _inherited_brief(deck, op)
        if slide is not None:
            _finish_slide(deck, slide, op)
            return
    layouts = deck.slide_layouts
    blank = min(layouts, key=lambda layout: len(layout.placeholders))
    slide = deck.slides.add_slide(blank)
    # Some external decks contain no blank layout.
    for shape in list(slide.placeholders):
        shape.element.getparent().remove(shape.element)
    w, h = deck.slide_width, deck.slide_height
    def box(x, y, width, height):
        return tuple(int(a * b) for a, b in zip((x,y,width,height), (w,h,w,h)))

    if "frames" in op:
        from .frames import validate_frames

        slide.background.fill.solid()
        slide.background.fill.fore_color.rgb = RGBColor.from_string(theme["background"])
        roles = "b"
        for frame in validate_frames(op, "pptx", theme):
            kind = frame["part"]
            bounds = box(*(n / 100 for n in frame["box"]))
            if kind in ("rect", "ellipse"):
                style = MSO_SHAPE.RECTANGLE if kind == "rect" else MSO_SHAPE.OVAL
                shape = slide.shapes.add_shape(style, *bounds)
                shape.fill.solid()
                shape.fill.fore_color.rgb = RGBColor.from_string(component_color(theme, frame["fill"]))
                shape.line.fill.background()
                roles += _role(frame["fill"])
            elif kind in ("image", "chart"):
                _visual(slide, kind, op, bounds, theme, fit=frame.get("fit", "contain"))
            else:
                if kind == "title":
                    text = op["title"]
                elif kind == "body":
                    text = op["body"]
                else:
                    text = op["body"][int(kind.split(":")[1])]
                roles += _text(
                    slide, bounds, [text] if isinstance(text, str) else text, frame["size"],
                    theme | {"font": frame.get("font", theme["font"])}, frame["color"], frame["bold"],
                    frame["align"], frame.get("fill"), fixed=True, italic=frame.get("italic"),
                )
        _remember_style(slide, roles)
        _finish_slide(deck, slide, op)
        return

    layout = op.get("layout", "chart" if "series" in op else "image" if "asset" in op else "brief")
    if layout not in ("cover", "brief", "image", "chart"):
        raise ValueError("Unknown slide layout")
    body = op.get("body", [])
    body = [body] if isinstance(body, str) else body
    short = (len(op["title"]) <= 60 and len(body) <= 3 and
             sum(len(p) for p in body) <= 240 and all("\n" not in p for p in [op["title"], *body]))
    comparison = (layout == "chart" and short and not body and len(op["series"]) == 1 and
                  1 <= len(op["categories"]) <= 5 and all(len(str(v)) <= 20 for v in op["categories"]))
    # Widen the left panel for unusually wide words before using a full-width heading.
    split_brief = layout == "brief" and short and bool(body)
    extra = 0
    if split_brief and _title_size(op["title"], int(w * .30), 52) < 36:
        extra = .08
        split_brief = _title_size(op["title"], int(w * (.30 + extra)), 52) >= 36
    comparison = comparison and _title_size(op["title"], int(w * .32), 52) >= 36
    cover = layout == "cover"
    bg, ink = ("foreground", "background") if cover else ("background", "foreground")
    slide.background.fill.solid()
    slide.background.fill.fore_color.rgb = RGBColor.from_string(theme[bg])
    if split_brief:
        rule_box, rule_role = (.0,.0,.395 + extra,1.0), "foreground"
    elif cover and short:
        rule_box, rule_role = (.075,.22,.145,.018), "accent"
    elif comparison:
        rule_box, rule_role = (.065,.295,.12,.015), "accent"
    else:
        rule_box, rule_role = (.065,.09,.095,.012), "accent"
    rule = slide.shapes.add_shape(MSO_SHAPE.RECTANGLE, *box(*rule_box))
    if split_brief:
        rule.name = "Brief title panel"
    rule.fill.solid()
    rule.fill.fore_color.rgb = RGBColor.from_string(theme[rule_role])
    rule.line.fill.background()
    title_box = box(.065,.20,.86,.36) if cover else box(.065,.13,.87,.20)
    title_size, title_colour = (44 if cover else 34), ink
    if cover and short:
        title_box, title_size = box(.075,.285,.86,.18), 64
    elif split_brief:
        title_box, title_size, title_colour = box(.065,.16,.30 + extra,.66), 52, "background"
    elif comparison:
        title_box, title_size = box(.065,.36,.32,.46), 52
    title_size = _title_size(op["title"], title_box[2], title_size)
    if title_size < 14:
        raise ValueError("A title word is too wide for the slide at a readable font size.")
    roles = bg[0] + rule_role[0]
    roles += _text(slide, title_box, [op["title"]], title_size, theme, title_colour, True,
                   centered_vertically=split_brief)
    visual = layout in ("image","chart")
    if body:
        region = box(.065,.60,.82,.28) if cover else box(.065,.39,.32 if visual else .84,.51)
        body_size = 24
        if cover and short:
            region, body_size = box(.075,.50,.78,.40), 30
        elif split_brief:
            region, body_size = box(.46 + extra,.13,.47 - extra,.74), 31
        roles += _text(slide, region, body, body_size, theme, ink, centered_vertically=split_brief)
    if split_brief:
        line = slide.shapes.add_shape(MSO_SHAPE.RECTANGLE, *box(.389 + extra,0,.006,1))
        line.fill.solid()
        line.fill.fore_color.rgb = RGBColor.from_string(theme["accent"])
        line.line.fill.background()
        roles += "a"
    bounds = box(.43 if body else .065,.36,.51 if body else .87,.54)
    if comparison:
        bounds = box(.43,.12,.51,.76)
    _visual(slide, layout, op, bounds, theme, comparison=comparison, preset=True)
    _remember_style(slide, roles)
    _finish_slide(deck, slide, op)


def _finish_slide(deck, slide, op):
    if "notes" in op:
        slide.notes_slide.notes_text_frame.text = op["notes"]
    if "insert_at" in op:
        pos = op["insert_at"]
        if type(pos) is not int or not 0 <= pos < len(deck.slides):
            raise ValueError("Unknown insertion position")
        ids = deck.slides._sldIdLst
        ids.insert(pos, ids[-1])


def render(source, operations, theme):
    deck = Presentation(BytesIO(source)) if source is not None else Presentation()
    if source is None:
        deck.slide_width, deck.slide_height = Inches(13.3333), Inches(7.5)
    # Notes do not affect the drawing roles used to verify a restyle.
    changes = [op["op"] for op in operations if op["op"] != "notes"]
    if "restyle" in changes and (source is None or changes != ["restyle"]):
        raise ValueError("Restyle an existing presentation once, optionally with notes. Make other edits separately.")
    for item in operations:
        op = normalize_slide_layout(item)
        kind = op["op"]
        if kind == "restyle":
            _restyle(deck, theme, op.get("uniform_background", False))
            continue
        if kind == "slide":
            _add(deck, op, theme, external=source is not None and not theme.get("remember"))
            continue
        index = (unique_target(((i, "\n".join(s.text for s in slide.shapes if s.has_text_frame))
                                for i, slide in enumerate(deck.slides)), op["slide_text"], "slide")
                 if "slide_text" in op else op["slide"])
        if type(index) is not int or not 0 <= index < len(deck.slides):
            raise ValueError("Unknown slide")
        item["_preview_page"] = index + 1
        slide = deck.slides[index]
        roles = _known_style(slide) if kind in ("replace_text", "update_chart") else None
        if kind in ("remove_slide", "move_slide"):
            if deck._element.xpath(".//p:custShowLst") or deck._element.xpath(".//*[local-name()='sectionLst']"):
                raise ValueError("Presentations with named sections or custom shows require manual reordering")
            ids = deck.slides._sldIdLst
            sid = ids[index]
            if kind == "remove_slide":
                if len(deck.slides) == 1:
                    raise ValueError("A presentation needs at least one slide")
                for other in deck.slides:
                    if other.part is not slide.part and any(
                        not r.is_external and r.target_part is slide.part for r in other.part.rels.values()
                    ):
                        raise ValueError("Another slide links to this slide")
                deck.part.drop_rel(sid.rId)
                ids.remove(sid)
                # python-pptx picks len(slides) + 1 for the next part, which can collide
                # with a surviving slide when an earlier one was removed in this call.
                deck.part.rename_slide_parts([item.rId for item in ids])
            else:
                to = op["to"]
                if type(to) is not int or not 0 <= to < len(deck.slides):
                    raise ValueError("Unknown destination position")
                ids.remove(sid)
                ids.insert(to, sid)
        elif kind == "notes":
            slide.notes_slide.notes_text_frame.text = op["text"]
        elif kind == "update_chart":
            chart = _chart_for_update(slide, op)
            chart.replace_data(_chart_data(op))
            _series_colors(chart, op, theme)
        elif kind == "replace_text":
            shapes = [shape for shape in slide.shapes if shape.has_text_frame]
            if "shape" in op:
                target = op["shape"]
                shapes = [shape for shape in shapes if type(target) is int and shape.shape_id == target]
                if len(shapes) != 1:
                    raise ValueError("Choose the inspected ID of a text shape on the selected slide.")
            old = op["old"]
            matches = []
            for shape in shapes:
                for paragraph in shape.text_frame.paragraphs:
                    for nodes in _plain_text_groups(paragraph):
                        text = "".join(node.text or "" for node in nodes)
                        if old and old in text:
                            matches.append((nodes, text))
            if len(matches) != 1 or matches[0][1].count(old) != 1:
                raise ValueError("Choose a unique phrase within one slide paragraph, without fields or line breaks")
            nodes, text = matches[0]
            replace_in_text_nodes(nodes, text, old, op["new"])
        else:
            raise ValueError(f"Unknown slide operation: {kind}")
        if roles:
            _remember_style(slide, roles)
    if not len(deck.slides):
        raise ValueError("A presentation needs at least one slide")
    out = BytesIO()
    deck.save(out)
    return out.getvalue()
