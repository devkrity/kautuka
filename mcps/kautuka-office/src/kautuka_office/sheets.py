"""Native XLSX creation and package-preserving table edits."""

import io
import math
import posixpath
import re
import unicodedata
import zipfile
from copy import deepcopy
from collections import defaultdict
from itertools import islice

from lxml import etree as ET
import xlsxwriter
from xlsxwriter.image import Image as ExcelImage
from xlsxwriter.utility import xl_col_to_name, xl_cell_to_rowcol

from .operations import SHEET_FIELDS
from .themes import relative_luminance

S = "{http://schemas.openxmlformats.org/spreadsheetml/2006/main}"
C = "{http://schemas.openxmlformats.org/drawingml/2006/chart}"
R = "{http://schemas.openxmlformats.org/officeDocument/2006/relationships}"
XDR = "{http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing}"
A1 = re.compile(r"\$?([A-Z]{1,3})\$?([1-9][0-9]{0,6})$")
SHEET_PREFIX = r"(?:(?:'(?:[^']|'')+'|[\w.]+)!)?"
CELL_TOKEN = r"\$?[A-Z]{1,3}\$?[1-9]\d{0,6}"
CELL_REF = re.compile(rf"({SHEET_PREFIX})({CELL_TOKEN})", re.I)
AGG = re.compile(
    rf"(SUM|COUNT|MIN|MAX|AVERAGE)\(({SHEET_PREFIX})({CELL_TOKEN}:{CELL_TOKEN})\)", re.I
)
STRUCTURED = re.compile(r"(SUM|COUNT|MIN|MAX|AVERAGE)\(([\w.]+)\[([^\[\]]+)\]\)", re.I)
ARG = rf"(?:{SHEET_PREFIX}{CELL_TOKEN}|[-+]?\d+(?:\.\d+)?)"
BINARY = re.compile(rf"({ARG})\s*([+*/-])\s*({ARG})", re.I)
# Validate every argument before tokenizing. A quoted worksheet name can contain commas.
MINMAX = re.compile(rf"(MIN|MAX)\(\s*({ARG}(?:\s*,\s*{ARG}){{1,254}})\s*\)", re.I)
ARG_TOKEN = re.compile(ARG, re.I)
MAX_CELLS = 100_000


def coords(address):
    if not isinstance(address, str) or not A1.fullmatch(address):
        raise ValueError("Expected an A1 cell address")
    row, col = xl_cell_to_rowcol(address)
    if row >= 1048576 or col >= 16384:
        raise ValueError("Cell is outside the Excel grid")
    return row + 1, col


def rectangle(ref):
    ends = ref.split(":")
    if len(ends) > 2:
        raise ValueError("Expected a single rectangular range")
    top, left = coords(ends[0])
    bottom, right = coords(ends[-1])
    if bottom < top or right < left:
        raise ValueError("Reversed cell range")
    return top, left, bottom, right


def address(row, col):
    return f"{xl_col_to_name(col)}{row}"


def check_value(value):
    if value is None or isinstance(value, bool):
        return
    if (
        isinstance(value, str)
        and len(value) <= 32767
        and not re.search(r"[\x00-\x08\x0b\x0c\x0e-\x1f]", value)
    ):
        return
    if type(value) is int and len(str(abs(value)).rstrip("0")) > 15:
        raise ValueError(
            "Use text to preserve integers with more than 15 significant digits"
        )
    if isinstance(value, (int, float)) and abs(value) <= 1e308 and math.isfinite(value):
        return
    if (
        isinstance(value, dict)
        and set(value) == {"formula"}
        and isinstance(value["formula"], str)
    ):
        if len(value["formula"]) <= 256 and value["formula"].startswith("="):
            return
    raise ValueError("Invalid cell value or formula")


def check_rows(rows, width):
    if not isinstance(rows, list) or not rows or len(rows) * width > MAX_CELLS:
        raise ValueError("Provide a bounded nonempty list of rows")
    for row in rows:
        if not isinstance(row, list) or len(row) != width:
            raise ValueError("Every row must match the table width")
        for value in row:
            check_value(value)


def contrasting_text(accent):
    return "#000000" if relative_luminance(accent) > 0.179 else "#FFFFFF"


CHART_KEYS = {"series_colors", "type", "category", "series", "title", "position", "width", "height"}
IMAGE_KEYS = {"position", "width", "height", "description"}


def make_chart(book, ws, chart_spec, headers, rows, title, theme):
    accent = "#" + theme.get("accent", "176B68").lstrip("#")
    ink = "#" + theme.get("foreground", "163336").lstrip("#")
    background = "#" + theme.get("background", "FFFFFF").lstrip("#")
    font = theme.get("font", "Aptos")
    kind = chart_spec.get("type", "column")
    if kind not in ("column", "bar", "line") or not chart_spec.get("series"):
        raise ValueError("Specify a supported chart and at least one series")
    if chart_spec.get("category") not in headers:
        raise ValueError("Chart category must match a worksheet column header")
    series_headers = chart_spec["series"]
    if not isinstance(series_headers, list) or any(header not in headers for header in series_headers):
        raise ValueError("Chart series must be a flat list of worksheet column header names")
    chart = book.add_chart({"type": kind})
    cat = headers.index(chart_spec["category"])
    for k, header in enumerate(series_headers):
        val = headers.index(header)
        if any(isinstance(r[val], (bool, str)) for r in rows):
            raise ValueError("Chart values must be numeric")
        series = {
            "name": [ws.name, 4, val],
            "categories": [ws.name, 5, cat, 4 + len(rows), cat],
            "values": [ws.name, 5, val, 4 + len(rows), val],
        }
        if "series_colors" in chart_spec:
            from .themes import component_color
            color = component_color(theme, chart_spec["series_colors"][k])
            series["line" if kind == "line" else "fill"] = {"color": "#"+color}
        elif k == 0:
            series["line" if kind == "line" else "fill"] = {"color": accent}
        chart.add_series(series)
    chart.set_title(
        {
            "name": chart_spec.get("title", title),
            "name_font": {"name": font, "size": 14, "color": ink},
        }
    )
    chart.set_chartarea({"fill": {"color": background}, "border": {"none": True}})
    chart.set_legend(
        {"none": True}
        if len(series_headers) == 1
        else {"position": "bottom", "font": {"name": font}}
    )
    chart.set_y_axis(
        {
            "major_gridlines": {"visible": True, "line": {"color": "#D6DDDF"}},
            "num_font": {"name": font, "color": ink},
        }
    )
    chart.set_x_axis({"num_font": {"name": font, "color": ink}})
    return chart


