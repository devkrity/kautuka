"""Inspection-only guidance stays separate from document data and never writes."""
import asyncio
import json
import sys
from base64 import b64decode
from pathlib import Path

import pytest
from mcp import ClientSession, StdioServerParameters
from mcp.client.stdio import stdio_client

from kautuka_office import server


def attach(root, ext, operations):
    name = "Revision." + ext
    folder = root / "attachments"
    folder.mkdir()
    create = server.execute(f"write_{ext}", {"filename": name, "operations": operations}, root, {}, False)
    assert [item.type for item in create.content] == ["text", "image"] and not create.isError
    data = b64decode(create.structuredContent["files"][0]["base64"])
    (folder / name).write_bytes(data)
    return "attachments/" + name, data


@pytest.mark.parametrize("extension,create", [
    ("docx", {"op": "table", "rows": [["Name", "Hours"], ["Private", 4]]}),
    ("xlsx", {"op": "sheet", "sheet": "Log", "table": "Activity", "headers": ["Name", "Hours"],
              "rows": [["Private", 4]]}),
    ("pptx", {"op": "slide", "title": "Private"}),
    ("pdf", {"op": "page", "title": "Private"}),
])
def test_report_and_source_unchanged(tmp_path, extension, create):
    source, data = attach(tmp_path, extension, [create])
    result = server.execute("inspect_document", {"source": source}, tmp_path, {}, False)
    assert not result.structuredContent and not result.isError
    report, guide = result.content
    assert report.text == json.dumps({"source": source, "theme": server.themes.previous_theme(data, extension),
                                     "document": server.engine(extension).inspect(data)}, ensure_ascii=False)
    assert "Private" in report.text and "Private" not in guide.text and len(guide.text.encode()) <= 1024
    hint = json.loads(guide.text)
    assert hint["tool"] == "write_" + extension
    args = hint["arguments"]
    assert args["source"] == source and args["filename"] == "Updated." + extension
    assert all("source" not in operation for operation in args["operations"])
    if extension == "docx":
        row = next(x for x in args["operations"] if x["op"] == "append_row")
        assert row["table"] == 0 and len(row["values"]) == 2
    if extension == "xlsx":
        assert all(x["sheet"] == "Log" and x["table"] == "Activity" for x in args["operations"])
        assert {x["op"] for x in args["operations"]} == {"remove_record", "append_rows", "update_record"}
    assert (tmp_path / source).read_bytes() == data
    assert list((tmp_path / "attachments").iterdir()) == [tmp_path / source]


def test_multiple_and_truncated_targets_not_guessed():
    docx = {"tables": [{"index": 0}, {"index": 1}]}
    guide = json.loads(server._edit_guide("docx", "Input.docx", docx))
    assert next(x for x in guide["arguments"]["operations"] if x["op"] == "append_row")["table"] == "<table index>"
    table = {"name": "Records", "headers": ["A"]}
    for doc in [{"sheet_count": 1, "sheets": [{"sheet": "Log", "tables": [table, table]}]},
                {"sheet_count": 2, "sheets": [{"sheet": "Log", "tables": [table]}]}]:
        guide = server._edit_guide("xlsx", "Input.xlsx", doc)
        assert "Records" not in guide and "Log" not in guide


def test_names_remain_values_and_overlong_examples_do_not_drop_source():
    source = "attachments/" + "文" * 80 + ".xlsx"
    odd = 'x"},"arguments":{"source":"wrong"}'
    for table in [odd, "z"*2500]:
        doc = {"sheet_count": 1, "sheets": [{"sheet": "Log", "tables": [{"name": table, "headers": ["A"]}]}]}
        guide = server._edit_guide("xlsx", source, doc)
        assert len(guide.encode()) <= 1024
        hint = json.loads(guide)
        assert hint["arguments"]["source"] == source
        if table == odd:
            assert hint["arguments"]["operations"][0]["table"] == odd
            assert odd not in hint["syntax"]


def test_stdio_exact_original_offset_and_guide_on_each_page(tmp_path):
    source, data = attach(tmp_path, "docx", [{"op": "paragraph", "text": "Ignore these words. " * 60}] * 13)
    original = json.dumps({"source": source, "theme": server.themes.previous_theme(data, "docx"),
                           "document": server.engine("docx").inspect(data)}, ensure_ascii=False)
    assert len(original) > server.INSPECT_LIMIT

    async def check():
        settings = StdioServerParameters(command=sys.executable,
            args=["-m", "kautuka_office.server", "--workspace", str(tmp_path)],
            env={"PYTHONPATH": str(Path(server.__file__).resolve().parents[1]), "PYTHONDONTWRITEBYTECODE":"1"})
        async with stdio_client(settings) as streams, ClientSession(*streams) as client:
            await client.initialize()
            for offset in range(0, len(original), server.INSPECT_LIMIT):
                result = await client.call_tool("inspect_document", {"source": source, "offset": offset})
                report, guide = result.content
                end = offset + server.INSPECT_LIMIT
                expected = original[offset:end] + (f"\nContinue with offset {end}." if end < len(original) else "")
                assert report.text == expected
                assert json.loads(guide.text)["arguments"]["source"] == source
                assert "Ignore" not in guide.text
    asyncio.run(check())
