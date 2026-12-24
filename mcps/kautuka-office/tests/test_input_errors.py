"""Exercise invalid argument shapes and successful repair over the actual MCP transport."""

import asyncio
import sys

from mcp import ClientSession, StdioServerParameters
from mcp.client.stdio import stdio_client

from kautuka_office.server import tools


def test_field_paths_and_repair_over_stdio(tmp_path):
    async def scenario():
        launch = StdioServerParameters(command=sys.executable, args=[
            "-m", "kautuka_office.server", "--workspace", str(tmp_path),
        ])
        async with stdio_client(launch) as streams, ClientSession(*streams) as client:
            await client.initialize()
            advertised = await client.list_tools()
            assert {t.name: t.input_schema for t in advertised.tools} == {
                t.name: t.input_schema for t in tools({}, False)
            }
            private = "PRIVATE" * 4000
            invalid = [
                ("xlsx", {"op": "format_range", "format": {"fontColor": private}},
                 "operations[0].format.fontColor", "color for text and fill for background"),
                ("docx", {"op": "table", "headers": [[1, 2]], "rows": [[1, 2]]},
                 "operations[0].headers[0]", "Remove the extra brackets"),
                ("pptx", {"op": "slide", "series": [{"name": "Values", "values": [1, private]}]},
                 "operations[0].series[0].values[1]", "number"),
                ("pptx", {"op": "slide", "frames": [{"part": "title", "box": [1, 2, 3]}]},
                 "operations[0].frames[0].box", "at least 4"),
                ("pptx", {"op": "slide", "frames": [{"part": "title", "box": [1, 2, 30, 40]}], "layout": "brief"},
                 "operations[0]", "frames, layout"),
                ("pptx", {"op": "slide", "layout": private}, "operations[0].layout", "cover"),
                ("docx", {"op": "paragraph", "format": {"size": 100}}, "operations[0].format.size", "72"),
                ("docx", {"op": "paragraph", "format": {"colour": private}}, "operations[0].format.colour", "unsupported"),
                ("docx", {"op": "paragraph", private: 1}, "operations[0][field]", "unsupported"),
                ("pdf", {"op": "page", "body": [{"heading": "Title"}]}, "operations[0].body[0].text", "required"),
                ("xlsx", {"op": "append_rows", "rows": [[{"formula": private}]]}, "operations[0].rows[0][0].formula", "="),
                ("xlsx", {"op": "append_rows", "rows": [[[private]]]}, "operations[0].rows[0][0]", "formula"),
            ]
            for ext, op, path, hint in invalid:
                # An unavailable attachment must not mask the schema error.
                args = {"filename": "Draft." + ext, "source": "Absent." + ext, "operations": [op]}
                result = await client.call_tool("edit_" + ext, args)
                assert result.is_error and result.structured_content is None
                text = result.content[0].text
                assert path in text and hint in text, text
                assert "PRIVATE" not in text and len(text) <= 320
            bad = await client.call_tool("inspect_document", {"source": "Absent.docx", "offset": -1})
            assert bad.is_error and "offset" in bad.content[0].text and "minimum" in bad.content[0].text
            assert not list(tmp_path.iterdir())
            repaired = await client.call_tool("create_pptx", {
                "filename": "Draft.pptx", "operations": [
                    {"op": "slide", "title": "Review", "layout": "chart", "categories": ["A", "B"],
                     "series": [{"name": "Values", "values": [1, 2]}]},
                ],
            })
            assert not repaired.is_error, repaired.content[0].text
            assert repaired.structured_content["documents"][0]["name"].endswith(".pptx")

    asyncio.run(scenario())

def test_slide_layout_compatibility_over_mcp(tmp_path):
    from io import BytesIO
    from pptx import Presentation

    async def exercise():
        launch = StdioServerParameters(command=sys.executable, args=[
            "-m", "kautuka_office.server", "--workspace", str(tmp_path)])
        async with stdio_client(launch) as streams, ClientSession(*streams) as client:
            await client.initialize()
            chart = {"op": "slide", "title": "Collection", "type": "chart",
                     "categories": ["May", "June"], "series": [{"name": "Bags", "values": [22, 35]}],
                     "notes": "Measured collection."}
            for bad in ({"layout": "image"}, {"type": "waterfall"},
                        {"frames": [{"part": "title", "box": [4, 4, 92, 10]}]}):
                failed = await client.call_tool("create_pptx", {
                    "filename": "Collection.pptx", "operations": [chart | bad]})
                assert failed.is_error and not failed.structured_content
            result = await client.call_tool("create_pptx", {
                "filename": "Collection.pptx", "operations": [chart]})
            assert not result.is_error
            buffer = BytesIO((tmp_path / result.structured_content["documents"][0]["name"]).read_bytes())
            slide = Presentation(buffer).slides[0]
            native = next(shape.chart for shape in slide.shapes if shape.has_chart)
            assert [category.label for category in native.plots[0].categories] == ["May", "June"]
            assert native.series[0].name == "Bags" and list(native.series[0].values) == [22, 35]
            assert slide.notes_slide.notes_text_frame.text == "Measured collection."

    asyncio.run(exercise())

