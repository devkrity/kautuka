"""Resolve theme policy without persisting user state in the connector."""

import json
import re
from base64 import b64decode, b64encode
from io import BytesIO
from zipfile import ZipFile

DEFAULT = {"accent": "00796B", "background": "FFFFFF", "foreground": "193447", "font": "Aptos"}
MARKER = re.compile(rb"<!--kautuka-theme:([A-Za-z0-9+/=]{1,2048})-->")
PART = "docProps/core.xml"


def component_color(theme, key):
    if key in ("accent", "background", "foreground"):
        return theme[key]
    return validate({"foreground": key})["foreground"]


def check_styles(operations, enforced):
    for op in operations:
        charts = op.get("charts")
        for chart in [op, op.get("chart"), *(charts if isinstance(charts, list) else [])]:
            if isinstance(chart, dict) and "series_colors" in chart:
                if len(chart["series_colors"]) != len(chart.get("series", [])):
                    raise ValueError("Provide one series_colors entry for each series, in order.")
                for color in chart["series_colors"]:
                    if enforced and color not in ("foreground", "background", "accent"):
                        raise ValueError("Administrator theme requires a theme colour role.")
                    component_color(DEFAULT, color)
        for style in [op.get("format", {}), *op.get("frames", [])]:
            if "font" in style:
                if enforced:
                    raise ValueError("Administrator theme fixes the font.")
                validate({"font": style["font"]})
            for key in ("color", "fill"):
                if key in style and style[key] not in ("accent", "foreground", "background"):
                    if enforced:
                        raise ValueError("Administrator theme requires a theme colour role.")
                    component_color(DEFAULT, style[key])


def relative_luminance(color):
    """Linear-light sRGB luminance for a six-digit theme colour."""
    value = color.lstrip("#")
    rgb = [int(value[i:i + 2], 16) / 255 for i in (0, 2, 4)]
    linear = [v / 12.92 if v <= 0.04045 else ((v + 0.055) / 1.055) ** 2.4 for v in rgb]
    return sum(v * weight for v, weight in zip(linear, (0.2126, 0.7152, 0.0722)))


def contrasting_role(theme, backdrop):
    fill = relative_luminance(component_color(theme, backdrop))

    def contrast(role):
        ink = relative_luminance(theme[role])
        return (max(ink, fill) + 0.05) / (min(ink, fill) + 0.05)

    return max(("foreground", "background"), key=contrast)


def validate(theme):
    if not isinstance(theme, dict) or not theme or set(theme) - DEFAULT.keys():
        raise ValueError("Provide a theme with accent, foreground, background and/or font.")
    result = {}
    for key, value in theme.items():
        if key == "font":
            if not isinstance(value, str) or not re.fullmatch(r"[\w .-]{1,64}", value) or not value.strip():
                raise ValueError("Use a font family name.")
            result[key] = value.strip()
        else:
            if not isinstance(value, str) or not re.fullmatch(r"#?[0-9a-fA-F]{6}", value):
                raise ValueError(f"Use six hexadecimal digits for {key}.")
            result[key] = value.lstrip("#").upper()
    return result


def admin_theme(value):
    if not value:
        return {}
    values = value.split(",")
    if len(values) != 4:
        raise ValueError("Expected --theme ACCENT,BACKGROUND,FOREGROUND,FONT")
    return validate(dict(zip(DEFAULT, values, strict=True)))


def previous_theme(source, ext):
    if not source:
        return {}
    try:
        if ext == "pdf":
            from pypdf import PdfReader

            raw = (PdfReader(BytesIO(source)).metadata or {}).get("/KautukaTheme", "")
        else:
            with ZipFile(BytesIO(source)) as package:
                if PART not in package.namelist():
                    return {}
                marker = MARKER.search(package.read(PART))
                raw = b64decode(marker[1]) if marker else None
        if raw and len(raw) < 2048:
            return validate(json.loads(raw))
    except (TypeError, ValueError, RecursionError):
        pass  # A marker from another application is only a hint.
    return {}


def resolve(admin, enforced, supplied, prior, attachments):
    if enforced and not admin:
        raise ValueError("An enforced theme requires administrator settings.")
    if isinstance(supplied, str):
        # Some native model adapters encode a palette object as a JSON string.
        if supplied.lstrip().startswith("{") and supplied.rstrip().endswith("}"):
            if len(supplied.encode()) > 4096:
                raise ValueError("Limit a theme to 4096 bytes.")
            supplied = json.loads(supplied)
        else:
            supplied = json.loads(attachments.read(supplied, {"json"}, limit=4096))
    override = validate(supplied) if supplied is not None else {}
    if enforced and any(admin[key] != value for key, value in override.items()):
        raise ValueError("An administrator theme is enforced. Omit the theme argument to use it.")
    return DEFAULT | admin | ({} if enforced else prior) | override


def remember(data, theme):
    """Keep revision hints in a non-rendering XML comment, never in user-authored fields."""
    palette = {k: theme[k] for k in DEFAULT}
    marker = b"<!--kautuka-theme:" + b64encode(json.dumps(palette).encode()) + b"-->"
    output = BytesIO()
    with ZipFile(BytesIO(data)) as package, ZipFile(output, "w") as target:
        if PART not in package.namelist():
            return data
        for entry in package.infolist():
            part = package.read(entry)
            if entry.filename == PART:
                if b"\x00" in part:  # retain an external document's native XML encoding
                    return data
                part = MARKER.sub(b"", part) + marker
            target.writestr(entry, part)
    return output.getvalue()
