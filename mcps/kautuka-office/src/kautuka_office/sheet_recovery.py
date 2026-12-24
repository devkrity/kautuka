"""Excel repair syntax for malformed writes. Hints contain no attachment or cell data."""

from .operations import SHEET_FIELDS

_RECORD_SYNTAX = {
    "set_cell": "set_cell needs sheet, cell (an A1 address), and value.",
    "append_rows": "append_rows needs sheet, table, and rows (a list of rows in header order).",
    "remove_rows": "remove_rows needs sheet, table, index (one-based data row), and count.",
    "remove_last_rows": "remove_last_rows needs sheet, table, and count.",
    "remove_record": "remove_record needs sheet, table, key (column header), and equals (matching value).",
    "update_record": "update_record needs sheet, table, key (column header), equals (matching value), column, and value.",
}


def hints(arguments):
    if not isinstance(arguments, dict) or not isinstance(arguments.get("operations"), list):
        return []
    edits = [op for op in arguments["operations"][:100]
             if isinstance(op, dict) and isinstance(op.get("op"), str)
             and (op["op"] in _RECORD_SYNTAX or op["op"] == "remove_row")]
    if not edits:
        return []

    tips = []
    if not arguments.get("source") or any("source" in op for op in edits):
        tips.append("Pass top-level source and operations. Use the inspected filename as source.")
    for op in edits:
        kind = op["op"]
        if kind == "remove_row":
            tips.append("Use remove_record with key and equals, or remove_rows with a one-based index and count.")
            break
        if (op.keys() - {"op"} != SHEET_FIELDS[kind]
                or ("key" in op and not isinstance(op["key"], str))):
            if kind == "update_record" and any(isinstance(k, str) and k.isdecimal() for k in op):
                tips.append('Remove numeric field names. Use "value" for the new number. '
                            'Keep only op, sheet, table, key, equals, column and value.')
            else:
                tips.append(_RECORD_SYNTAX[kind])
            break
    return tips