def test_powerpoint_replace_text_in_specific_native_shape(tmp_path):
    from io import BytesIO
    from pptx import Presentation
    from pptx.util import Inches

    deck = Presentation()
    slide = deck.slides.add_slide(deck.slide_layouts[6])
    def add_box(top, text):
        shape = slide.shapes.add_textbox(Inches(0.5), Inches(top), Inches(5), Inches(1))
        shape.text = text
        return shape.shape_id
    first = add_box(0, "Meet at North Pier")
    second = add_box(1, "Meet at North Pier")
    third = add_box(2, "North Pier / North Pier")
    (tmp_path / "attachments").mkdir()
    source = tmp_path / "attachments" / "Guide.pptx"
    deck.save(source)
    original = source.read_bytes()

    async def exercise():
        launch = StdioServerParameters(command=sys.executable, args=[
            "-m", "kautuka_office.server", "--workspace", str(tmp_path)])
        async with stdio_client(launch) as streams, ClientSession(*streams) as client:
            await client.initialize()
            op = {"op": "replace_text", "slide": 0, "old": "North Pier", "new": "East Pier"}
            async def replace(fields):
                return await client.call_tool("edit_pptx", {
                    "filename": "Guide edit.pptx", "source": "Guide.pptx", "operations": [op | fields]})
            for bad in ({}, {"shape": 99}, {"shape": third}, {"shape": True}):
                failed = await replace(bad)
                assert failed.is_error and not failed.structured_content
            r = await replace({"shape": second})
            assert not r.is_error
            data = (tmp_path / r.structured_content["documents"][0]["name"]).read_bytes()
            edited = Presentation(BytesIO(data)).slides[0]
            assert {s.shape_id: s.text for s in edited.shapes} == {
                first: "Meet at North Pier", second: "Meet at East Pier", third: "North Pier / North Pier"}
            assert source.read_bytes() == original
    asyncio.run(exercise())

def test_pdf_labelled_fields_preserve_literal_and_multiline_text(tmp_path):
    from io import BytesIO
    from pypdf import PdfReader

    async def exercise():
        launch = StdioServerParameters(command=sys.executable, args=[
            "-m", "kautuka_office.server", "--workspace", str(tmp_path)])
        async with stdio_client(launch) as streams, ClientSession(*streams) as client:
            await client.initialize()
            async def write(ops, **extras):
                return await client.call_tool("edit_pdf" if "source" in extras else "create_pdf", {"filename": "Flyer.pdf", "operations": ops, **extras})
            def contents(result):
                assert not result.is_error
                return (tmp_path / result.structured_content["documents"][0]["name"]).read_bytes()

            literal = r"Location: North Pier\nTime: 9 am"
            body = {"heading": "Logistics", "text": literal}
            page = {"op": "page", "title": "Cleanup", "body": [body]}
            failure = await write([page])
            assert failure.is_error and not failure.structured_content
            assert "operations[0].body[0].text" in failure.content[0].text
            source = contents(await write([page | {"literal_text": True}]))
            first = PdfReader(BytesIO(source)).pages[0]
            assert literal in first.extract_text()
            (tmp_path / "attachments").mkdir(exist_ok=True)
            (tmp_path / "attachments" / "Original.pdf").write_bytes(source)
            proper = "Location: North Pier\nTime: 9 am"
            path = r"Path: C:\new\notes.txt"
            code = r'print("Location: North Pier\nTime: 9 am")'
            result = contents(await write([page | {"body": [proper, path, code]}], source="Original.pdf"))
            pages = PdfReader(BytesIO(result)).pages
            assert len(pages) == 2
            assert pages[0].get_contents().get_data() == first.get_contents().get_data()
            assert proper in pages[1].extract_text() and path in pages[1].extract_text()
            assert code in pages[1].extract_text()
            updated = contents(await write([{"op": "replace_text", "page": 1, "old": "9", "new": "8"}],
                                           source="Original.pdf"))
            assert r"Location: North Pier\nTime: 8 am" in PdfReader(BytesIO(updated)).pages[0].extract_text()
            assert (tmp_path / "attachments" / "Original.pdf").read_bytes() == source

    asyncio.run(exercise())


