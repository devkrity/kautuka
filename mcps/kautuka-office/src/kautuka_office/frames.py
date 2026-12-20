"""Validate optional slide/page geometry shared by the two native renderers."""

import re
from math import isfinite

from .themes import DEFAULT, contrasting_role, component_color, validate

ROLES = ("foreground", "background", "accent")
SHAPES = ("rect", "ellipse")


def _overlap(a, b):
    x, y, w, h = a
    left, top, width, height = b
    return x < left + width and left < x + w and y < top + height and top < y + h


def _geometry(frame, label):
    box = frame.get("box")
    if (not isinstance(box, list) or len(box) != 4
            or any(type(v) not in (int, float) or not 0 <= v <= 100 or not isfinite(v) for v in box)):
        raise ValueError(f"{label} requires [left,top,width,height] percentages from 0 to 100.")
    x, y, w, h = box
    if w <= 0 or h <= 0 or x + w > 100 or y + h > 100:
        raise ValueError(f"{label} must have positive dimensions and fit within the page or slide.")
    return box


def _style(frame, label, ext):
    part = frame["part"]
    defaults = {}
    if part in SHAPES:
        defaults["fill"] = "accent"
    elif part == "image":
        defaults["fit"] = "contain"
        if frame.get("fit", "contain") not in ("contain", "cover"):
            raise ValueError(f"{label} image fit must be contain or cover.")
    elif part != "chart":
        title = part == "title"
        if ext == "pptx":
            size, minimum = (34 if title else 22), 14
        else:
            size, minimum = (32 if title else 14), 10
        defaults.update(size=size, bold=title, align="left", color="foreground")
        if "size" in frame and (type(frame["size"]) is not int or not minimum <= frame["size"] <= 96):
            raise ValueError(f"{label} needs a whole point size from {minimum} to 96.")
        if type(frame.get("bold", title)) is not bool or frame.get("align", "left") not in ("left", "center", "right"):
            raise ValueError(f"{label} needs true/false bold and left, center or right alignment.")
        if "font" in frame:
            defaults["font"] = validate({"font": frame["font"]})["font"]
            if ext == "pdf" and frame["font"] not in ("Helvetica", "Times-Roman", "Courier"):
                raise ValueError("PDF frames support Helvetica, Times-Roman or Courier.")
        if "italic" in frame:
            if type(frame["italic"]) is not bool:
                raise ValueError("Use true or false for italic.")
            defaults["italic"] = frame["italic"]
        if "fill" in frame:
            defaults["fill"] = frame["fill"]
    unknown = frame.keys() - defaults.keys() - {"part", "box"}
    if unknown and part == "image":
        raise ValueError(f'{label} accepts part, box and fit. Put asset:"photo.jpg" on the page or slide '
                         'operation alongside frames. The image frame positions that asset.')
    if unknown:
        raise ValueError(f"{label} does not support " + ", ".join(sorted(unknown)))
    result = defaults | frame
    for key in ("color", "fill"):
        if key in result:
            component_color(DEFAULT, result[key])
    return result


def validate_frames(op, format, theme=None):
    """Return normalized frames in draw order. Contents remain on the original operation."""
    frames = op.get("frames")
    if format not in ("pdf", "pptx") or not isinstance(frames, list) or not 1 <= len(frames) <= 12:
        raise ValueError("Use 1 to 12 frames for a PDF page or PowerPoint slide.")
    if "layout" in op:
        raise ValueError("For a custom composition, remove layout and keep frames. For a preset, remove frames.")
    if not isinstance(op.get("title"), str) or not op["title"].strip():
        raise ValueError("A composed page or slide needs a title.")
    expected = {"title"}
    body = op.get("body")
    if body:
        for entry in body if isinstance(body, list) else [body]:
            if isinstance(entry, str) and entry.strip():
                continue
            if (format == "pdf" and isinstance(entry, dict) and entry.keys() == {"heading", "text"}
                    and all(isinstance(value, str) for value in entry.values())):
                continue
            raise ValueError("Use text in the body, or heading and text pairs for PDF sections.")
        expected.add("body")
    if "asset" in op:
        expected.add("image")
    if {"categories", "series", "chart_type", "series_colors"} & op.keys():
        if format != "pptx" or not {"categories", "series"} <= op.keys():
            raise ValueError("A chart requires a PowerPoint slide with categories and series.")
        expected.add("chart")

    result = []
    pending = expected.copy()
    content = []
    # Decorations form the background layer. Keep the original order within each layer.
    ordered = sorted(enumerate(frames, 1), key=lambda pair: not (
        isinstance(pair[1], dict) and pair[1].get("part") in SHAPES))
    for i, item in ordered:
        if not isinstance(item, dict) or not isinstance(item.get("part"), str):
            raise ValueError(f"Frame {i} needs a part.")
        part = item["part"]
        if part not in (*SHAPES, "title", "body", "image", "chart") and not re.fullmatch(r"body:(0|[1-9][0-9]?)", part):
            raise ValueError(f"Frame {i} has an unknown part. Choose a content part or decorative shape.")
        label = f"Frame {i} ({part})"
        box = _geometry(item, label)
        if part not in SHAPES:
            if re.fullmatch(r"body:(0|[1-9][0-9]?)", part) and "body" in pending and isinstance(body, list):
                if len(body) > len(frames):
                    raise ValueError("Place long lists together in one body frame.")
                pending.remove("body")
                pending.update(f"body:{j}" for j in range(len(body)))
            if part == "image" and "asset" not in op:
                raise ValueError(f'{label} requires asset:"photo.jpg" on the page or slide operation alongside frames.')
            if part not in pending:
                raise ValueError(f"{label} is duplicated or has no corresponding content. Use body or all body indexes.")
            pending.remove(part)
            for other, placed in content:
                if _overlap(box, placed):
                    raise ValueError(f"{label} overlaps frame {other}. Separate their boxes.")
            content.append((i, box))
        styled = _style(item, label, format)
        if "color" in styled and "fill" not in styled:
            # Only infer the backdrop where an entire text box has one unambiguous fill.
            backdrop = "background"
            for shape in reversed(result):
                if shape["part"] not in SHAPES or not _overlap(shape["box"], box):
                    continue
                x, y, w, h = box
                sx, sy, sw, sh = shape["box"]
                covered = shape["part"] == "rect" and x >= sx and y >= sy and x+w <= sx+sw and y+h <= sy+sh
                backdrop = shape["fill"] if covered else None
                break
        else:
            backdrop = styled.get("fill")
        if "color" in styled and backdrop is not None:
            if "color" not in item:
                styled["color"] = contrasting_role(theme or DEFAULT, backdrop)
            elif component_color(theme or DEFAULT, styled["color"]) == component_color(theme or DEFAULT, backdrop):
                raise ValueError(f"{label} would be invisible. Choose a contrasting text colour.")
        result.append(styled)
    if pending:
        raise ValueError("Missing frames for " + ", ".join(sorted(pending)))
    return result
