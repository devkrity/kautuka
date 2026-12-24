import asyncio
import json
import shutil
from pathlib import Path
from zipfile import ZipFile

from mcp.server.mcpserver.exceptions import ToolError
from server import app, root
from openpyxl import load_workbook


async def main():
    path = "payroll.xlsx"

    async def call(name, **args):
        nonlocal path
        source = root / path
        original = source.read_bytes() if source.exists() else None
        result = await app.call_tool(name, dict(path=path, **args))
        if original:
            assert source.read_bytes() == original, name
        assert not result.is_error, result.content
        receipt = json.loads(result.content[0].text)
        if name != "read_range":
            path = receipt["path"]
        return receipt

    if Path("/fixture/payroll.xlsx").exists():
        shutil.copyfile(Path("/fixture/payroll.xlsx"), root / path)
        original = (root / path).read_bytes()
        receipt = await app.call_tool(
            "revise_workbook",
            {
                "path": path,
                "changes": [{"sheet": "Payroll", "at": "C7", "rows": [[72000]]}],
            },
        )
        path = json.loads(receipt.content[0].text)["path"]
        assert path == "payroll - Rev 2.xlsx"

        assert (root / "payroll.xlsx").read_bytes() == original
        row = await call("read_range", sheet="Payroll", range="D7:G7")
        total = await call("read_range", sheet="Summary", range="F7")
        print(row, total)
        assert row["values"][0][:2] == [6000, 1131]
        assert row["values"][0][3] == 720 and total["values"] == [[9485]]
        with ZipFile(root / path) as z:
            assert (
                len([k for k in z.namelist() if k.startswith("xl/charts/chart")]) == 2
            )
            assert b"Payroll!$F$7:$F$16" in z.read("xl/charts/chart1.xml")
            assert b"Payroll!$I$7:$I$16" in z.read("xl/charts/chart2.xml")
    if Path("/fixture/cache.xlsx").exists():
        path = "cache.xlsx"
        shutil.copyfile("/fixture/cache.xlsx", root / path)
        with ZipFile(root / path) as z:
            assert b"72000" in z.read("xl/charts/chart1.xml")
        await call("write_range", sheet="Annual", at="B2", rows=[[90000]])
        with ZipFile(root / path) as z:
            chart = z.read("xl/charts/chart1.xml")
            assert b"72000" not in chart and b"$B$2:$B$3" in chart
        assert (await call("read_range", sheet="Annual", range="B2"))["values"] == [
            [90000]
        ]
        print("Imported chart references retained, stale cached salary removed")
    path = "small.xlsx"
    await call("create_workbook", sheets=["Team"])
    await call(
        "write_range",
        sheet="Team",
        at="A1",
        rows=[
            ["Employee", "Annual", "Monthly"],
            ["Jo", 72000, "=B2/12"],
            ["Mo", 60000, "=B3/12"],
            ["Total", None, "=SUM(C2:C3)"],
        ],
    )
    await call("insert_rows_or_columns", sheet="Team", axis="rows", start=3)
    await call("write_range", sheet="Team", at="A3", rows=[["Bo", 84000, "=B3/12"]])
    await call("create_chart", sheet="Team", chart_type="bar", at="F2", source="A1:B4")
    total = await call("read_range", sheet="Team", range="C5")
    print(total)
    with ZipFile(root / path) as z:
        assert "xl/charts/chart1.xml" in z.namelist()
    assert total["values"] == [[18000]]
    before = (root / path).read_bytes()
    before = set(root.glob("*.xlsx"))
    result = await call(
        "format_ranges",
        sheet="Team",
        formats=[
            {"range": "A1:C1", "style": {"bold": True}},
            {"range": "B2:B3", "style": {"number_format": "#,##0"}},
        ],
    )
    assert result["formatted"] == 2 and len(set(root.glob("*.xlsx")) - before) == 1
    await call("set_sheet_layout", sheet="Team", layout={"freeze_panes": "A2"})
    await call("create_sheet", new_name="Report")
    for sheet in load_workbook(root / path):
        assert sheet.sheet_properties.pageSetUpPr.fitToPage
        assert (sheet.page_setup.fitToWidth, sheet.page_setup.fitToHeight) == (1, 0)
    await call("copy_range", sheet="Team", range="A1:C1", at="A1", to_sheet="Report")
    before = (root / path).read_bytes()
    prior = path
    copy = await call("create_workbook", sheets=["Other"], overwrite=True)
    assert copy["path"] != prior
    path = prior
    changed = await call(
        "revise_workbook", changes=[{"sheet": "Team", "at": "B2", "rows": [[84000]]}]
    )
    assert changed["ranges"] == 1 and path != prior
    assert (root / prior).read_bytes() == before
    assert (await call("read_range", sheet="Team", range="C5"))["values"] == [[19000]]
    before = (root / path).read_bytes()
    previous = set(root.iterdir())

    try:
        await call(
            "revise_workbook",
            changes=[
                {"sheet": "Team", "at": "B2", "rows": [[99999]]},
                {"sheet": "Missing", "at": "B2", "rows": [[11111]]},
            ],
        )
    except ToolError as exc:
        assert "Missing" in str(exc), str(exc)
    else:
        raise AssertionError("A missing worksheet must abort the entire revision")
    assert previous == set(root.iterdir())
    assert (root / path).read_bytes() == before


asyncio.run(main())