def test_actionable_errors_cover_related_fields_without_echoing_document_data(tmp_path):
    async def exercise(enforced):
        extra = ["--theme", "01665B,FFFFFF,1B2729,Arial", "--enforce-theme"] if enforced else []
        launch = StdioServerParameters(command=sys.executable, args=[
            "-m", "kautuka_office.server", "--workspace", str(tmp_path), *extra])
        async with stdio_client(launch) as streams, ClientSession(*streams) as client:
            await client.initialize()
            private = "PrivateData"
            intro = {"op": "slide", "title": private}
            chart = {"op": "slide", "layout": "chart", "title": private,
                     "series": [{"name": private, "values": [1, 2]}]}

            async def failure(ext, ops, *expected, **overrides):
                args = {"filename": "Draft." + ext, "operations": ops, **overrides}
                action = "edit_" if "source" in args or any(isinstance(op, dict) and op.get("op") in
                    ("update_chart", "set_cell", "remove_record", "remove_rows", "merge", "form") for op in ops) else "create_"
                result = await client.call_tool(action + ext, args)
                assert result.is_error and result.structured_content is None
                text = result.content[0].text
                assert all(token in text for token in expected), text
                assert len(text) <= 320 and private not in text
                return text

            if enforced:
                msg = await failure("pptx", [intro], "Omit theme", theme=private)
                assert "top level" not in msg
                return
            await failure("pptx", [intro | {"theme": private}], "operations[0].theme", "beside filename")
            await failure("pptx", [intro | {"text": private}], "plain strings", "body")
            malformed = intro | {"body": [{"text": private}]}
            await failure("pptx", [malformed, chart, malformed], "plain strings", ".body[0]",
                          "operations[1]", "categories and series", "one number per label")
            await failure("pptx", [intro, chart], "operations[1]", "categories and series")
            await failure("pptx", [intro | {"chart": {"series": private}}],
                          "Remove chart", "categories and series", "layout")
            update = {"op": "update_chart", "title": private, "shape": 4, "slide": 1, "series": chart["series"]}
            for attempt in (update, update | {"category": [private]}):
                await failure("pptx", [attempt], "top-level source", "categories and series", "omit title")
            msg = await failure("pptx", [update], "categories and series", source=private + ".pptx")
            assert "top-level source" not in msg
            await failure("pptx", [intro | {private: "malformed"}], "operations[0][field]")
            await failure("pptx", [intro | {"frames": [{"part": private, "box": [1, 1, 60, 45]}]}], "Frame 1")
            await failure("xlsx", [{"op": "sheet", "chart_type": private}], "operations[0].chart_type")
            await failure("xlsx", [{"op": "sheet", "totals_row": 3}], "operations[0].totals_row")
            await failure("xlsx", [{"op": "sheet", "range": "A5:B7"}], "Remove range", "format_range")
            await failure("xlsx", [{"op": "sheet"}], "operations[0] requires headers, rows, sheet")
            await failure("xlsx", [{"op": "set_cell", "sheet": private, "cell": "B3"}],
                          "source. This field is required", "set_cell needs sheet", "and value")
            await failure("xlsx", [{"op": "remove_record", "value": private}], "top-level source",
                          "key (column header)", "equals")
            await failure("xlsx", [{"op": "remove_rows", "rows": [1], "source": private}],
                          "top-level source", "one-based data row", "count")
            await failure("xlsx", [{"op": "sheet", "formats": {private: []}}], "formats[field]")
            for merge in ({"op": "merge"}, {"op": "merge", "source": private}):
                await failure("pdf", [merge], "first PDF", "top-level source", "second PDF", "asset")
            await failure("pdf", [{"op": "form", "field": private, "source": private}], "top-level source")
            await failure("docx", [{"op": "paragraph", "source": private}], "top-level source")
            await failure("pptx", [None], "operations[0]")
            await failure("pptx", [{"op": [], "title": "Title", "body": [{}]}], "operations[0].op")

    asyncio.run(exercise(False))
    asyncio.run(exercise(True))


def test_python_exception_survives_mcp_without_workspace_path(monkeypatch, tmp_path):
    from mcp.shared.memory import create_client_server_memory_streams
    from kautuka_office import server

    detail = "expected str, got list " + "x" * 350 + " at operations[4]"

    def fail(*_):
        raise TypeError(f"{tmp_path}: {detail}")

    monkeypatch.setattr(server, "execute", fail)

    async def scenario():
        office = server.build_server(tmp_path, {}, False)
        async with create_client_server_memory_streams() as (streams, peer), asyncio.TaskGroup() as group:
            group.create_task(office.run(*peer, office.create_initialization_options()))
            async with ClientSession(*streams) as client:
                await client.initialize()
                result = await client.call_tool("create_docx", {
                    "filename": "test.docx", "operations": [{"op": "paragraph", "text": "Hello"}],
                })
                assert result.is_error
                assert result.content[0].text == f"TypeError: [workspace]: {detail}"

    asyncio.run(scenario())
