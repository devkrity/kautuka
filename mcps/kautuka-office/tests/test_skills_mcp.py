"""Exercise the packaged connector over stdio with synthetic files only."""

import asyncio
import json
from pathlib import Path
import subprocess
import sys
from zipfile import ZipFile

from PIL import Image
from pypdf import PdfWriter
from pypdf.generic import (
    ArrayObject,
    DictionaryObject,
    NameObject,
    TextStringObject,
    RectangleObject,
)
from docx import Document
from mcp import Client, StdioServerParameters
from mcp.extensions.skills.client import SkillsClientExtension
from openpyxl import load_workbook
from pptx import Presentation
from pypdf import PdfReader

ROOT = Path(__file__).resolve().parents[1]


def test_skills_and_connector_execution(tmp_path):
    target = tmp_path / "connector.mcpb"
    subprocess.run(
        [sys.executable, str(ROOT / "build_mcpb.py"), "--output", str(target)],
        check=True,
    )
    with ZipFile(target) as bundle:
        bundle.extractall(tmp_path / "package")
    workspace = tmp_path / "workspace"
    workspace.mkdir()
    command = StdioServerParameters(
        command=sys.executable,
        args=["-B", "-m", "kautuka_office.server"],
        env={
            "KAUTUKA_AGENT_FILES": str(workspace),
            "PYTHONPATH": str(tmp_path / "package/src"),
        },
    )

    async def exercise():
        async with Client(command, extensions=[SkillsClientExtension()]) as client:
            skills = client.extension(SkillsClientExtension)
            result = await skills.list_skills()
            guides = {s.frontmatter["name"]: s for s in result.skills}
            expected = {
                f"{action}-{ext}"
                for action in ("create", "edit")
                for ext in ("docx", "xlsx", "pptx", "pdf")
            }
            assert set(guides) == expected
            names = {tool.name for tool in (await client.list_tools()).tools}
            assert names == {"inspect_document", "render_document"} | {
                n.replace("-", "_") for n in expected
            }
            for ext in ("docx", "xlsx", "pptx", "pdf"):
                for action in ("create", "edit"):
                    name = f"{action}-{ext}"
                    guide = (await skills.read_file(guides[name])).content
                    assert guide == (ROOT / "skills" / name / "SKILL.md").read_bytes()
                    args = json.loads(
                        guide.decode().split("```json")[1].split("```")[0]
                    )
                    tool = name.replace("-", "_")
                    invalid = (
                        dict(args, source="unwanted." + ext)
                        if action == "create"
                        else {
                            "filename": "new." + ext,
                            "operations": args["operations"],
                        }
                    )
                    assert (await client.call_tool(tool, invalid)).is_error
                    result_file = await client.call_tool(tool, args)
                    assert not result_file.is_error, result_file.content[0].text
                    saved = result_file.structured_content["documents"][0]["name"]
                    assert (workspace / saved).is_file()
                    assert (" - Rev 2." in saved) == (action == "edit")
                    inspected = await client.call_tool(
                        "inspect_document", {"source": saved}
                    )
                    assert not inspected.is_error

            await check_recipes(client, skills, guides, workspace)

    asyncio.run(exercise())
    assert (
        Document(workspace / "Market - Rev 2.docx").paragraphs[-1].text
        == "Open Tuesday"
    )
    assert load_workbook(workspace / "Sales - Rev 2.xlsx").active["B6"].value == 4
    deck = Presentation(workspace / "Market - Rev 2.pptx")
    chart = next(shape.chart for shape in deck.slides[2].shapes if shape.has_chart)
    assert [category.label for category in chart.plots[0].categories] == ["May", "June"]
    assert list(chart.series[0].values) == [80, 95]
    slide = deck.slides[1]
    assert any("Tuesday" in getattr(shape, "text", "") for shape in slide.shapes)
    assert (
        "Friday" in PdfReader(workspace / "Market - Rev 2.pdf").pages[0].extract_text()
    )


async def check_recipes(client, skills, guides, workspace):
    """Exercise the published examples, including references, using the packaged server."""
    import re

    for name, color in (("Farm", "green"), ("Tree", "blue")):
        Image.new("RGB", (320, 240), color).save(workspace / f"{name}.png")
    form = PdfWriter()
    page = form.add_blank_page(width=600, height=800)
    field = form._add_object(
        DictionaryObject(
            {
                NameObject("/Subtype"): NameObject("/Widget"),
                NameObject("/FT"): NameObject("/Tx"),
                NameObject("/T"): TextStringObject("Volunteer"),
                NameObject("/Rect"): RectangleObject([40, 460, 280, 492]),
                NameObject("/DA"): TextStringObject("/Helv 12 Tf 0 g"),
            }
        )
    )
    page[NameObject("/Annots")] = ArrayObject([field])
    form.root_object[NameObject("/AcroForm")] = DictionaryObject(
        {NameObject("/Fields"): ArrayObject([field])}
    )
    form.write(workspace / "Entry.pdf")
    for tool, args in [
        (
            "create_pdf",
            {
                "filename": "Pair.pdf",
                "operations": [
                    {"op": "page", "title": "A"},
                    {"op": "page", "title": "B"},
                ],
            },
        ),
        (
            "create_xlsx",
            {
                "filename": "Stock.xlsx",
                "operations": [
                    {
                        "op": "sheet",
                        "sheet": "Sales",
                        "headers": ["Item", "Units"],
                        "rows": [["Pen", 3], ["Ink", 4], ["Paper", 6]],
                    }
                ],
            },
        ),
    ]:
        result = await client.call_tool(tool, args)
        assert not result.is_error, result.content[0].text

    failures = []
    for ext in ("pptx", "docx", "xlsx", "pdf"):
        seen = set()
        for action in ("create", "edit"):
            name = f"{action}-{ext}"
            guide = guides[name]
            main = (await skills.read_file(guide)).content.decode()
            refs = re.findall(r"\((references/[\w-]+\.md)\)", main)
            assert refs and set(refs) == {
                f"references/{p.name}"
                for p in (ROOT / "skills" / name / "references").glob("*.md")
            }
            for path in ["SKILL.md", *refs]:
                body = (await skills.read_file(guide, path)).content
                assert body == (ROOT / "skills" / name / path).read_bytes()
                examples = re.findall(r"```json\s*(.*?)```", body.decode(), re.S)
                assert examples
                for i, example in enumerate(examples):
                    args = json.loads(example)
                    seen.update(op["op"] for op in args["operations"])
                    if path == "SKILL.md" and i == 0:
                        continue  # already executed in the primary round trip
                    result = await client.call_tool(f"{action}_{ext}", args)
                    if result.is_error:
                        failures.append((name, path, i, result.content[0].text))
                    else:
                        for doc in result.structured_content["documents"]:
                            assert (workspace / doc["name"]).is_file()
        assert seen == {
            op
            for t in (await client.list_tools()).tools
            if t.name in ("edit_" + ext, "create_" + ext)
            for op in t.input_schema["properties"]["operations"]["items"]["properties"][
                "op"
            ]["enum"]
        }
    assert not failures, failures
