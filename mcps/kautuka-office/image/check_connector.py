"""Run inside the offline Office image with its installed connector interpreter."""

import os
import tempfile
from pathlib import Path

from src.kautuka_office.skills_server import office_run_code

icon_bytes = office_run_code("javascript", """
const React = require("react");
const { renderToStaticMarkup } = require("react-dom/server");
const { FaShip } = require("react-icons/fa");
const svg = renderToStaticMarkup(React.createElement(FaShip, {size: 128}));
require("sharp")(Buffer.from(svg)).png().toBuffer().then(data => console.log(data.length));
""")
assert int(icon_bytes.content[0].text) > 0

result = office_run_code("python", """
import subprocess
from pathlib import Path

from docx import Document
from openpyxl import Workbook, load_workbook
from pdf2image import convert_from_path
from pptx import Presentation

deck = Presentation()
deck.slides.add_slide(deck.slide_layouts[0]).shapes.title.text = "HARBOUR CLEANUP"
deck.save("deck.pptx")

brief = Document()
brief.add_heading("HARBOUR CLEANUP", 0)
brief.save("brief.docx")

costs = Workbook()
costs.active.append([20, 30, "=SUM(A1:B1)"])
costs.save("costs.xlsx")

Path("out").mkdir()
for target, files in [("pdf", ["deck.pptx", "brief.docx"]), ("xlsx", ["costs.xlsx"])]:
    subprocess.run(["soffice", "--headless", "--convert-to", target, "--outdir", "out", *files], check=True)
assert load_workbook("out/costs.xlsx", data_only=True).active["C1"].value == 50

for name in ("brief", "deck"):
    page, = convert_from_path(f"out/{name}.pdf", dpi=120)
    page.save("page.png")
    text = subprocess.check_output(["tesseract", "page.png", "stdout"], text=True)
    assert "HARBOUR CLEANUP" in text.upper(), text
    print(name, text.strip())
""")
print(result.content[0].text)

# These examples use native programs unavailable to the portable stdio tests.
with tempfile.TemporaryDirectory() as workspace:
    os.environ["KAUTUKA_AGENT_FILES"] = workspace
    for name in ("xlsx", "pdf"):
        for action in ("create", "edit", "check"):
            source = Path("skills", name, action + ".md").read_text(encoding="utf-8")
            code = source.split("```python\n", 1)[1].split("```", 1)[0]
            result = office_run_code("python", code)
        if name == "xlsx":
            assert result.content[0].text.strip().endswith("35")
        else:
            assert result.content[1].mime_type == "image/png"