def insert_objects(book, ws, op, charts, title, widths, heights, title_end, theme):
    # Excel's normal grid uses 7 pixels per character plus 5 pixels of padding.
    # Row heights are points. XlsxWriter anchors both charts and images at 96 DPI.
    col_pixels = [round(w * 7) + 5 for w in widths]
    row_pixels = [int(h * 4 / 3) for h in heights]

    def offset(index, dimensions, default):
        return sum(dimensions[:index]) + max(0, index - len(dimensions)) * default

    header_width = offset(title_end + 1, col_pixels, 64)
    table_width = sum(col_pixels)
    table_bottom = sum(row_pixels)
    occupied = [
        (0, 0, header_width, row_pixels[0]),
        (0, row_pixels[0], table_width, table_bottom),
    ]
    objects = [("chart", spec) for spec in charts]
    if "image" in op:
        objects.append(("image", op["image"]))
    for kind, spec in objects:
        is_chart = kind == "chart"
        allowed = CHART_KEYS if is_chart else IMAGE_KEYS
        if not isinstance(spec, dict) or set(spec) - allowed:
            raise ValueError("Unknown chart or image options")
        width = spec.get("width", 480 if is_chart else 192)
        height = spec.get("height", 288 if is_chart else 128)
        if (
            type(width) != int
            or type(height) != int
            or not (320 if is_chart else 24) <= width <= 960
            or not (180 if is_chart else 24) <= height <= 640
        ):
            raise ValueError(
                "Chart sizes are 320-960 x 180-640 pixels; image boxes are 24-960 x 24-640"
            )
        position = spec.get("position", "beside")
        automatic = position in ("beside", "below")
        if position == "beside":
            row, col = 4, max(2, len(widths) - 1) + 2
        elif position == "below":
            row, col = len(heights) + 1, 0
        else:
            first, col = coords(position)
            row = first - 1
            if row > len(heights) + 128 or col > len(widths) + 36:
                raise ValueError(
                    "Place objects within 128 rows or 36 columns of the report"
                )
        left = offset(col, col_pixels, 64)
        start = offset(row, row_pixels, 20)
        top = start
        while True:
            collisions = [
                b
                for l, t, r, b in occupied
                if left < r and left + width > l and top < b and top + height > t
            ]
            if not collisions:
                break
            if not automatic:
                raise ValueError(
                    f"Object at {position} overlaps report data or another object"
                )
            top = max(collisions) + 16
        options = {"y_offset": top - start}
        if "charts" in op or "image" in op or "position" in spec:
            options["object_position"] = 2
        if is_chart:
            chart = make_chart(book, ws, spec, op["headers"], op["rows"], title, theme)
            chart.set_size({"width": width, "height": height})
            result = ws.insert_chart(row, col, chart, options)
        else:
            img = ExcelImage(io.BytesIO(op["asset"]))
            if (
                img.image_type not in ("PNG", "JPEG")
                or img.width * img.height > 16_000_000
            ):
                raise ValueError("Use a PNG or JPEG under 16 megapixels")
            original_w = img.width * 96 / img.x_dpi
            original_h = img.height * 96 / img.y_dpi
            scale = min(width / original_w, height / original_h)
            options.update(
                image_data=io.BytesIO(op["asset"]),
                x_scale=scale,
                y_scale=scale,
                description=spec.get("description", "Supplied image"),
            )
            result = ws.insert_image(
                row, col, "image." + img.image_type.lower(), options
            )
        if result != 0:
            raise ValueError("Cannot position object in worksheet")
        occupied.append((left, top, left + width, top + height))


def table_names(operations):
    """Reserve explicit names workbook-wide before assigning the usual DataN defaults."""
    used = set()
    for op in operations:
        if "table" not in op:
            continue
        name = op["table"]
        if not isinstance(name, str) or len(name) > 255 or not re.fullmatch(r"(?:[^\W\d]|\\)[\w.]*", name):
            raise ValueError("Use an Excel table name beginning with a letter, underscore or backslash (up to 255 characters).")
        a1 = re.fullmatch(r"([A-Za-z]{1,3})([1-9][0-9]{0,6})", name)
        if a1:
            row, col = xl_cell_to_rowcol(name.upper())
            if row < 1048576 and col < 16384:
                raise ValueError("An Excel table name cannot be a cell reference.")
        if re.fullmatch(r"[RC]|R[0-9]*C[0-9]*", name, re.I):
            raise ValueError("An Excel table name cannot be an R1C1 reference.")
        if name.casefold() in used:
            raise ValueError("Supply distinct Excel table names across the workbook.")
        used.add(name.casefold())

    names = []
    for i, op in enumerate(operations, 1):
        if "table" in op:
            names.append(op["table"])
            continue
        while f"data{i}" in used:
            i += 1
        names.append(f"Data{i}")
        used.add(names[-1].casefold())
    return names


def create(operations, theme):
    output = io.BytesIO()
    book = xlsxwriter.Workbook(
        output,
        {"in_memory": True, "strings_to_urls": False, "strings_to_formulas": False},
    )
    accent = "#" + theme.get("accent", "176B68").lstrip("#")
    ink = "#" + theme.get("foreground", "163336").lstrip("#")
    background = "#" + theme.get("background", "FFFFFF").lstrip("#")
    font = theme.get("font", "Aptos")
    on_accent = contrasting_text(accent)
    title_format = book.add_format(
        {
            "font_name": font,
            "font_size": 22,
            "indent": 1,
            "bold": True,
            "font_color": on_accent,
            "bg_color": accent,
            "valign": "vcenter",
            "text_wrap": True,
        }
    )
    header_format = book.add_format(
        {
            "font_name": font,
            "font_color": on_accent,
            "bg_color": accent,
            "bold": True,
            "valign": "vcenter",
            "text_wrap": True,
        }
    )
    if any(
        "charts" in op
        or "image" in op
        or isinstance(op.get("chart"), dict)
        and "position" in op["chart"]
        for op in operations
    ):
        book.set_custom_property("KautukaOfficeReportLayout", "1")
    all_cells = 0
    for table_name, op in zip(table_names(operations), operations):
        if op.get("op") != "sheet":
            raise ValueError("New workbook requires sheet operations")
        headers, rows = op["headers"], op["rows"]
        if (
            not isinstance(headers, list)
            or not 1 <= len(headers) <= 128
            or not all(
                isinstance(h, str) and 0 < len(h.strip()) <= 255 for h in headers
            )
            or len({h.casefold() for h in headers}) != len(headers)
        ):
            raise ValueError("Provide distinct, nonempty table headers")
        check_rows(rows, len(headers))
        all_cells += len(rows) * len(headers)
        if all_cells > MAX_CELLS:
            raise ValueError("Workbook exceeds cell limit")
        if not isinstance(op["sheet"], str) or not op["sheet"].strip():
            raise ValueError("Provide a sheet name")
        ws = book.add_worksheet(op["sheet"])
        ws.hide_gridlines(2)
        ws.set_tab_color(accent)
        ws.freeze_panes(5, 0)
        title = op.get("title", ws.name)
        if not isinstance(title, str) or not title.strip() or len(title) > 180:
            raise ValueError("Use a short sheet title")
        chart_specs = op.get("charts", [op["chart"]] if "chart" in op else [])
        if (
            ("charts" in op and "chart" in op)
            or not isinstance(chart_specs, list)
            or len(chart_specs) > 6
        ):
            raise ValueError("Use chart or a list of up to six charts")
        if ("asset" in op) != ("image" in op):
            raise ValueError(
                "An inserted image requires a supplied attachment and image placement"
            )
        end_col = max(2, len(headers) - 1)
        title_end = end_col + (8 if chart_specs else 0)
        ws.merge_range(0, 0, 0, title_end, "", title_format)
        ws.write_string(0, 0, title, title_format)
        heights = [
            max(40, 30 * math.ceil(len(title) / 34)),
            15,
            15,
            15,
            max(26, 16 * math.ceil(max(map(len, headers)) / 30)),
        ]
        ws.set_row(0, heights[0])
        ws.set_row(4, heights[4])
        column_options = []
        widths = []
        formats = op.get("formats", {})
        totals = op.get("totals", [])
        if any(h not in headers for h in [*formats, *totals]):
            raise ValueError("Unknown format or total column")
        for col, header in enumerate(headers):
            fmt = {
                "font_name": font,
                "font_color": ink,
                "valign": "vcenter",
                "text_wrap": True,
            }
            if background.upper() != "#FFFFFF":
                fmt["bg_color"] = background
            if header in formats:
                fmt["num_format"] = formats[header]
            style = book.add_format(fmt)
            width = min(
                40,
                max(
                    16,
                    len(header) + (9 if header in totals else 4),
                    *(min(40, len(str(r[col])) + 3) for r in rows),
                ),
            )
            widths.append(width)
            ws.set_column(col, col, width, style)
            column_options.append(
                {"header": header, "header_format": header_format, "format": style}
            )
        if (
            ws.add_table(
                4,
                0,
                4 + len(rows),
                len(headers) - 1,
                {
                    "name": table_name,
                    "columns": column_options,
                    "style": "Table Style Light 1",
                },
            )
            != 0
        ):
            raise ValueError("Could not create Excel table")
        for i, row in enumerate(rows, 5):
            lines = max(
                (
                    sum(
                        max(1, math.ceil(len(s) / max(1, w - 2))) for s in v.split("\n")
                    )
                    for v, w in zip(row, widths)
                    if isinstance(v, str)
                ),
                default=1,
            )
            if lines > 25:
                raise ValueError("Text exceeds readable Excel row height")
            heights.append(max(21, 16 * lines))
            ws.set_row(i, heights[-1])
            for j, value in enumerate(row):
                if isinstance(value, dict):
                    ws.write_formula(i, j, value["formula"])
                elif isinstance(value, str):
                    ws.write_string(i, j, value)
                else:
                    ws.write(i, j, value)
        for header in totals:
            col = headers.index(header)
            label = book.add_format(
                {
                    "font_name": font,
                    "bold": True,
                    "font_color": ink,
                    "font_size": 10,
                    "valign": "bottom",
                }
            )
            number = book.add_format(
                {
                    "font_name": font,
                    "bold": True,
                    "font_color": ink,
                    "font_size": 16,
                    "align": "left",
                    "num_format": formats.get(header, "General"),
                }
            )
            if background.upper() != "#FFFFFF":
                label.set_bg_color(background)
                number.set_bg_color(background)
            ws.write_string(1, col, f"Total {header}", label)
            ws.write_formula(
                2, col, f"=SUM({address(6, col)}:{address(5 + len(rows), col)})", number
            )
            heights[1:3] = [25, 26]
            ws.set_row(1, 25)
            ws.set_row(2, 26)
        if chart_specs or "image" in op:
            insert_objects(
                book, ws, op, chart_specs, title, widths, heights, title_end, theme
            )
        ws.set_landscape()
        ws.fit_to_pages(1, 0)
    book.close()
    return output.getvalue()


