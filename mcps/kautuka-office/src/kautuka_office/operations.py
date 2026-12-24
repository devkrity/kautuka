"""Reject unsupported edit instructions before attaching sidecar bytes or producing files."""

from .frames import validate_frames

# Required and optional fields for each operation. XLSX has its own validator in sheets.py.
WORD = {
    "format_paragraph": ({"index", "format"}, {"run"}),
    "format_cell": ({"table", "row", "column", "format"}, set()),
    "table_of_contents": (set(), {"after", "title"}),
    "bibliography": (set(), {"after", "title"}),
    "bookmark": ({"index", "tag"}, set()),
    "cross_reference": ({"index", "tag", "text"}, set()),
    "citation": ({"index", "tag", "text"}, set()),
    "register_source": ({"tag", "title", "year", "author"}, set()),
    **{name: ({"text"}, {"after", "format"}) for name in ("subtitle", "paragraph", "bullet")},
    "title": (set(), {"text", "title", "after", "format"}),
    "callout": ({"text"}, {"after"}),
    "heading": (set(), {"text", "title", "after", "level", "format"}),
    "header": ({"text"}, set()),
    "footer": ({"text"}, set()),
    "image": ({"asset"}, {"after"}),
    "append_row": ({"table", "values"}, set()),
    "table": ({"rows"}, {"after", "headers"}),
    "replace_text": ({"old", "new"}, set()),
    "replace_all": ({"old", "new"}, set()),
    "page_break": (set(), {"after"}),
    "remove_paragraph": ({"index"}, set()),
    "remove_row": ({"table", "index"}, set()),
    "section_break": (set(), {"start", "columns"}),
    "restyle": (set(), set()),
}
# Optional selectors resolve at the point of execution, after preceding edits.
def unique_target(items, phrase, label, *, exact=False):
    if not isinstance(phrase, str) or not phrase.strip():
        raise ValueError(f"Supply non-empty {label} text.")
    found = None
    for index, text in items:
        matches = text == phrase if exact else phrase in text
        if matches:
            if found is not None:
                raise ValueError(f"Multiple matching {label}s. Inspect the file and specify an index instead.")
            found = index
    if found is None:
        raise ValueError(f"No matching {label}. Inspect the file for the current text.")
    return found


SLIDE_LAYOUTS = ("cover", "brief", "image", "chart")

SLIDES = {
    "restyle": (set(), {"uniform_background"}),
    "slide": ({"title"}, {"frames", "layout", "type", "body", "insert_at", "notes", "points", "categories", "series", "chart_type", "series_colors", "asset"}),
    "update_chart": ({"slide", "series", "categories"}, {"shape", "series_colors"}),
    "replace_text": ({"slide", "old", "new"}, {"shape"}),
    "notes": ({"slide", "text"}, set()),
    "remove_slide": ({"slide"}, set()),
    "move_slide": ({"slide", "to"}, set()),
}
PDF = {
    "restyle": (set(), set()),
    "page": ({"title"}, {"page", "body", "layout", "asset", "frames", "literal_text"}),
    "replace_image": ({"page", "image", "asset"}, set()),
    "replace_text": ({"page", "old", "new"}, set()),
    "form": ({"field", "value"}, set()),
    "pages": ({"order"}, set()),
    "merge": ({"asset"}, set()),
    "split": (set(), set()),
}


SHEET_FIELDS = {
    "format_range": {"sheet", "range", "format"},
    "sheet": {
        "sheet",
        "table",
        "title",
        "headers",
        "rows",
        "formats",
        "totals",
        "chart",
        "charts",
        "image",
        "asset",
    },
    "set_cell": {"sheet", "cell", "value"},
    "append_rows": {"sheet", "table", "rows"},
    "remove_last_rows": {"sheet", "table", "count"},
    "remove_rows": {"sheet", "table", "index", "count"},
    "update_record": {"sheet", "table", "key", "equals", "column", "value"},
    "remove_record": {"sheet", "table", "key", "equals"},
    "restyle": set(),
}


for _, options in WORD.values():
    if "after" in options:
        options.add("after_heading")
for rules, numeric, selector in ((WORD, "index", "paragraph_text"), (SLIDES, "slide", "slide_text"),
                                  (PDF, "page", "page_text")):
    for operation, (required, optional) in rules.items():
        if numeric in required and operation != "remove_row":
            optional.add(selector)


