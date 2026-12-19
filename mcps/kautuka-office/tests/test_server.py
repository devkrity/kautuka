"""Connector boundary tests. End-to-end Gateway scenarios live under acceptance/."""

import asyncio
import json
import os
import sys
from base64 import b64decode
from concurrent.futures import ThreadPoolExecutor
from io import BytesIO
from pathlib import Path
from zipfile import ZipFile

import pytest
from mcp import ClientSession, StdioServerParameters
from mcp.client.stdio import stdio_client

from kautuka_office import themes
from kautuka_office.attachments import Attachments, validate_package
from kautuka_office.server import execute, tools

ADMIN = themes.admin_theme("00796B,FFFFFF,193447,Arial")
USER = {"accent": "AC5212", "font": "Georgia"}


def run(root, ext="docx", operations=None, admin=None, enforced=False, **kwargs):
    result = execute(
        "write_" + ext,
        {"filename": "Plan." + ext, "operations": operations or [{"op": "title", "text": "Plan"}], **kwargs},
        root, admin or {}, enforced,
    )
    assert result.isError is False
    payload = result.structuredContent
    block, = payload["view"]["blocks"]
    item, = payload["files"]
    assert item["fileId"] == block["fileId"]
    assert payload["fileReceipt"] is True
    assert item["name"] == block["name"] == payload["view"]["title"] == "Plan." + ext
    assert item["name"] in result.content[0].text
    assert "base64" not in block
    return item["name"], b64decode(item["base64"], validate=True)


@pytest.mark.parametrize("ext, operation", [
    ("docx", {"op": "title", "text": "Team"}),
    ("xlsx", {"op": "sheet", "sheet": "Team", "title": "Team", "headers": ["Name", "Hours"], "rows": [["Jo", 2]]}),
    ("pptx", {"op": "slide", "title": "Team"}),
    ("pdf", {"op": "page", "title": "Team"}),
])
def test_generated_files_reopen_with_their_saved_palette(ext, operation, tmp_path):
    folder = tmp_path / "attachments"
    folder.mkdir()
    name, data = run(tmp_path, ext, [operation], admin=ADMIN, theme=USER)
    assert not list(folder.iterdir())
    (folder / name).write_bytes(data)
    report = execute("inspect_document", {"source": "attachments/" + name}, tmp_path, {}, False)
    assert json.loads(report.content[0].text)["theme"] == ADMIN | USER
    assert "Team" in report.content[0].text


def test_admin_default_override_and_enforcement(tmp_path):
    folder = tmp_path / "attachments"
    folder.mkdir()
    (folder / "brand.json").write_text(json.dumps(USER))
    _, default = run(tmp_path, admin=ADMIN)
    assert themes.previous_theme(default, "docx") == ADMIN
    name, custom = run(tmp_path, admin=ADMIN, theme="brand.json")
    assert themes.previous_theme(custom, "docx") == ADMIN | USER
    (folder / name).write_bytes(custom)
    _, revised = run(tmp_path, source=name, admin=ADMIN)
    assert themes.previous_theme(revised, "docx") == ADMIN | USER
    _, locked = run(tmp_path, source=name, admin=ADMIN, enforced=True, operations=[{"op": "restyle"}])
    assert themes.previous_theme(locked, "docx") == ADMIN
    assert (folder / name).read_bytes() == custom
    assert all("theme" not in t.inputSchema["properties"] for t in tools(ADMIN, True))
    with pytest.raises(ValueError, match="enforced"):
        run(tmp_path, admin=ADMIN, enforced=True, theme="brand.json")


def test_parallel_revisions_keep_requested_name_but_isolate_workspaces_and_file_ids(tmp_path):
    roots = [tmp_path / "helper" / user for user in ("a", "b")]
    for root in roots:
        (root / "attachments").mkdir(parents=True)
        _, original = run(root, operations=[{"op": "title", "text": "Private " + root.name}])
        (root / "attachments" / "Shared.docx").write_bytes(original)

    def revise(root):
        result = execute("write_docx", {
            "filename": "Plan.docx", "source": "Shared.docx",
            "operations": [{"op": "paragraph", "text": "Summary"}],
        }, root, {}, False)
        item, = result.structuredContent["files"]
        assert item["name"] == "Plan.docx"
        revision = b64decode(item["base64"], validate=True)
        with ZipFile(BytesIO(revision)) as archive:
            text = archive.read("word/document.xml").decode()
            assert "Private " + root.name in text and text.count("Private ") == 1
        return item["fileId"]

    with ThreadPoolExecutor(4) as pool:
        assert len(set(pool.map(revise, roots * 3))) == 6


@pytest.mark.parametrize("filename", ["../file.docx", "attachments/../file.docx", "C:\\file.docx",
                                     "/tmp/file.docx", "file.docx:evil.docx", "NUL.docx"])
def test_unsafe_names_fail(tmp_path, filename):
    with pytest.raises(ValueError, match="filename"):
        run(tmp_path, source=filename)