class Package:
    def __init__(self, data):
        with zipfile.ZipFile(io.BytesIO(data)) as archive:
            infos = archive.infolist()
            if (
                len(infos) > 4096
                or sum(i.file_size for i in infos) > 32 * 1024 * 1024
                or len({i.filename for i in infos}) != len(infos)
            ):
                raise ValueError(
                    "Workbook exceeds package limits or has duplicate parts"
                )
            self.parts = {i.filename: archive.read(i) for i in infos}
        self.trees = {}
        self.dirty = set()
        self.work_remaining = 2_000_000
        self.touched = defaultdict(set)
        self.resized_refs = set()
        self.merged_ends = {}
        self.widths = {}
        self.wrap_styles = {}
        book = self.xml("xl/workbook.xml")
        rels = self.relationships("xl/workbook.xml")
        self.sheets = {
            s.get("name"): rels[s.get(R + "id")]
            for s in book.findall(S + "sheets/" + S + "sheet")
        }
        shared = (
            self.xml("xl/sharedStrings.xml")
            if "xl/sharedStrings.xml" in self.parts
            else []
        )
        self.strings = ["".join(t.text or "" for t in e.iter(S + "t")) for e in shared]

    def spend(self, amount):
        self.work_remaining -= amount
        if self.work_remaining < 0:
            raise ValueError("Workbook exceeds processing budget")

    def xml(self, path):
        if path not in self.trees:
            root = ET.fromstring(
                self.parts[path], ET.XMLParser(resolve_entities=False, no_network=True)
            )
            if root.getroottree().docinfo.doctype:
                raise ValueError("XML document types are unsupported")
            self.trees[path] = root
        return self.trees[path]

    def relationships(self, path):
        base, file = posixpath.split(path)
        rp = posixpath.join(base, "_rels", file + ".rels")
        if rp not in self.parts:
            return {}
        return {
            r.get("Id"): posixpath.normpath(
                posixpath.join(base, r.get("Target"))
            ).lstrip("/")
            for r in self.xml(rp)
            if r.get("TargetMode") != "External"
        }

    def tables(self, path):
        rels = self.relationships(path)
        return [
            rels[e.get(R + "id")]
            for e in self.xml(path).findall(S + "tableParts/" + S + "tablePart")
        ]

    def value(self, cell):
        if cell is None:
            return None
        v = cell.findtext(S + "v")
        kind = cell.get("t", "n")
        if kind == "s":
            return self.strings[int(v)]
        if kind == "inlineStr":
            return "".join(t.text or "" for t in cell.iter(S + "t"))
        if v is None or (kind == "n" and v == ""):
            return None
        if kind == "n":
            return float(v) if any(c in v for c in ".Ee") else int(v)
        return v == "1" if kind == "b" else v

    def cells(self, path):
        return {c.get("r"): c for c in self.xml(path).iter(S + "c")}

    def save(self):
        out = io.BytesIO()
        with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as archive:
            for path, data in self.parts.items():
                archive.writestr(
                    path,
                    (
                        ET.tostring(
                            self.xml(path),
                            encoding="UTF-8",
                            xml_declaration=True,
                            standalone=True,
                        )
                        if path in self.dirty
                        else data
                    ),
                )
        return out.getvalue()


def inspect(source):
    pkg = Package(source)
    sheets = []
    for name, path in list(pkg.sheets.items())[:30]:
        cells = pkg.cells(path)
        sample = []
        for key, c in islice(cells.items(), 100):
            v = pkg.value(c)
            formula = c.findtext(S + "f")
            sample.append(
                {
                    "cell": key,
                    "value": v[:160] if isinstance(v, str) else v,
                    **({"formula": "=" + formula[:180]} if formula else {}),
                }
            )
        sheets.append(
            {
                "sheet": name,
                "tables": [
                    {
                        "name": pkg.xml(t).get("displayName"),
                        "ref": pkg.xml(t).get("ref"),
                        "headers": [
                            column.get("name", "")[:160]
                            for column in pkg.xml(t).findall(
                                S + "tableColumns/" + S + "tableColumn"
                            )[:128]
                        ],
                    }
                    for t in pkg.tables(path)[:30]
                ],
                "sample": sample,
                "cell_count": len(cells),
            }
        )
    charts = []
    for part in pkg.parts:
        if len(charts) >= 30:
            break
        if re.fullmatch(r"xl/charts/[^/]+\.xml", part):
            chart = pkg.xml(part)
            charts.append(
                {
                    "part": part,
                    "sources": [
                        (f.text or "")[:180] for f in islice(chart.iter(C + "f"), 40)
                    ],
                }
            )
    return {"sheets": sheets, "charts": charts, "sheet_count": len(pkg.sheets)}