# The Ollama client closes object schemas that omit additionalProperties. Describe
# each supported key explicitly, and keep header-keyed maps open to their value type.
_TEXT = {"type": "string"}
_INT = {"type": "integer"}
_NUM = {"type": "number"}
_BOOL = {"type": "boolean"}
_SCALAR = {"anyOf": [_TEXT, _NUM, _BOOL, {"type": "null"}]}


def _array(items, **bounds):
    return {"type": "array", "items": items, **bounds}


def _object(properties, *required):
    schema = {"type": "object", "properties": properties, "additionalProperties": False}
    if required:
        schema["required"] = list(required)
    return schema


def _choice(*options):
    return {"type": "string", "enum": list(options)}


COLOR = {"type": "string", "description": "accent, foreground, background or #RRGGBB",
         "pattern": "^(accent|foreground|background|#?[a-fA-F0-9]{6})$"}
STYLE = {"size": {"type": "integer", "minimum": 8, "maximum": 72}, "font": _TEXT,
         "bold": _BOOL, "italic": _BOOL, "underline": _BOOL, "align": _choice("left", "center", "right"),
         "color": COLOR | {"description": "Text colour (hex RGB or theme role)."},
         "fill": COLOR | {"description": "Background fill (hex RGB or theme role)."}}


def _page_fields(ext):
    slides = ext == "pptx"
    role = COLOR
    frame = _object({
        "part": {"type": "string", "description": "title, body, body:N (zero-based), image, rect, ellipse" + (", chart" if slides else "")},
        "box": _array({"type": "number", "minimum": 0, "maximum": 100}, minItems=4, maxItems=4),
        "align": _choice("left", "center", "right"), "bold": _BOOL,
        "size": {"type": "integer", "minimum": 14 if slides else 10, "maximum": 96},
        "color": role, "fill": role, "font": _TEXT if slides else _choice("Helvetica", "Times-Roman", "Courier"),
        "italic": _BOOL, "fit": _choice("contain", "cover"),
    }, "part", "box")
    paragraph = _TEXT if slides else {"anyOf": [_TEXT, _object({"heading": _TEXT, "text": _TEXT}, "heading", "text")]}
    fields = {
        "body": {"description": "Text or a list of paragraphs." if slides else "Text or a list of paragraphs or {heading,text} sections.",
                 "anyOf": [_TEXT, _array(paragraph)]},
        "frames": _array(frame, minItems=1, maxItems=12) | {"description": "Boxes are [left,top,width,height] as percentages."},
        "layout": _choice(*SLIDE_LAYOUTS) if slides else _choice("brief", "poster"),
    }
    if slides:
        fields.update({
            "uniform_background": _BOOL | {"description": "Restyle all slide backgrounds including the cover."},
            "type": _choice(*SLIDE_LAYOUTS),
            "series_colors": _array(COLOR, minItems=1, maxItems=128),
            "chart_type": _choice("column", "bar", "line"),
            "points": _array(_object({"label": _TEXT, "value": _NUM}, "label", "value"), minItems=1, maxItems=50)
                      | {"description": "Single series chart. Each point pairs a label with its number."},
            "categories": _array({"anyOf": [_TEXT, _NUM, _BOOL]}, minItems=1, maxItems=50)
                          | {"description": "Use with series for multi-series charts. One label per value."},
            "series": _array(_object({"name": _TEXT, "values": _array(_NUM)}, "name", "values"), minItems=1),
        })
    else:
        fields.update({"order": _array(_INT), "image": _INT, "value": _TEXT,
                       "literal_text": _BOOL | {"description": "True only for intentionally literal backslash escapes in page text."}})
    return fields


