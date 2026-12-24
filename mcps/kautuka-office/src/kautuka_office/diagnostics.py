"""Bounded repair hints for failed tool calls. Never interpolate attachment or document values."""

from . import sheet_recovery

LIMIT = 320


def _slide_hints(operations):
    body_hint = chart_hint = None
    for index, op in enumerate(operations):
        if op.get("op") == "slide":
            if "chart" in op and chart_hint is None:
                chart_hint = (f"operations[{index}]: Remove chart. Set layout to 'chart' and put points or categories and series "
                              "beside title. Each series needs name and values.")
            body = op.get("body", "")
            plain = isinstance(body, str) or isinstance(body, list) and all(isinstance(item, str) for item in body)
            if "text" in op or not plain:
                body_hint = "Put text in body as plain strings on every slide. Remove nested objects."
        if op.get("op") not in ("slide", "update_chart"):
            continue
        if (op["op"] == "update_chart" or op.get("layout", op.get("type")) == "chart"
                or any(k in op for k in ("series", "categories", "chart_type"))):
            if op["op"] == "slide" and "points" in op:
                continue
            if chart_hint is None and (not op.get("categories") or not op.get("series")):
                option = "points (label, value) or " if op["op"] == "slide" else ""
                chart_hint = f"operations[{index}] needs {option}categories and series, one number per label."
    return [tip for tip in (body_hint, chart_hint) if tip]


def repair_message(name, arguments, message, enforced):
    """Supplement the primary diagnostic without relaxing validation or generating a file."""
    if not isinstance(arguments, dict) or not isinstance(arguments.get("operations"), list):
        return message
    ops = arguments["operations"][:250]
    if any(not isinstance(op, dict) for op in ops):
        return message

    hints = []
    if any("theme" in op for op in ops) or (enforced and "theme" in arguments):
        target = "source" if arguments.get("source") else "filename"
        hints.append("Omit theme. The administrator sets it." if enforced else
                     f"Put theme beside {target} at the top level. Use the exact brand filename for an attachment.")
    if name == "write_xlsx":
        hints.extend(sheet_recovery.hints(arguments))
    elif name == "write_pdf" and any(op.get("op") == "merge" and
                                     ("source" in op or not op.get("asset")) for op in ops):
        hints.append("Put the first PDF filename in top-level source. Put the second PDF filename in asset "
                     "on the merge operation. Use only op and asset there.")
    elif any("source" in op for op in ops):
        hints.append("Move source out of the operation. Pass top-level source and operations.")
    if name == "write_pptx":
        if any(op.get("op") == "update_chart" for op in ops):
            if not arguments.get("source") and not any("source" in op for op in ops):
                hints.append("For edits set top-level source to the exact attachment filename.")
            hints.append("For update_chart use only op, slide, shape, categories and series; omit title. "
                         "Use one number per label in each series.")
        hints.extend(_slide_hints(ops))

    if name in ("write_pdf", "write_pptx", "write_docx") and any(op.get("op") == "replace_text" for op in ops):
        location = {"write_pdf": ',"page":1', "write_pptx": ',"slide":0', "write_docx": ""}[name]
        hints.append('Syntax: {"source":"<existing>","operations":['
                     '{"op":"replace_text","old":"<match>","new":"<replacement>"' + location + '}]}')

    for tip in hints:
        if len(message) + 1 + len(tip) <= LIMIT:
            message += " " + tip
    return message