def fit_edited_text(pkg, sheet, cell, value):
    if not isinstance(value, str):
        return
    key = cell.get("r")
    _, col = coords(key)
    if sheet not in pkg.merged_ends:
        pkg.merged_ends[sheet] = {
            m.get("ref").split(":")[0]: rectangle(m.get("ref"))[3]
            for m in sheet.iter(S + "mergeCell")
        }
    end = pkg.merged_ends[sheet].get(key, col)
    layout = (sheet, col, end)
    if layout not in pkg.widths:
        fmt = sheet.find(S + "sheetFormatPr")
        default = float(fmt.get("defaultColWidth", "8.43")) if fmt is not None else 8.43
        width = default * (end - col + 1)
        column_style = None
        columns = sheet.findall(S + "cols/" + S + "col")
        pkg.spend(len(columns))
        for column in columns:
            first, last = int(column.get("min")) - 1, int(column.get("max")) - 1
            overlap = min(end, last) - max(col, first) + 1
            if overlap > 0:
                width += overlap * (float(column.get("width", default)) - default)
            if first <= col <= last:
                column_style = column.get("style")
        pkg.widths[layout] = width, column_style
    width, column_style = pkg.widths[layout]
    styles = pkg.xml("xl/styles.xml")
    xfs = styles.find(S + "cellXfs")
    target_row = cell.getparent()
    base = int(cell.get("s", target_row.get("s", column_style or "0")))
    xf = xfs[base]
    font = styles.find(S + "fonts")[int(xf.get("fontId", "0"))]
    size_node = font.find(S + "sz")
    size = float(size_node.get("val")) if size_node is not None else 11
    width *= 11 / max(1, size)

    def char_width(text):
        return sum(
            (
                0
                if unicodedata.combining(c)
                else (2 if unicodedata.east_asian_width(c) in ("W", "F") else 1)
            )
            for c in text
        )

    lines = sum(
        max(1, math.ceil(char_width(line) / max(1, width - 2)))
        for line in value.split("\n")
    )
    if lines <= 1:
        return
    height = max(float(target_row.get("ht", "15")), lines * (size * 1.35 + 2))
    if height > 409:
        raise ValueError("Text would exceed readable Excel cell height")
    align = xf.find(S + "alignment")
    if align is None or align.get("wrapText") not in ("1", "true"):
        if base not in pkg.wrap_styles:
            if len(xfs) >= 64000:
                raise ValueError("Cell style limit")
            clone = deepcopy(xf)
            align = clone.find(S + "alignment")
            if align is None:
                align = ET.Element(S + "alignment")
                clone.insert(0, align)
            align.set("wrapText", "1")
            clone.set("applyAlignment", "1")
            pkg.wrap_styles[base] = len(xfs)
            xfs.append(clone)
            xfs.set("count", str(len(xfs)))
            pkg.dirty.add("xl/styles.xml")
        cell.set("s", str(pkg.wrap_styles[base]))
    target_row.set("ht", str(height))
    target_row.set("customHeight", "1")


def set_value(cell, value):
    check_value(value)
    for child in list(cell):
        if child.tag not in (S + "f", S + "v", S + "is"):
            raise ValueError("Cannot replace a cell with unsupported metadata")
        cell.remove(child)
    cell.attrib.pop("t", None)
    if value is None:
        return
    if isinstance(value, dict):
        ET.SubElement(cell, S + "f").text = value["formula"][1:]
        ET.SubElement(cell, S + "v")
    elif isinstance(value, str):
        cell.set("t", "inlineStr")
        t = ET.SubElement(ET.SubElement(cell, S + "is"), S + "t")
        t.set("{http://www.w3.org/XML/1998/namespace}space", "preserve")
        t.text = value
    else:
        if isinstance(value, bool):
            cell.set("t", "b")
            value = int(value)
        ET.SubElement(cell, S + "v").text = str(value)


def index_cell(data, rows, cells, row, col):
    key = address(row, col)
    if key in cells:
        return cells[key]
    node = rows.get(row)
    if node is None:
        node = ET.Element(S + "row", r=str(row))
        ahead = (
            next((r for r in data if int(r.get("r")) > row), None)
            if rows and int(data[-1].get("r")) > row
            else None
        )
        if ahead is None:
            data.append(node)
        else:
            ahead.addprevious(node)
        rows[row] = node
    cell = ET.Element(S + "c", r=key)
    ahead = (
        next((c for c in node if c.tag != S + "c" or coords(c.get("r"))[1] > col), None)
        if len(node) and (node[-1].tag != S + "c" or coords(node[-1].get("r"))[1] > col)
        else None
    )
    if ahead is None:
        node.append(cell)
    else:
        ahead.addprevious(cell)
    cells[key] = cell
    return cell


def sheet_name(prefix, current, sheets):
    if not prefix:
        return current
    name = prefix[:-1]
    if name.startswith("'") and name.endswith("'"):
        name = name[1:-1].replace("''", "'")
    match = next((key for key in sheets if key.casefold() == name.casefold()), None)
    if match is None:
        raise ValueError("Unknown or external sheet reference")
    return match


def minmax_operands(expr):
    if len(expr) > 8192:
        raise ValueError("Formula exceeds the Excel length limit")
    match = MINMAX.fullmatch(expr)
    return ARG_TOKEN.findall(match[2]) if match else ()


def recalc(pkg):
    all_cells = {name: pkg.cells(path) for name, path in pkg.sheets.items()}
    pkg.spend(sum(map(len, all_cells.values())))
    columns = {}
    for name, path in pkg.sheets.items():
        for part in pkg.tables(path):
            t = pkg.xml(part)
            top, left, bottom, _ = rectangle(t.get("ref"))
            data_top = top + int(t.get("headerRowCount", "1"))
            data_end = bottom - int(t.get("totalsRowCount", "0"))
            for offset, column in enumerate(
                t.findall(S + "tableColumns/" + S + "tableColumn")
            ):
                columns[
                    t.get("displayName").casefold(), column.get("name").casefold()
                ] = (name, data_top, left + offset, data_end)
    done = {}

    def evaluate(name, key, active):
        key = key.replace("$", "").upper()
        identity = (name, key)
        if identity in done:
            return done[identity]
        cell = all_cells[name].get(key)
        if cell is not None and cell.get("t") == "e":
            raise ValueError(f"Excel error referenced at {name}!{key}")
        formula = cell.find(S + "f") if cell is not None else None
        if formula is None:
            return pkg.value(cell)
        if identity in active or len(active) > 100 or formula.attrib:
            raise ValueError("Circular, deep, shared or array formulas are unsupported")
        expr = (formula.text or "").strip()
        agg = AGG.fullmatch(expr)
        structured = STRUCTURED.fullmatch(expr)
        binary = BINARY.fullmatch(expr)
        extrema = minmax_operands(expr)
        if agg or structured:
            if agg:
                func, prefix, ref = agg.groups()
                target = sheet_name(prefix, name, all_cells)
                top, left, bottom, right = rectangle(ref.upper())
                if left != right:
                    raise ValueError("Only single-column aggregates are supported")
            else:
                func, table, header = structured.groups()
                spec = columns.get((table.casefold(), header.casefold()))
                if spec is None:
                    raise ValueError("Unknown structured table column")
                target, top, left, bottom = spec
            if bottom - top + 1 > MAX_CELLS:
                raise ValueError("Aggregate exceeds the supported range length")
            pkg.spend(bottom - top + 1)
            values = (
                evaluate(target, address(i, left), active | {identity})
                for i in range(top, bottom + 1)
            )
            nums = [v for v in values if type(v) in (int, float)]
            func = func.upper()
            if func == "AVERAGE" and not nums:
                raise ValueError("AVERAGE requires numeric data")
            result = {
                "SUM": sum,
                "COUNT": len,
                "MAX": lambda a: max(a, default=0),
                "MIN": lambda a: min(a, default=0),
                "AVERAGE": lambda a: sum(a) / len(a),
            }[func](nums)
        elif binary or extrema or CELL_REF.fullmatch(expr):

            def operand(arg):
                ref = CELL_REF.fullmatch(arg)
                if ref is None:
                    number = float(arg)
                    if not math.isfinite(number):
                        raise ValueError("Invalid number in formula")
                    return number
                coords(ref[2].upper())
                value = evaluate(
                    sheet_name(ref[1], name, all_cells), ref[2], active | {identity}
                )
                if extrema:
                    return value
                if value is None:
                    return 0
                if type(value) not in (int, float):
                    raise ValueError("Arithmetic requires numeric cells")
                return value

            if extrema:
                pkg.spend(len(extrema))
                # Excel ignores blank, text and logical references in MIN and MAX.
                values = map(operand, extrema)
                numbers = (v for v in values if type(v) in (int, float))
                fn = min if expr[:3].upper() == "MIN" else max
                result = fn(numbers, default=0)
            elif binary:
                a, operator, b = binary.groups()
                a, b = operand(a), operand(b)
                if operator == "/" and b == 0:
                    raise ValueError("Division by zero in formula")
                result = {
                    "+": lambda: a + b,
                    "-": lambda: a - b,
                    "*": lambda: a * b,
                    "/": lambda: a / b,
                }[operator]()
            else:
                result = operand(expr)
        else:
            raise ValueError(
                f"Unsupported formula at {name}!{key}. Use one arithmetic operation per cell, "
                "SUM/COUNT/AVERAGE/MIN/MAX on one column range, or MIN/MAX of separate cells."
            )
        if not math.isfinite(result):
            raise ValueError("Invalid formula result")
        if pkg.value(cell) != result or cell.get("t", "n") != "n":
            cell.attrib.pop("t", None)
            node = cell.find(S + "v")
            if node is None:
                node = ET.SubElement(cell, S + "v")
            node.text = str(result)
            pkg.dirty.add(pkg.sheets[name])
            pkg.touched[name].add(key)
        done[identity] = result
        return result

    for name, cells in all_cells.items():
        for key, cell in cells.items():
            if cell.find(S + "f") is not None:
                evaluate(name, key, set())


