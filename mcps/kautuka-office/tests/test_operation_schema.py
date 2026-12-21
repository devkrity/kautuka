"""Verify the typed operation contract with the same schema dialect used by MCP clients."""
import pytest
from jsonschema import Draft202012Validator

from kautuka_office.operations import operation_schema


@pytest.mark.parametrize(("ext", "op"), [
    ("docx", {"op": "heading", "title": "Report", "format": {"size": 22, "color": "accent"}}),
    ("docx", {"op": "table", "rows": [["Flag", True], ["Value", 1.5]]}),
    ("pdf", {"op": "page", "title": "Review", "body": ["Intro", {"heading": "Focus", "text": "Review"}]}),
    ("pdf", {"op": "page", "title": "Review", "body": "Intro", "asset": "photo.jpg", "frames": [
        {"part": "image", "box": [50, 0, 50, 100], "fit": "cover"},
        {"part": "title", "box": [5.5, 5, 40, 15]}, {"part": "body", "box": [5, 25, 40, 50]}]}),
    ("pptx", {"op": "slide", "title": "Review"}),
    ("pptx", {"op": "update_chart", "slide": 0, "categories": [2026, 2027],
              "series": [{"name": "Tickets", "values": [1, 2.5]}]}),
    ("xlsx", {"op": "sheet", "headers": ["Month", "Orders"], "rows": [["Jan", 7]],
              "formats": {"Orders": 4, "Month": "@"}, "asset": "photo.jpg", "image": {},
              "charts": [{"category": "Month", "series": ["Orders"], "position": "F3"}]}),
    ("xlsx", {"op": "append_rows", "rows": [[1, True, None, "=literal", {"formula": "=A1"}]]}),
    ("xlsx", {"op": "set_cell", "cell": "A1", "value": {"text": "=literal"}}),
])
def test_supported_nested_shapes(ext, op):
    Draft202012Validator(operation_schema(ext, create=op["op"] == "sheet")).validate(op)


@pytest.mark.parametrize(("ext", "op"), [
    ("pptx", {"op": "slide", "series": [{"label": "Orders", "values": [1]}]}),
    ("pptx", {"op": "slide", "series": [{"name": "Orders", "values": ["1"]}]}),
    ("pdf", {"op": "page", "frames": [{"part": "title", "box": [0, 0, 100]}]}),
    ("pdf", {"op": "page", "frames": [{"part": "image", "asset": "photo.jpg", "box": [0, 0, 100, 100]}]}),
    ("pdf", {"op": "page", "layout": "brief", "frames": [{"part": "title", "box": [0, 0, 100, 100]}]}),
    ("xlsx", {"op": "sheet", "chart": {"category": "Month", "series": "Orders"}}),
    ("xlsx", {"op": "sheet", "chart": {"category": "Month", "series": ["Orders"]}, "charts": []}),
    ("xlsx", {"op": "set_cell", "value": {"formula": "A1"}}),
    ("xlsx", {"op": "append_rows", "rows": [[{"text": "=literal"}]]}),
])
def test_invalid_nested_shapes(ext, op):
    assert not Draft202012Validator(operation_schema(ext, create=op["op"] == "sheet")).is_valid(op)

def test_workbook_discovery_example_creates_editable_table_total_and_chart():
    import json
    from io import BytesIO

    from openpyxl import load_workbook
    from kautuka_office.server import tools
    from kautuka_office.sheets import render
    from kautuka_office.themes import DEFAULT

    tool = next(t for t in tools({}, False) if t.name == "create_xlsx")
    from pathlib import Path
    guide = (Path(__file__).parents[1] / "skills/create-xlsx/SKILL.md").read_text()
    args = json.loads(guide.split("```json")[1].split("```")[0])
    Draft202012Validator(tool.input_schema).validate(args)
    source = render(None, args["operations"], DEFAULT)
    sheet = load_workbook(BytesIO(source)).active
    assert all(hint in guide for hint in ("A5", "A6", "SUM", '{"formula":"=', "=MIN("))
    assert sheet["A5"].value == "Item" and sheet["A6"].value == "Pen"
    assert list(sheet.tables) == ["Data1"] and len(sheet._charts) == 1
    assert sheet["B3"].data_type == "f"
    assert load_workbook(BytesIO(source), data_only=True).active["B3"].value == 3


def test_union_guidance_remains_visible_to_simple_tool_renderers():
    from kautuka_office.server import tools

    writers = {tool.name: tool for tool in tools({}, False) if tool.name.startswith(("create_", "edit_"))}
    for tool in writers.values():
        assert {"accent", "foreground", "background", "font"} <= set(
            tool.input_schema["properties"]["theme"]["description"].replace(",", "").replace(".", "").split())
    edit = writers["edit_xlsx"].input_schema["properties"]["operations"]["items"]
    assert "sheet" not in edit["properties"]["op"]["enum"]
    assert "chart" not in edit["properties"]
    fields = writers["create_xlsx"].input_schema["properties"]["operations"]["items"]["properties"]
    for name, writer in writers.items():
        action, ext = name.split("_")
        item = writer.input_schema["properties"]["operations"]["items"]
        assert item == operation_schema(ext, create=action == "create")
        assert ("source" in writer.input_schema["required"]) == (action == "edit")
        assert ("filename" in writer.input_schema["required"]) == (action == "create")
    assert all("column, bar or line" in fields[key]["description"] for key in ("chart", "charts"))
    assert "formula" in fields["rows"]["description"]
    edit_fields = writers["edit_xlsx"].input_schema["properties"]["operations"]["items"]["properties"]
    assert "formula" in edit_fields["value"]["description"]


def test_chart_points_roundtrip_and_cannot_override_parallel_arrays():
    from io import BytesIO

    from pptx import Presentation
    from kautuka_office import slides, themes
    from kautuka_office.operations import validate

    operation = {"op": "slide", "title": "Units", "layout": "chart",
                 "points": [{"label": "East", "value": 11}, {"label": "West", "value": 5}]}
    schema = Draft202012Validator(operation_schema("pptx", create=True))
    schema.validate(operation)
    validate("pptx", [operation])
    data = slides.render(None, [operation], themes.DEFAULT)
    deck = Presentation(BytesIO(data))
    chart = next(s.chart for s in deck.slides[0].shapes if s.has_chart)
    assert [c.label for c in chart.plots[0].categories] == ["East", "West"]
    assert list(chart.series[0].values) == [11, 5]
    assert "series" not in operation
    for field in ("categories", "series", "frames"):
        with pytest.raises(ValueError, match="points"):
            validate("pptx", [operation | {field: []}])
    for points in ([], [{"label": "East"}], [{"label": "East", "value": True}]):
        assert not schema.is_valid(operation | {"points": points})
        with pytest.raises(ValueError, match="points"):
            validate("pptx", [operation | {"points": points}])