def test_linked_and_unavailable_files_are_rejected(tmp_path):
    with pytest.raises(ValueError, match="Agent Files"):
        run(tmp_path, source="missing.docx")
    folder = tmp_path / "attachments"
    folder.mkdir()
    external = tmp_path / "brand.json"
    external.write_text(json.dumps(USER))
    os.link(external, folder / "brand.json")
    with pytest.raises(ValueError, match="without links"):
        Attachments(tmp_path).read("brand.json", {"json"})
    if os.name != "nt":
        (folder / "other.json").symlink_to(external)
        with pytest.raises(ValueError, match="unavailable"):
            Attachments(tmp_path).read("other.json", {"json"})


@pytest.mark.parametrize("name,content", [
    ("word/vbaProject.bin", b"binary"),
    ("word/header1.xml", "<!DOCTYPE name>".encode("utf-16")),
    ("_xmlsignatures/sig1.xml", b"signed"),
])
def test_unsupported_inputs_are_rejected_before_rendering(name, content):
    data = BytesIO()
    with ZipFile(data, "w") as package:
        package.writestr("word/document.xml", "<document/>")
        package.writestr("[Content_Types].xml", "<Types/>")
        package.writestr(name, content)
    with pytest.raises(ValueError):
        validate_package(data.getvalue(), "docx")


def test_stdio_discovery_and_failed_calls_no_success_artifact(tmp_path):
    async def scenario():
        launch = StdioServerParameters(command=sys.executable, args=[
            "-m", "kautuka_office.server", "--workspace", str(tmp_path),
            "--theme", "00796B,FFFFFF,193447,Arial", "--enforce-theme",
        ])
        async with stdio_client(launch) as streams, ClientSession(*streams) as client:
            await client.initialize()
            listed = await client.list_tools()
            manifest = json.loads((Path(__file__).parents[1] / "manifest.json").read_text())
            # AgentSandboxInstallContract replaces "uv run python" with the installed interpreter.
            assert manifest["server"]["mcp_config"] == {
                "command": "uv", "args": ["run", "python", "-m", "kautuka_office.server"],
            }
            assert [tool.name for tool in listed.tools] == [t["name"] for t in manifest["tools"]]
            args = {"operations": [{"op": "title", "text": "Overview"}], "filename": "Plan.docx"}
            for bad in ({"theme": USER}, {"source": "missing.docx"}, {"operations": []},
                        {"operations": [{"op": "unknown"}]}):
                failed = await client.call_tool("write_docx", args | bad)
                assert failed.isError and not failed.structuredContent
            result = await client.call_tool("write_docx", args)
            assert not result.isError
            assert result.structuredContent["files"][0]["name"].endswith(".docx")

    asyncio.run(scenario())


@pytest.mark.parametrize("ext, operation", [
    ("docx", {"op": "paragraph", "text": "Update", "replace_all": True}),
    ("docx", {"op": "table", "rows": ["One", "Two"]}),
    ("pptx", {"op": "slide", "title": "Plan", "layout": "brief", "series": [{"name": "n", "values": [1]}]}),
    ("pptx", {"op": "slide", "title": "Plan", "layout": "cover", "asset": "ignored.png"}),
    ("pdf", {"op": "page", "title": "Plan", "remove": [1]}),
    ("pdf", {"op": "merge", "asset": "image.png"}),
])
def test_unsupported_edits_fail_without_silent_loss(tmp_path, ext, operation):
    with pytest.raises(ValueError):
        run(tmp_path, ext, [operation])


@pytest.mark.parametrize("enforced", [True, False])
def test_explicit_and_enforced_styles_override_inherited_layout_for_new_slides(tmp_path, enforced):
    from pptx import Presentation

    folder = tmp_path / "attachments"
    folder.mkdir()
    deck = Presentation()
    slide = deck.slides.add_slide(deck.slide_layouts[1])
    slide.shapes.title.text = "Existing"
    deck.save(folder / "outside.pptx")
    explicit = {} if enforced else {"theme": USER}
    _, data = run(tmp_path, "pptx", [{"op": "slide", "title": "New", "body": "Details"}],
                  admin=ADMIN, enforced=enforced, source="outside.pptx", **explicit)
    updated = Presentation(BytesIO(data))
    assert updated.slides[0].shapes.title.text == "Existing"
    assert updated.slides[1].shapes[1].text_frame.paragraphs[0].font.name == (ADMIN if enforced else USER)["font"]
    assert themes.previous_theme(data, "pptx") == (ADMIN if enforced else ADMIN | USER)


def test_merge_rejects_xfa_secondary_document(tmp_path):
    from pypdf import PdfWriter
    from pypdf.generic import DictionaryObject, NameObject, TextStringObject

    folder = tmp_path / "attachments"
    folder.mkdir()
    writer = PdfWriter()
    writer.add_blank_page(595, 842)
    writer.root_object[NameObject("/AcroForm")] = DictionaryObject({NameObject("/XFA"): TextStringObject("form")})
    writer.write(folder / "form.pdf")
    with pytest.raises(ValueError, match="XFA"):
        run(tmp_path, "pdf", [{"op": "page", "title": "Cover"}, {"op": "merge", "asset": "form.pdf"}])