def resize_ref(ref, bounds, new_bottom):
    """Move a range endpoint only when it covers the complete data column."""
    top, left, bottom, right = rectangle(ref)
    header, first, last, final = bounds
    if top == header + 1 and bottom == last and first <= left <= right <= final:
        start, end = ref.split(":") if ":" in ref else (ref, ref)
        return start + ":" + re.sub(r"\d+$", str(new_bottom), end)
    if top <= last and bottom > header and left <= final and right >= first:
        raise ValueError("Partial table range cannot be resized safely")
    return ref


def refresh_charts(
    pkg, resize=None, *, references_only=False, created=False, fill_missing=None
):
    sheet_cells = {}
    affected_series = set()
    for path in pkg.parts:
        if not re.fullmatch(r"xl/charts/[^/]+\.xml", path):
            continue
        root = pkg.xml(path)
        data_changed = False
        for formula in root.iter(C + "f"):
            original = formula.text or ""
            ref_node = formula.getparent()
            series = next(
                (a for a in formula.iterancestors() if a.tag == C + "ser"), None
            )
            if fill_missing is not None:
                if series not in fill_missing or any(
                    c.tag in (C + "strCache", C + "numCache") for c in ref_node
                ):
                    continue
            if ref_node.tag not in (C + "numRef", C + "strRef") or "!" not in original:
                raise ValueError(
                    "Only native worksheet-linked numeric and text chart series are supported"
                )
            prefix, ref = original.rsplit("!", 1)
            name = (
                prefix[1:-1].replace("''", "'")
                if prefix.startswith("'") and prefix.endswith("'")
                else prefix
            )
            if name not in pkg.sheets:
                raise ValueError("External chart data source")
            if resize and name == resize[0]:
                ref = resize_ref(ref, *resize[1:])
            if resize and ref != original.rsplit("!", 1)[1]:
                series = next(
                    (a for a in formula.iterancestors() if a.tag == C + "ser"), None
                )
                if series is not None and any(
                    e.tag in (C + "dPt", C + "dLbl") for e in series.iter()
                ):
                    raise ValueError(
                        "Cannot resize series containing per-point formatting or labels"
                    )
                formula.text = prefix + "!" + ref
                pkg.resized_refs.add(formula)
                data_changed = True
                pkg.dirty.add(path)
            if references_only:
                continue
            if (
                not created
                and fill_missing is None
                and formula not in pkg.resized_refs
                and not pkg.touched[name]
            ):
                continue
            if name not in sheet_cells:
                sheet_cells[name] = pkg.cells(pkg.sheets[name])
            top, left, bottom, right = rectangle(ref)
            if left != right or bottom < top or bottom - top + 1 > MAX_CELLS:
                raise ValueError("Unsupported chart reference")
            pkg.spend(bottom - top + 1)
            if (
                not created
                and fill_missing is None
                and formula not in pkg.resized_refs
                and not any(
                    address(i, left) in pkg.touched[name]
                    for i in range(top, bottom + 1)
                )
            ):
                continue
            if series is not None:
                affected_series.add(series)
            cells = sheet_cells[name]
            values = [
                pkg.value(cells.get(address(i, left))) for i in range(top, bottom + 1)
            ]
            is_numeric = ref_node.tag == C + "numRef"
            if is_numeric and any(
                type(v) not in (int, float) and v is not None for v in values
            ):
                if ref_node.getparent().tag != C + "cat":
                    raise ValueError("Chart series contains nonnumeric data")
                is_numeric = False
                ref_node.tag = C + "strRef"
            tag = C + ("numCache" if is_numeric else "strCache")
            old = next(
                (c for c in ref_node if c.tag in (C + "numCache", C + "strCache")), None
            )
            cache = ET.Element(tag)
            if old is not None:
                for child in old:
                    if child.tag == C + "formatCode" and is_numeric:
                        cache.append(deepcopy(child))
                    elif child.tag not in (C + "ptCount", C + "pt", C + "formatCode"):
                        raise ValueError("Unsupported chart cache metadata")
            ET.SubElement(cache, C + "ptCount", val=str(len(values)))
            for i, v in enumerate(values):
                if v is not None:
                    pt = ET.SubElement(cache, C + "pt", idx=str(i))
                    ET.SubElement(pt, C + "v").text = str(v)

            def points(node):
                return [
                    (p.get("idx"), p.findtext(C + "v")) for p in node.findall(C + "pt")
                ]

            new_formula = prefix + "!" + ref
            if (
                old is not None
                and old.tag == tag
                and old.find(C + "ptCount") is not None
                and old.find(C + "ptCount").get("val") == str(len(values))
                and points(old) == points(cache)
                and original == new_formula
            ):
                continue
            if old is not None and any(
                set(p.attrib) - {"idx"} or any(c.tag != C + "v" for c in p)
                for p in old.findall(C + "pt")
            ):
                raise ValueError(
                    "Cannot regenerate individually formatted chart cache points"
                )
            if old is None:
                formula.addnext(cache)
            else:
                ref_node.replace(old, cache)
            formula.text = new_formula
            data_changed = True
            pkg.dirty.add(path)
        if data_changed and not created:
            chart = root.find(C + "chart")
            # Excel changes its inferred layout when caches appear. Preserve explicit
            # layout/overlay choices and reserve space for auto-positioned labels.
            if (
                chart is not None
                and chart.find(C + "plotArea/" + C + "layout/" + C + "manualLayout")
                is None
            ):
                for name in ("title", "legend"):
                    item = chart.find(C + name)
                    if (
                        item is None
                        or item.find(C + "overlay") is not None
                        or item.find(C + "layout") is not None
                    ):
                        continue
                    overlay = ET.Element(C + "overlay", val="0")
                    after = next(
                        (
                            child
                            for child in item
                            if child.tag in (C + "spPr", C + "txPr", C + "extLst")
                        ),
                        None,
                    )
                    if after is None:
                        item.append(overlay)
                    else:
                        after.addprevious(overlay)
    if affected_series and not created and fill_missing is None:
        # Some applications omit every chart cache and rely on Excel reading the
        # worksheet. Complete missing labels as well as values for affected series.
        refresh_charts(pkg, fill_missing=affected_series)


