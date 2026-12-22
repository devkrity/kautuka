from mcp.server.mcpserver.exceptions import ToolError
from server import Presentation, Slide, create_presentation, edit_presentation, root

a = create_presentation(
    "Team",
    [
        Slide(title="Delivery"),
        Slide(title="Milestones", bullets=["Discovery", "Release"]),
        Slide(title="Orders", chart={"East": 4, "West": 8}),
        Slide(title="Teams", table=[["Office", "Leads"], ["North", "2"]]),
        Slide(title="Next", bullets=["Review results"]),
    ],
)
assert a["slides"] == 5
b = edit_presentation(a["filename"], theme="plum", clone_slide=3)
assert b["charts"] == 2 and b["slides"] == 6
c = edit_presentation(b["filename"], slide=4, find="Orders", replace="Forecast")
deck = Presentation(root / c["filename"])
assert deck.slides[2].shapes.title.text == "Orders"
assert deck.slides[3].shapes.title.text == "Forecast"
assert str(deck.slides[0].background.fill.fore_color.rgb) == "462547"
charts = [s.chart for p in deck.slides for s in p.shapes if s.has_chart]
assert all(tuple(ch.series[0].values) == (4, 8) for ch in charts)
assert len({ch.part.chart_workbook.xlsx_part.partname for ch in charts}) == 2
previous = set(root.iterdir())
try:
    edit_presentation(a["filename"], clone_slide=99)
except ToolError as exc:
    assert "No such slide" in str(exc)
else:
    raise AssertionError("Invalid slide must be rejected")
assert set(root.iterdir()) == previous
print(a, b, c)