def _sheet_fields():
    position = {"type": "string", "description": "beside, below, or an A1 cell address"}
    chart = _object({
        "series_colors": _array(COLOR, minItems=1, maxItems=128),
        "category": _TEXT | {"description": "Column header for labels."},
        "series": _array(_TEXT, minItems=1) | {"description": "Column headers for numeric values."},
        "title": _TEXT,
        "type": _choice("column", "bar", "line"), "position": position,
        "width": {"type": "integer", "minimum": 320, "maximum": 960},
        "height": {"type": "integer", "minimum": 180, "maximum": 640},
    }, "category", "series")
    formula = _object({"formula": {"type": "string", "pattern": "^="}}, "formula")
    cell_types = [*_SCALAR["anyOf"], formula]
    return {
        "format": _object(STYLE), "range": _TEXT | {"description": "Only for format_range."},
        "rows": _array(_array({"anyOf": cell_types})) | {"description": "Rows in header order: text, number, boolean, null or {formula:'=...'}."},
        "headers": _array(_TEXT, minItems=1, maxItems=128), "totals": _array(_TEXT) | {"description": "Exact headers of columns to sum automatically."},
        "chart": chart | {"description": "Editable chart. Optional type: column, bar or line."},
        "charts": _array(chart, maxItems=6) | {"description": "Multiple charts instead of chart; each accepts type column, bar or line."},
        "image": _object({"position": position, "width": {"type": "integer", "minimum": 24, "maximum": 960},
                          "height": {"type": "integer", "minimum": 24, "maximum": 640}, "description": _TEXT}),
        "formats": {"type": "object", "description": "Keys are column headers; values are Excel format strings or built-in number format IDs.",
                    "additionalProperties": {"anyOf": [_TEXT, _INT]}},
        "equals": _SCALAR | {"description": "Exact scalar record key."},
        "value": {"description": "Cell value, {formula:'=...'} or {text:'=literal'} to replace a formula with text.",
                  "anyOf": [*cell_types, _object({"text": _TEXT}, "text")]},
    }


CREATE_OPS = {
    "docx": {"title", "subtitle", "heading", "paragraph", "bullet", "callout", "header", "footer",
             "image", "table", "page_break", "section_break", "table_of_contents", "register_source",
             "citation", "bibliography", "bookmark", "cross_reference", "format_cell", "format_paragraph"},
    "xlsx": {"sheet", "format_range"},
    "pptx": {"slide"},
    "pdf": {"page"},
}


def operation_schema(ext, *, create=False):
    grammar = {"docx": WORD, "xlsx": SHEET_FIELDS, "pptx": SLIDES, "pdf": PDF}[ext]
    if create:
        grammar = {op: grammar[op] for op in sorted(CREATE_OPS[ext])}
    elif ext == "xlsx":
        # Existing workbooks support edits to existing worksheets only.
        grammar = {k: v for k, v in grammar.items() if k != "sheet"}
    if ext == "xlsx":
        fields = set().union(*grammar.values())
        typed = _sheet_fields()
    else:
        fields = set().union(*(required | optional for required, optional in grammar.values()))
        if ext == "docx":
            # Word displays supplied table values as text, including numeric values.
            typed = {
                "headers": _array({"anyOf": [_TEXT, {"type": "number"}, _BOOL]}) | {
                    "description": "Optional flat list of column headings, one per column."
                },
                "rows": _array(_array({})), "values": _array({}) | {"description": "Cells to append in table column order."},
                "start": _choice("next_page", "continuous"),
                "run": _INT, "row": _INT, "column": _INT,
                "format": _object({**STYLE,
                                   "space_after": {"type": "integer", "minimum": 0, "maximum": 72}}),
            }
        else:
            typed = _page_fields(ext)

    integers = {"level", "after", "columns", "index", "slide", "shape", "page", "to", "insert_at", "count"}
    typed["table"] = (_TEXT | {"description": "Native table name; optional on creation, required for record and row edits."}
                      if ext == "xlsx" else _INT)
    props = {"op": _choice(*sorted(grammar))}
    for key in sorted(fields):
        props[key] = typed.get(key, _INT if key in integers else _TEXT)
    schema = _object(props, "op", "title") if create and ext in ("pdf", "pptx") else _object(props, "op")
    if ext in ("pdf", "pptx"):
        schema["not"] = {"required": ["frames", "layout"]}
    if ext == "pptx":
        schema["allOf"] = [{"not": {"required": ["frames", "type"]}}]
    if ext == "xlsx" and "sheet" in grammar:
        schema["not"] = {"required": ["chart", "charts"]}
    return schema