def clear_space_for_growth(pkg, path, cells, bounds, new_bottom):
    """Keep expanding tables clear of the workbook's charts and images."""
    drawing = pkg.xml(path).find(S + "drawing")
    if drawing is None:
        return
    part = pkg.relationships(path)[drawing.get(R + "id")]
    root = pkg.xml(part)
    _, left, bottom, right = bounds
    boxes = {}
    unbounded = False
    for anchor in root:
        if not isinstance(anchor.tag, str):
            continue
        start = anchor.find(XDR + "from")
        end = anchor.find(XDR + "to")
        if start is None:
            raise ValueError("Cannot verify table growth beside an absolute drawing")
        l, t = (int(start.findtext(XDR + axis)) for axis in ("col", "row"))
        if end is None:
            unbounded = True
            if l <= right and t < new_bottom:
                raise ValueError("Cannot verify table growth beside a fixed drawing")
            continue
        r, b = (
            int(end.findtext(XDR + axis)) + (int(end.findtext(XDR + axis + "Off")) > 0)
            for axis in ("col", "row")
        )
        boxes[anchor] = l, t, r, b

    def overlaps(a, b):
        return a[0] < b[2] and b[0] < a[2] and a[1] < b[3] and b[1] < a[3]

    affected = [
        anchor
        for anchor, box in boxes.items()
        if overlaps((left, bottom, right + 1, new_bottom), box)
    ]
    if not affected:
        return
    custom = (
        pkg.xml("docProps/custom.xml") if "docProps/custom.xml" in pkg.parts else []
    )
    if unbounded or not any(
        c.get("name") == "KautukaOfficeReportLayout" and "".join(c.itertext()) == "1"
        for c in custom
    ):
        raise ValueError("A drawing occupies the destination below the table")
    shift = new_bottom - bottom
    moved = set()
    while affected:
        anchor = affected.pop()
        if anchor in moved:
            continue
        l, t, r, b = boxes[anchor]
        if t < bottom or b + shift > 1048576:
            raise ValueError(
                "Cannot move drawings through the data table or outside the sheet"
            )
        destination = l, t + shift, r, b + shift
        pkg.spend(len(cells))
        for key, cell in cells.items():
            row, col = coords(key)
            if (
                l <= col < r
                and t + shift <= row - 1 < b + shift
                and (cell.find(S + "f") is not None or pkg.value(cell) is not None)
            ):
                raise ValueError("Moving a report drawing would cover existing data")
        moved.add(anchor)
        affected.extend(
            other
            for other, box in boxes.items()
            if other not in moved and overlaps(destination, box)
        )
    for anchor in moved:
        for side in ("from", "to"):
            marker = anchor.find(XDR + side + "/" + XDR + "row")
            marker.text = str(int(marker.text) + shift)
    pkg.dirty.add(part)


