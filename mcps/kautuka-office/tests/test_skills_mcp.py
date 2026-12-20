"""Exercise the packaged connector over stdio with synthetic files only."""

import asyncio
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
        args=["-B", str(tmp_path / "package/src/kautuka_office/skills_server.py")],
        env={"KAUTUKA_AGENT_FILES": str(workspace), "CONNECTOR_SECRET": "private",
             "NPM_CONFIG_REGISTRY": "http://proxy.test/npm/", "PIP_INDEX_URL": "http://proxy.test/simple/",
             "PIP_TRUSTED_HOST": "proxy.test", "UV_INDEX_URL": "http://proxy.test/simple/",
             "UV_DEFAULT_INDEX": "http://proxy.test/simple/"})

    async def exercise():
        async with Client(command, extensions=[SkillsClientExtension()]) as client:
            skills = client.extension(SkillsClientExtension)
            result = await skills.list_skills()
            assert {s.frontmatter["name"] for s in result.skills} == {"pptx", "pdf", "docx", "xlsx"}
            for skill in result.skills:
                name = skill.frontmatter["name"]
                assert (await skills.read_file(skill)).content == (ROOT / "skills" / name / "SKILL.md").read_bytes()
            assert [tool.name for tool in (await client.list_tools()).tools] == ["office_run_code"]
            for language, code in [
                ("javascript", """
const assert = require("node:assert/strict");
assert.equal(process.env.NPM_CONFIG_REGISTRY, "http://proxy.test/npm/");
assert.equal(process.env.CONNECTOR_SECRET, undefined);
const Pptx = require("pptxgenjs"), d = require("docx");
const p = new Pptx();
p.addSlide().addText("Test");
p.writeFile({fileName:"test.pptx"});
d.Packer.toBuffer(new d.Document({sections:[{children:[new d.Paragraph("Test")]}]}))
.then(b => require("fs").writeFileSync("test.docx", b));
"""),
                ("python", """
import os, shutil, subprocess
assert os.environ["PIP_INDEX_URL"] == os.environ["UV_INDEX_URL"] == os.environ["UV_DEFAULT_INDEX"] == "http://proxy.test/simple/"
assert os.environ["PIP_TRUSTED_HOST"] == "proxy.test"
assert "CONNECTOR_SECRET" not in os.environ
from openpyxl import Workbook
subprocess.run([shutil.which("python"), os.environ["SKILLS_DIR"] + "/pptx/scripts/office/validate.py", "--help"], check=True)
from reportlab.pdfgen.canvas import Canvas
w = Workbook()
w.active["A1"] = "Test"
w.save("test.xlsx")
c = Canvas("test.pdf")
c.drawString(10, 10, "Test")
c.save()
""")]:
                response = await client.call_tool("office_run_code", {"language": language, "code": code})
                assert not response.is_error, response
            for skill in result.skills:
                assert b"```" not in (await skills.read_file(skill)).content
                for section in ("create", "edit", "check"):
                    path = section + ".md"
                    sample = (await skills.read_file(skill, path)).content.decode()
                    assert sample.count("```") == 2
                    language, code = sample.split("```")[1].split("\n", 1)
                    if section == "check" and skill.frontmatter["name"] in ("xlsx", "pdf"):
                        continue  # Native tools are exercised inside the Fedora image.
                    response = await client.call_tool("office_run_code", {
                        "language": {"js": "javascript", "python": "python"}[language], "code": code})
                    assert not response.is_error, response
            preview = await client.call_tool("office_run_code", {"language": "python", "code": """
from PIL import Image
import os
Image.new("RGB", (40, 40), "blue").save(os.environ["OFFICE_PREVIEW"])
print("ok")
"""})
            assert preview.content[0].text.strip() == "ok"
            assert preview.content[1].mime_type == "image/png"
            for data in ["b'bad'", "b'x' * 245761"]:
                invalid = await client.call_tool("office_run_code", {"language": "python",
                    "code": f"import os; open(os.environ['OFFICE_PREVIEW'], 'wb').write({data})"})
                assert len(invalid.content) == 2 and "Preview unavailable" in invalid.content[1].text
            error = await client.call_tool("office_run_code", {"language": "python", "code": "raise ValueError('bad input')"})
            assert error.is_error and "ValueError: bad input" in error.content[0].text

    asyncio.run(exercise())
    assert Document(workspace / "test.docx").paragraphs[0].text == "Test"
    assert Presentation(workspace / "test.pptx").slides[0].shapes[0].text == "Test"
    assert load_workbook(workspace / "test.xlsx").active["A1"].value == "Test"
    assert PdfReader(workspace / "test.pdf").pages[0].extract_text().strip() == "Test"
    assert Document(workspace / "Report.docx").paragraphs[0].text == "Summary"
    assert Presentation(workspace / "Deck.pptx").slides[0].shapes[0].text == "Summary"