def normalize_slide_layout(op):
    """Expand explicitly paired chart points into the native category series."""
    if isinstance(op, dict) and "points" in op:
        if op.get("op") != "slide" or any(k in op for k in ("frames", "series", "categories")):
            raise ValueError("Use points on a single-series chart slide, separately from categories and series.")
        op = dict(op)
        points = op.pop("points")
        if not isinstance(points, list) or not 1 <= len(points) <= 50 or any(
            not isinstance(p, dict) or p.keys() != {"label", "value"} or not isinstance(p["label"], str)
            or type(p["value"]) not in (int, float) for p in points
        ):
            raise ValueError("Supply 1 to 50 points, each with a label and numeric value.")
        op["categories"] = [p["label"] for p in points]
        op["series"] = [{"name": op.get("title", ""), "values": [p["value"] for p in points]}]
    if not isinstance(op, dict) or "type" not in op:
        return op
    if op.get("op") != "slide" or op["type"] not in SLIDE_LAYOUTS:
        raise ValueError("Use a slide layout of cover, brief, image or chart.")
    if "frames" in op:
        raise ValueError("Choose a preset slide layout or custom frames.")
    if "layout" in op and op["layout"] != op["type"]:
        raise ValueError("Conflicting slide layout and type. Specify one layout.")
    result = dict(op)
    result["layout"] = result.pop("type")
    return result


def validate(ext, operations):
    if not isinstance(operations, list) or not 1 <= len(operations) <= 250:
        raise ValueError("Supply between 1 and 250 operations.")
    if ext == "xlsx":
        return
    fields = {"docx": WORD, "pptx": SLIDES, "pdf": PDF}[ext]
    for op in operations:
        if ext == "pptx":
            op = normalize_slide_layout(op)
        kind = op.get("op") if isinstance(op, dict) else None
        if not isinstance(kind, str) or kind not in fields:
            raise ValueError(f"Unknown {ext} operation. Check the tool description.")
        required, optional = fields[kind]
        missing = required - op.keys()
        for selector, numeric in (("after_heading", "after"), ("paragraph_text", "index"),
                                  ("slide_text", "slide"), ("page_text", "page")):
            if selector not in optional or selector not in op:
                continue
            if numeric in op:
                raise ValueError(f"Choose either {numeric} or {selector}.")
            if not isinstance(op[selector], str) or not op[selector].strip():
                raise ValueError(f"{selector} needs non-empty text.")
            missing.discard(numeric)
        unknown = op.keys() - required - optional - {"op"}
        if kind in ("title", "heading") and len({"text", "title"} & op.keys()) != 1:
            raise ValueError(f"Supply exactly one {kind} text field: text or title.")
        if missing:
            raise ValueError(f"{kind} requires " + ", ".join(sorted(missing)))
        if unknown:
            raise ValueError(f"{kind} does not support " + ", ".join(sorted(unknown)))
        for key in ("title", "text", "notes", "old", "new", "field", "value", "author", "year", "tag"):
            if key in op and not isinstance(op[key], str):
                raise ValueError(f"{kind} expects text in {key}.")
        if "body" in op and not isinstance(op["body"], (str, list)):
            raise ValueError("Supply text or a list of paragraphs.")
        for key in ("index", "run", "row", "column", "to", "slide", "table", "after", "insert_at", "image"):
            if key in op and (type(op[key]) is not int or op[key] < 0):
                raise ValueError(f"{kind} expects a zero-based integer for {key}.")
        if "start" in op and op["start"] not in ("next_page", "continuous"):
            raise ValueError("Use next_page or continuous for the section start.")
        if "level" in op and (type(op["level"]) is not int or not 1 <= op["level"] <= 9):
            raise ValueError("Choose a heading level from 1 to 9.")
        if kind == "table" and (not isinstance(op["rows"], list) or not all(isinstance(r, list) for r in op["rows"])):
            raise ValueError("Supply the table as a list of rows, each containing a list of values.")
        if kind == "append_row" and not isinstance(op["values"], list):
            raise ValueError("Supply a list of values for the new row.")
        if kind == "pages" and not isinstance(op["order"], list):
            raise ValueError("Supply a list of page numbers.")
        if "frames" in op:
            validate_frames(op, ext)
        elif kind == "slide":
            layout = op.get("layout", "chart" if "series" in op else "image" if "asset" in op else "brief")
            if layout == "chart" and not {"categories", "series"} <= op.keys():
                raise ValueError("A chart slide requires points or categories and series.")
            if layout != "chart" and op.keys() & {"series", "categories", "chart_type", "series_colors"}:
                raise ValueError("Select a chart layout for chart data.")
            if (layout == "image") != ("asset" in op):
                raise ValueError("An image requires an image layout and an attached asset.")
        if "series" in op and (
            not isinstance(op["series"], list)
            or not all(isinstance(s, dict) and s.keys() == {"name", "values"} for s in op["series"])
        ):
            raise ValueError("Each series requires a name and a list of values.")