def apply_edit(pkg, op):
    name = op["sheet"]
    if name not in pkg.sheets:
        raise ValueError("Unknown worksheet. Use the exact sheet name from inspect_document.")
    path = pkg.sheets[name]
    sheet = pkg.xml(path)
    if sheet.find(S + "sheetProtection") is not None or any(
        n.attrib for n in pkg.xml("xl/workbook.xml").findall(S + "workbookProtection")
    ):
        raise ValueError("Protected workbook or sheet")
    data = sheet.find(S + "sheetData")
    cells = pkg.cells(path)
    rows = {int(r.get("r")): r for r in data.findall(S + "row")}
    pkg.spend(len(cells))
    tables = pkg.tables(path)
    merges = [rectangle(r.get("ref")) for r in sheet.iter(S + "mergeCell")]
    kind = op["op"]
    resize = None
    if kind in ("update_record", "remove_record"):
        tablepath = next(
            (t for t in tables if pkg.xml(t).get("displayName") == op["table"]), None
        )
        if not tablepath:
            raise ValueError("Unknown table. Use the table name and its worksheet from inspect_document.")
        table = pkg.xml(tablepath)
        top, left, bottom, _ = rectangle(table.get("ref"))
        headers = [
            c.get("name")
            for c in table.findall(S + "tableColumns/" + S + "tableColumn")
        ]
        if op["key"] not in headers:
            raise ValueError("Unknown key column. Use a table header in key and the matching cell value in equals.")
        if kind == "update_record" and op["column"] not in headers:
            raise ValueError("Unknown target column. Use the header of the cell to change in column.")
        key_col = left + headers.index(op["key"])
        matches = [
            i
            for i in range(top + 1, bottom - int(table.get("totalsRowCount", "0")) + 1)
            if pkg.value(cells.get(address(i, key_col))) == op["equals"]
        ]
        if len(matches) != 1:
            raise ValueError("Expected exactly one matching table record. Check the key column and the value and type of equals.")
        if kind == "update_record":
            op = {
                "op": "set_cell",
                "cell": address(matches[0], left + headers.index(op["column"])),
                "value": op["value"],
            }
        else:
            op = {
                "op": "remove_rows",
                "table": op["table"],
                "index": matches[0] - top,
                "count": 1,
            }
        kind = op["op"]
    if kind == "set_cell":
        row, col = coords(op["cell"])
        if any(
            t <= row <= b and l <= col <= r and (row, col) != (t, l)
            for t, l, b, r in merges
        ):
            raise ValueError("Select the leading cell of a merged area")
        for t in tables:
            top, left, bottom, right = rectangle(pkg.xml(t).get("ref"))
            if left <= col <= right and (
                row == top
                or (row == bottom and pkg.xml(t).get("totalsRowCount", "0") != "0")
            ):
                raise ValueError(
                    "Table header and totals row replacement is unsupported"
                )
        for f in sheet.iter(S + "f"):
            if "ref" in f.attrib:
                ft, fl, fb, fr = rectangle(f.get("ref"))
                if ft <= row <= fb and fl <= col <= fr:
                    raise ValueError("Cannot edit a shared or array formula range")
        cell = index_cell(data, rows, cells, row, col)
        if set(cell.attrib) - {"r", "t", "s"}:
            raise ValueError("Cannot replace a cell with extended metadata")
        if (
            cell.find(S + "f") is not None
            and isinstance(op["value"], str)
            and op["value"].lstrip().startswith("=")
        ):
            raise ValueError(
                'Replacing a live formula with formula-like text would disable calculation. Use {"formula":"=SUM(B2:B4)"} to calculate or {"text":"=SUM(B2:B4)"} to deliberately store literal text.'
            )
        value = op["value"]
        if (
            isinstance(value, dict)
            and set(value) == {"text"}
            and isinstance(value["text"], str)
        ):
            value = value["text"]
        set_value(cell, value)
        fit_edited_text(pkg, sheet, cell, value)
        pkg.touched[name].add(address(row, col))
    elif kind in ("append_rows", "remove_rows", "remove_last_rows"):
        tablepath = next(
            (t for t in tables if pkg.xml(t).get("displayName") == op["table"]), None
        )
        if not tablepath:
            raise ValueError("Unknown table. Use the table name and its worksheet from inspect_document.")
        table = pkg.xml(tablepath)
        bounds = rectangle(table.get("ref"))
        top, left, bottom, right = bounds
        if (bottom - top) * (right - left + 1) > MAX_CELLS:
            raise ValueError("Table exceeds supported size")
        for other_path in tables:
            if other_path != tablepath:
                ot, ol, ob, orr = rectangle(pkg.xml(other_path).get("ref"))
                if ot <= bottom and ob >= top and ol <= right and orr >= left:
                    raise ValueError("Overlapping table definitions cannot be edited")
        if (
            table.get("totalsRowCount", "0") != "0"
            or table.get("tableType", "worksheet") != "worksheet"
            or any(
                c.tag
                in (S + "calculatedColumnFormula", S + "sortState", S + "filterColumn")
                for c in table.iter()
            )
        ):
            raise ValueError(
                "Filtered, sorted, calculated or totals-row tables cannot be resized"
            )
        if kind == "append_rows":
            records = op["rows"]
            check_rows(records, right - left + 1)
            new_bottom = bottom + len(records)
            clear_space_for_growth(pkg, path, cells, bounds, new_bottom)
            if new_bottom > 1048576:
                raise ValueError("Table would exceed the sheet")
            for t in tables:
                if t == tablepath:
                    continue
                other = rectangle(pkg.xml(t).get("ref"))
                if (
                    bottom < other[2]
                    and other[0] <= new_bottom
                    and left <= other[3]
                    and other[1] <= right
                ):
                    raise ValueError("Another table occupies the destination")
            if any(
                bottom < b and t <= new_bottom and left <= r and l <= right
                for t, l, b, r in merges
            ):
                raise ValueError("Merged cells occupy the destination")
            for n, record in enumerate(records, bottom + 1):
                new_row = n not in rows
                for col, value in enumerate(record, left):
                    old = cells.get(address(n, col))
                    if old is not None and len(old):
                        raise ValueError("Cells below the table are occupied")
                    cell = index_cell(data, rows, cells, n, col)
                    if new_row and col == left and bottom in rows:
                        for attr in ("ht", "customHeight"):
                            if attr in rows[bottom].attrib:
                                rows[n].set(attr, rows[bottom].get(attr))
                    template = cells.get(address(bottom, col))
                    if old is None and template is not None and "s" in template.attrib:
                        cell.set("s", template.get("s"))
                    set_value(cell, value)
                    fit_edited_text(pkg, sheet, cell, value)
                    pkg.touched[name].add(address(n, col))
        else:
            count = op["count"]
            if type(count) != int or not 1 <= count < bottom - top:
                raise ValueError("Leave at least one data row")
            new_bottom = bottom - count
            if kind == "remove_rows":
                index = op["index"]
                if type(index) != int or not 1 <= index <= bottom - top - count + 1:
                    raise ValueError("Invalid one-based table row index")
                first = top + index
                if first <= new_bottom:
                    if any(
                        c.tag
                        in (
                            S + "hyperlinks",
                            S + "legacyDrawing",
                            S + "conditionalFormatting",
                            S + "dataValidations",
                        )
                        for c in sheet
                    ):
                        raise ValueError(
                            "Cannot move table records with linked annotations or range rules"
                        )
                    for n in range(first, new_bottom + 1):
                        for col in range(left, right + 1):
                            pkg.touched[name].add(address(n, col))
                            src = cells.get(address(n + count, col))
                            dst = index_cell(data, rows, cells, n, col)
                            if src is None:
                                set_value(dst, None)
                            else:
                                if src.find(S + "f") is not None:
                                    raise ValueError(
                                        "Moving formula-bearing table records is unsupported"
                                    )
                                copy = deepcopy(src)
                                copy.set("r", address(n, col))
                                dst.getparent().replace(dst, copy)
                                cells[address(n, col)] = copy
            # Removed records must not retain annotations tied to their old positions.
            if any(c.tag in (S + "hyperlinks", S + "legacyDrawing") for c in sheet):
                raise ValueError("Cannot remove table records with links or comments")
            for n in range(new_bottom + 1, bottom + 1):
                for col in range(left, right + 1):
                    cell = cells.get(address(n, col))
                    if cell is not None:
                        set_value(cell, None)
                        pkg.touched[name].add(address(n, col))
        ref = address(top, left) + ":" + address(new_bottom, right)
        table.set("ref", ref)
        filter_node = table.find(S + "autoFilter")
        if filter_node is not None:
            filter_node.set("ref", ref)
        pkg.dirty.add(tablepath)
        for sheet_key, sheet_path in pkg.sheets.items():
            for f in pkg.xml(sheet_path).iter(S + "f"):
                expr = (f.text or "").strip()
                match = AGG.fullmatch(expr)
                if match:
                    func, prefix, old = match.groups()
                    if sheet_name(prefix, sheet_key, pkg.sheets) == name:
                        adjusted = resize_ref(old.upper(), bounds, new_bottom)
                        if old.upper() != adjusted:
                            f.text = f"{func}({prefix}{adjusted})"
                            pkg.dirty.add(sheet_path)
                elif kind in (
                    "remove_rows",
                    "remove_last_rows",
                ) and not STRUCTURED.fullmatch(expr):
                    binary = BINARY.fullmatch(expr)
                    operands = (
                        (binary[1], binary[3]) if binary else minmax_operands(expr) or (expr,)
                    )
                    for operand in operands:
                        cell_ref = CELL_REF.fullmatch(operand)
                        if (
                            cell_ref
                            and sheet_name(cell_ref[1], sheet_key, pkg.sheets) == name
                        ):
                            fr, fc = coords(cell_ref[2].upper())
                            first_affected = (
                                top + op["index"]
                                if kind == "remove_rows"
                                else new_bottom + 1
                            )
                            if first_affected <= fr <= bottom and left <= fc <= right:
                                raise ValueError(
                                    "Cannot move or delete records referenced by positional formulas"
                                )
        resize = name, bounds, new_bottom
    else:
        raise ValueError("Unknown spreadsheet operation")
    dimension = sheet.find(S + "dimension")
    if dimension is not None:
        # Some producers omit a range when a worksheet has only one cell.
        top, left, bottom, right = rectangle(dimension.get("ref"))
        if kind == "set_cell":
            top, left, bottom, right = (
                min(top, row),
                min(left, col),
                max(bottom, row),
                max(right, col),
            )
        elif kind == "append_rows":
            bottom = max(bottom, new_bottom)
        dimension.set("ref", address(top, left) + ":" + address(bottom, right))
    pkg.dirty.add(path)
    return resize


def restyle(pkg, theme):
    """Apply a new palette to style and DrawingML parts without replacing cell content."""
    draw = "{http://schemas.openxmlformats.org/drawingml/2006/main}"
    accent, ink, paper = (
        theme[k].lstrip("#").upper() for k in ("accent", "foreground", "background")
    )
    on_accent = contrasting_text("#" + accent)[1:]
    old_accents = set()
    for path in pkg.sheets.values():
        tab = pkg.xml(path).find(S + "sheetPr/" + S + "tabColor")
        if tab is not None:
            if tab.get("rgb"):
                old_accents.add(tab.get("rgb")[-6:].upper())
            tab.attrib.clear()
            tab.set("rgb", "FF" + accent)
            pkg.dirty.add(path)
    for path in pkg.parts:
        if not path.startswith("xl/theme/") or not path.endswith(".xml"):
            continue
        root = pkg.xml(path)
        scheme = root.find(".//" + draw + "clrScheme")
        if scheme is not None:
            for role, color in (("accent1", accent), ("dk1", ink), ("lt1", paper)):
                container = scheme.find(draw + role)
                if container is not None and len(container):
                    node = container[0]
                    if role == "accent1":
                        old_accents.add(node.get("val", "").upper())
                    node.tag = draw + "srgbClr"
                    node.attrib.clear()
                    node.set("val", color)
        for font in root.iter(draw + "latin"):
            font.set("typeface", theme["font"])
        pkg.dirty.add(path)
    if "xl/styles.xml" in pkg.parts:
        styles = pkg.xml("xl/styles.xml")
        fonts = styles.find(S + "fonts")
        fills = styles.find(S + "fills")
        accent_fills = set()
        for i, fill in enumerate(fills if fills is not None else ()):
            fg = fill.find(S + "patternFill/" + S + "fgColor")
            if fg is not None and fg.get("rgb", "")[-6:].upper() in old_accents:
                fg.set("rgb", "FF" + accent)
                accent_fills.add(i)
        # Fonts can be shared by light and dark cells. Clone the accent-surface
        # variant only when a given style actually uses an accent fill.
        if fonts is not None:
            for font in fonts:
                name = font.find(S + "name")
                if name is not None:
                    name.set("val", theme["font"])
                color = font.find(S + "color")
                if color is not None:
                    color.attrib.clear()
                    color.set("rgb", "FF" + ink)
            accent_fonts = {}
            for xf in styles.findall(S + "cellXfs/" + S + "xf"):
                font_index = int(xf.get("fontId", "0"))
                if int(xf.get("fillId", "0")) not in accent_fills:
                    continue
                if font_index not in accent_fonts:
                    clone = deepcopy(fonts[font_index])
                    color = clone.find(S + "color")
                    if color is None:
                        color = ET.SubElement(clone, S + "color")
                    color.attrib.clear()
                    color.set("rgb", "FF" + on_accent)
                    accent_fonts[font_index] = len(fonts)
                    fonts.append(clone)
                xf.set("fontId", str(accent_fonts[font_index]))
            fonts.set("count", str(len(fonts)))
        pkg.dirty.add("xl/styles.xml")
    for path in pkg.parts:
        if re.fullmatch(r"xl/charts/[^/]+\.xml", path):
            root = pkg.xml(path)
            for latin in root.iter(draw + "latin"):
                latin.set("typeface", theme["font"])
            for rgb in root.iter(draw + "srgbClr"):
                val = rgb.get("val", "").upper()
                if val in old_accents:
                    rgb.set("val", accent)
                elif any(
                    a.tag in (draw + "defRPr", draw + "rPr")
                    for a in rgb.iterancestors()
                ):
                    rgb.set("val", ink)
                elif val == "FFFFFF":
                    rgb.set("val", paper)
            pkg.dirty.add(path)



