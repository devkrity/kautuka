"""Exercise the packaged connector over stdio with synthetic files only."""

import asyncio
import json
from pathlib import Path
import subprocess
import sys
from zipfile import ZipFile

from docx import Document
from mcp import Client, StdioServerParameters
from mcp.extensions.skills.client import SkillsClientExtension
from openpyxl import load_workbook
from pptx import Presentation
from pypdf import PdfReader

ROOT = Path(__file__).resolve().parents[1]


def test_skills_and_connector_execution(tmp_path):
    target = tmp_path / "connector.mcpb"
    subprocess.run([sys.executable, str(ROOT / "build_mcpb.py"), "--output", str(target)], check=True)
    with ZipFile(target) as bundle:
        bundle.extractall(tmp_path / "package")
    workspace = tmp_path / "workspace"
    workspace.mkdir()
    command = StdioServerParameters(command=sys.executable,
        args=["-B", "-m", "kautuka_office.server"],
        env={"KAUTUKA_AGENT_FILES": str(workspace), "PYTHONPATH": str(tmp_path / "package/src")})

    async def exercise():
        async with Client(command, extensions=[SkillsClientExtension()]) as client:
            skills = client.extension(SkillsClientExtension)
            result = await skills.list_skills()
            guides = {s.frontmatter["name"]: s for s in result.skills}
            expected = {f"{action}-{ext}" for action in ("create", "edit")
                        for ext in ("docx", "xlsx", "pptx", "pdf")}
            assert set(guides) == expected
            names = {tool.name for tool in (await client.list_tools()).tools}
            assert names == {"inspect_document", "render_document"} | {n.replace("-", "_") for n in expected}
            for ext in ("docx", "xlsx", "pptx", "pdf"):
                for action in ("create", "edit"):
                    name = f"{action}-{ext}"
                    guide = (await skills.read_file(guides[name])).content
                    assert guide == (ROOT / "skills" / name / "SKILL.md").read_bytes()
                    args = json.loads(guide.decode().split("```json")[1].split("```")[0])
                    tool = name.replace("-", "_")
                    invalid = dict(args, source="unwanted." + ext) if action == "create" else {
                        "filename": "new." + ext, "operations": args["operations"]}
                    assert (await client.call_tool(tool, invalid)).is_error
                    result_file = await client.call_tool(tool, args)
                    assert not result_file.is_error, result_file.content[0].text
                    saved = result_file.structured_content["documents"][0]["name"]
                    assert (workspace / saved).is_file()
                    assert (" - Rev 2." in saved) == (action == "edit")
                    inspected = await client.call_tool("inspect_document", {"source": saved})
                    assert not inspected.is_error

    asyncio.run(exercise())
    assert Document(workspace / "Market - Rev 2.docx").paragraphs[-1].text == "Open Tuesday"
    assert load_workbook(workspace / "Sales - Rev 2.xlsx").active["B6"].value == 4
    deck = Presentation(workspace / "Market - Rev 2.pptx")
    chart = next(shape.chart for shape in deck.slides[2].shapes if shape.has_chart)
    assert [category.label for category in chart.plots[0].categories] == ["May", "June"]
    assert list(chart.series[0].values) == [80, 95]
    slide = deck.slides[1]
    assert any("Tuesday" in getattr(shape, "text", "") for shape in slide.shapes)
    assert "Friday" in PdfReader(workspace / "Market - Rev 2.pdf").pages[0].extract_text()