@pytest.mark.parametrize("ext, operations", [
    ("docx", [{"op": "remove_paragraph", "index": 0}, {"op": "remove_row", "table": 0, "index": 1},
              {"op": "section_break"}, {"op": "section_break", "start": "continuous"}]),
    ("pptx", [{"op": "move_slide", "slide": 2, "to": 0}, {"op": "remove_slide", "slide": 1}]),
    ("docx", [{"op": "callout", "text": "Review"}]),
    ("pdf", [{"op": "page", "title": "Focus", "body": [{"heading": "Review", "text": "Comments"}],
              "layout": "brief"}, {"op": "page", "title": "Today", "layout": "poster", "asset": "image.jpg"}]),
])
def test_discovery_and_validation_agree_on_structural_operations(ext, operations):
    import jsonschema
    from kautuka_office.operations import validate

    tool = next(t for t in tools({}, False) if t.name == "write_" + ext)
    assert all(op["op"] in tool.inputSchema["properties"]["operations"]["items"]["properties"]["op"]["enum"]
               for op in operations)
    jsonschema.validate({"filename": "Result." + ext, "operations": operations}, tool.inputSchema)
    validate(ext, operations)


@pytest.mark.parametrize("ext, operation", [
    ("docx", {"op": "section_break", "start": "ignored"}),
    ("docx", {"op": "remove_paragraph", "index": True}),
    ("docx", {"op": "remove_row", "index": 2}),
    ("pptx", {"op": "move_slide", "slide": 1, "to": -1}),
    ("pptx", {"op": "remove_slide", "slide": "2"}),
])
def test_invalid_structural_operations_never_return_a_file(tmp_path, ext, operation):
    with pytest.raises(ValueError):
        run(tmp_path, ext, [operation])


def test_remove_then_add_slide_keeps_unique_part_names_and_notes(tmp_path):
    from pptx import Presentation

    folder = tmp_path / "attachments"
    folder.mkdir()
    source, original = run(tmp_path, "pptx", [
        {"op": "slide", "title": title, "notes": "Notes for " + title} for title in ("One", "Two", "Three")
    ])
    (folder / source).write_bytes(original)
    _, result = run(tmp_path, "pptx", [
        {"op": "remove_slide", "slide": 0},
        {"op": "slide", "title": "New", "notes": "Notes for New"},
    ], source=source)
    revised = Presentation(BytesIO(result))
    assert [s.notes_slide.notes_text_frame.text for s in revised.slides] == [
        "Notes for Two", "Notes for Three", "Notes for New",
    ]


def test_illustrated_page_uses_the_attached_picture(tmp_path):
    from PIL import Image
    from pypdf import PdfReader

    folder = tmp_path / "attachments"
    folder.mkdir()
    Image.new("RGB", (80, 40), "#00AABB").save(folder / "photo.png")
    _, data = run(tmp_path, "pdf", [
        {"op": "page", "title": "Spotlight", "layout": "poster", "asset": "photo.png",
         "body": [{"heading": "Agenda", "text": "Tonight"}]},
    ])
    page = PdfReader(BytesIO(data)).pages[0]
    assert page.images[0].image.size == (80, 40)
    assert "Agenda" in page.extract_text()

def test_spreadsheet_reads_supplied_image_from_bound_workspace(tmp_path):
    from PIL import Image
    folder = tmp_path / "attachments"
    folder.mkdir()
    logo = folder / "badge.png"
    Image.new("RGB", (50, 20), "#006655").save(logo)
    op = {"op": "sheet", "sheet": "Club", "headers": ["Month", "Tickets"], "rows": [["June", 2]],
          "asset": "badge.png", "image": {"position": "F5", "width": 100, "height": 40, "description": "Club badge"}}
    _, data = run(tmp_path, ext="xlsx", operations=[op], admin=ADMIN)
    with ZipFile(BytesIO(data)) as package:
        assert package.read("xl/media/image1.png") == logo.read_bytes()
    source=logo.read_bytes()
    with pytest.raises(ValueError):
        run(tmp_path, ext="xlsx", operations=[dict(op,asset="../badge.png")], admin=ADMIN)
    assert logo.read_bytes()==source


def test_serialized_theme_object_respects_override_policy(tmp_path):
    palette = '{"foreground":"582C83","accent":"FFB000","font":"Georgia"}'
    attachments = Attachments(tmp_path)
    assert themes.resolve(ADMIN, False, palette, {}, attachments)["accent"] == "FFB000"
    with pytest.raises(ValueError, match="enforced"):
        themes.resolve(ADMIN, True, palette, {}, attachments)
    with pytest.raises(ValueError, match="4096"):
        themes.resolve({}, False, '{"font":"' + "A" * 4096 + '"}', {}, attachments)


def test_revision_without_source_explains_how_to_select_attachment(tmp_path):
    with pytest.raises(ValueError, match="exact filename in source"):
        run(tmp_path, operations=[{"op": "append_row", "table": 0, "values": ["Sample"]}])
