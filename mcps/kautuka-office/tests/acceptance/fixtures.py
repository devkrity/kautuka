"""Generate independent, editable fixtures using public file formats, without the connector."""
from pathlib import Path
from hashlib import sha256

from docx import Document
from docx.shared import RGBColor
from openpyxl import Workbook
from openpyxl.chart import BarChart, Reference
from openpyxl.worksheet.table import Table, TableStyleInfo
from PIL import Image, ImageDraw
from pptx import Presentation
from pptx.chart.data import CategoryChartData
from pptx.enum.chart import XL_CHART_TYPE
from pptx.util import Inches
from reportlab.pdfgen import canvas

base = Path(__file__).resolve().parents[4] / "artifacts/office/fixtures"
base.mkdir(parents=True, exist_ok=True)

doc = Document()
doc.sections[0].header.paragraphs[0].text = "RIVER CLUB   |   Field office"
doc.sections[0].footer.paragraphs[0].text = "Committee copy  •  RC-781"
doc.styles["Heading 1"].font.color.rgb = RGBColor.from_string("893647")
doc.add_heading("Saturday river cleanup", 0)
doc.add_heading("Schedule", 1)
doc.add_paragraph("Meet at North Pier at 9 am. Finish by noon.")
doc.add_paragraph("Bring gloves and water.")
doc.add_heading("Volunteers", 1)
table = doc.add_table(0, 2, style="Light Shading Accent 3")
for row in (("Volunteer", "Role"), ("Jo", "Sign-in"), ("Mel", "Equipment")):
    for cell, text in zip(table.add_row().cells, row):
        cell.text = text
doc.add_paragraph("Keep the gate clear for the ranger.")
doc.save(base / "Guide.docx")

book = Workbook()
sheet = book.active
sheet.title = "Fundraiser"
sheet["A1"] = "River Club fundraiser"
sheet["E1"] = "=SUM(B4:B6)"
sheet["D1"] = "Total"
sheet.append([])
for pair in (("Month", "Tickets"), ("January", 80), ("February", 110), ("March", 95)):
    sheet.append(pair)
sheet.column_dimensions["A"].width = 25
table = Table(displayName="Tickets", ref="A3:B6")
table.tableStyleInfo = TableStyleInfo(name="TableStyleMedium4", showRowStripes=True)
sheet.add_table(table)
chart = BarChart()
chart.title = "Tickets sold"
chart.add_data(Reference(sheet, min_col=2, min_row=3, max_row=6), titles_from_data=True)
chart.set_categories(Reference(sheet, min_col=1, min_row=4, max_row=6))
sheet.add_chart(chart, "D3")
book.create_sheet("Record")["A1"] = "Checked by Jo"
book["Record"].column_dimensions["A"].width = 20
book.save(base / "Guide.xlsx")

deck = Presentation()
for title, subtitle, note in (
    ("River cleanup", "River Club volunteers", "Thank the field team."),
    ("Bags collected", None, "May had 22 bags and June had 35."),
    ("Meet at North Pier", "Saturday cleanup", "Remind everyone to bring water."),
):
    slide = deck.slides.add_slide(deck.slide_layouts[0 if subtitle else 5])
    slide.shapes.title.text = title
    if subtitle:
        slide.placeholders[1].text = subtitle
    else:
        data = CategoryChartData()
        data.categories = ["May", "June"]
        data.add_series("Bags", [22, 35])
        slide.shapes.add_chart(XL_CHART_TYPE.COLUMN_CLUSTERED, Inches(1), Inches(2), Inches(8), Inches(4), data)
    slide.notes_slide.notes_text_frame.text = note
deck.save(base / "Guide.pptx")

for name, color in (("Old.png", "#006675"), ("New.png", "#862152")):
    pic = Image.new("RGB", (600, 200), color)
    draw = ImageDraw.Draw(pic)
    draw.ellipse((440, 20, 510, 90), fill="#fdd88b")
    draw.polygon([(0, 130), (180, 50), (380, 128), (600, 100), (600, 200), (0, 200)], fill="#8ad9bf")
    pic.save(base / name)

pdf = canvas.Canvas(str(base / "Guide.pdf"), pagesize=(600, 800), invariant=1)
for heading in ("River Club cleanup", "Draft", "Packing"):
    pdf.setFillColorRGB(0.1, 0.25, 0.4)
    pdf.setFont("Helvetica-Bold", 32)
    pdf.drawString(60, 720, heading)
    pdf.setFont("Helvetica", 16)
    if heading.startswith("River"):
        pdf.drawString(60, 645, "Meet at North Pier at 9 am on Saturday. Finish by noon.")
        pdf.drawImage(str(base / "Old.png"), 60, 420, 480, 160)
        pdf.drawString(60, 330, "Volunteer")
        pdf.acroForm.textfield(name="Volunteer", x=150, y=320, width=280, height=34)
    else:
        pdf.drawString(60, 650, "Bring gloves and water." if heading == "Packing" else "Awaiting committee review.")
    pdf.drawString(60, 48, "Committee copy  |  RC-781")
    pdf.showPage()
pdf.save()
pdf = canvas.Canvas(str(base / "Map.pdf"), pagesize=(600, 800), invariant=1)
pdf.drawString(60, 712, "River Club map")
pdf.line(60, 300, 400, 600)
pdf.save()

for file in sorted(base.iterdir()):
    print(file.name, sha256(file.read_bytes()).hexdigest())