def format_range(pkg, op, theme):
    """Clone styles once per distinct input style. Keep formulas, borders and number formats."""
    from .themes import component_color
    path = pkg.sheets.get(op["sheet"])
    if not path:
        raise ValueError("Unknown worksheet")
    if pkg.xml(path).find(S+"sheetProtection") is not None or any(
        n.attrib for n in pkg.xml("xl/workbook.xml").findall(S+"workbookProtection")
    ):
        raise ValueError("Protected workbook or sheet")
    top, left, bottom, right = rectangle(op["range"])
    pkg.spend((bottom-top+1)*(right-left+1))
    style = op["format"]
    root = pkg.xml("xl/styles.xml")
    xfs = root.find(S+"cellXfs")
    fonts = root.find(S+"fonts")
    fills = root.find(S+"fills")
    def add(parent, element):
        if len(parent) >= 64000:
            raise ValueError("Workbook style limit exceeded")
        parent.append(element)
        parent.set("count", str(len(parent)))
        return str(len(parent)-1)

    mapping = {}
    cells = pkg.cells(path)
    pkg.spend(len(cells))
    for address_key, cell in cells.items():
        row, col = coords(address_key)
        if not (top <= row <= bottom and left <= col <= right):
            continue
        original = int(cell.get("s", "0"))
        if original not in mapping:
            xf = deepcopy(xfs[original])
            if style.keys() & {"color", "font", "bold", "italic", "underline", "size"}:
                font = deepcopy(fonts[int(xf.get("fontId", "0"))])
                for key, tag in (("font","name"), ("size","sz"), ("bold","b"), ("italic","i"),
                                 ("underline","u"), ("color","color")):
                    if key not in style:
                        continue
                    for old in font.findall(S+tag):
                        font.remove(old)
                    if key == "font":
                        for old in font.findall(S+"scheme"):
                            font.remove(old)
                    if key == "color":
                        ET.SubElement(font, S+tag, rgb="FF"+component_color(theme, style[key]))
                    elif type(style[key]) is bool:
                        ET.SubElement(font, S+tag, val=("single" if style[key] else "none") if key == "underline" else str(int(style[key])))
                    else:
                        ET.SubElement(font, S+tag, val=str(style[key]))
                xf.set("fontId", add(fonts, font))
                xf.set("applyFont", "1")
            if "fill" in style:
                fill = ET.Element(S+"fill")
                pattern = ET.SubElement(fill, S+"patternFill", patternType="solid")
                ET.SubElement(pattern, S+"fgColor", rgb="FF"+component_color(theme, style["fill"]))
                xf.set("fillId", add(fills, fill))
                xf.set("applyFill", "1")
            if "align" in style:
                alignment = xf.find(S+"alignment")
                if alignment is None:
                    alignment = ET.Element(S+"alignment")
                    xf.insert(0, alignment)
                alignment.set("horizontal", style["align"])
                xf.set("applyAlignment", "1")
            mapping[original] = add(xfs, xf)
        cell.set("s", mapping[original])
    if not mapping:
        raise ValueError("No existing cells in this range")
    pkg.dirty.update({path, "xl/styles.xml"})


def render(source, operations, theme):
    if not isinstance(operations, list) or not 1 <= len(operations) <= 100:
        raise ValueError("Provide 1 to 100 spreadsheet operations")
    for index, op in enumerate(operations):
        kind = op.get("op") if isinstance(op, dict) else None
        if not isinstance(kind, str) or kind not in SHEET_FIELDS:
            raise ValueError("Unknown spreadsheet operation")
        allowed = SHEET_FIELDS[kind]
        if kind == "sheet" and "range" in op:
            raise ValueError(f"Remove range from operations[{index}]. Only format_range takes a range.")
        if op.keys() - allowed - {"op"}:
            raise ValueError(f"Unknown spreadsheet operation fields in operations[{index}]")
        # Resolve absent fields before accessing a workbook. KeyErrors during workbook
        # processing may contain worksheet data and must never be treated as schema keys.
        required = {"sheet", "headers", "rows"} if kind == "sheet" else allowed
        missing = required - op.keys()
        if missing:
            raise ValueError(f"operations[{index}] requires " + ", ".join(sorted(missing)) + ".")
    content = [op for op in operations if op["op"] != "format_range"]
    if source is None and not content:
        raise ValueError("Provide source or create a sheet before formatting")
    pkg = Package(create(content, theme) if source is None else source)
    if source is None:
        for op in operations:
            if op["op"] == "format_range":
                format_range(pkg, op, theme)
    if source is not None:
        if any(
            p.startswith(
                (
                    "_xmlsignatures/",
                    "xl/pivot",
                    "xl/externalLinks/",
                    "xl/queryTables/",
                    "xl/slicers/",
                )
            )
            or p in ("xl/vbaProject.bin", "xl/connections.xml")
            for p in pkg.parts
        ):
            raise ValueError(
                "Signed, macro, pivot, external-data workbooks are unsupported for editing"
            )
        if "xl/calcChain.xml" in pkg.parts:
            # Excel regenerates this optional dependency ordering after structural edits.
            del pkg.parts["xl/calcChain.xml"]
            for path, attr, needle in [
                ("xl/_rels/workbook.xml.rels", "Type", "/calcChain"),
                ("[Content_Types].xml", "PartName", "/xl/calcChain.xml"),
            ]:
                root = pkg.xml(path)
                for child in list(root):
                    if child.get(attr, "").endswith(needle):
                        root.remove(child)
                        pkg.dirty.add(path)
        for op in operations:
            if op["op"] == "restyle":
                for path in pkg.sheets.values():
                    if pkg.xml(path).find(S + "sheetProtection") is not None:
                        raise ValueError("Cannot restyle a protected worksheet")
                restyle(pkg, theme)
                continue
            if op["op"] == "format_range":
                format_range(pkg, op, theme)
                continue
            resize = apply_edit(pkg, op)
            if resize:
                refresh_charts(pkg, resize, references_only=True)
    recalc(pkg)
    refresh_charts(pkg, created=source is None)
    return pkg.save()
