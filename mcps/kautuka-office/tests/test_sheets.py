"""Independent reader checks for authored and externally produced workbooks."""

from io import BytesIO
from zipfile import ZipFile
import unittest

import openpyxl
from openpyxl.chart import BarChart, Reference
from openpyxl.styles import PatternFill
from openpyxl.worksheet.table import Table

from kautuka_office import sheets

CREATE = {
    "op": "sheet",
    "sheet": "Quarterly sales",
    "title": "Quarterly sales overview",
    "headers": ["Month", "Units", "Price", "Revenue"],
    "rows": [
        ["May", 3, 10, {"formula": "=B6*C6"}],
        ["June", 4, 10, {"formula": "=B7*C7"}],
    ],
    "totals": ["Revenue"],
    "formats": {"Revenue": "$#,##0.00"},
    "chart": {
        "type": "column",
        "category": "Month",
        "series": ["Revenue"],
        "title": "Monthly revenue",
    },
}


def read(data, cached=False):
    return openpyxl.load_workbook(BytesIO(data), data_only=cached).active


def external():
    book = openpyxl.Workbook()
    ws = book.active
    ws.title = "Planning"
    for r in (["Category", "Budget"], ["Studio", 80], ["Events", 110]):
        ws.append(r)
    ws["D2"] = "=SUM(B2:B3)"
    ws["B2"].fill = PatternFill("solid", fgColor="447788")
    ws.add_table(Table(displayName="ExternalBudget", ref="A1:B3"))
    chart = BarChart()
    chart.add_data(
        Reference(ws, min_col=2, min_row=1, max_row=3), titles_from_data=True
    )
    chart.set_categories(Reference(ws, min_col=1, min_row=2, max_row=3))
    ws.add_chart(chart, "F4")
    note = book.create_sheet("Notes")
    note["A2"] = "Keep this signed-off note"
    out = BytesIO()
    book.save(out)
    return out.getvalue()


class SpreadsheetTests(unittest.TestCase):
    def test_chart_series_requires_flat_header_names(self):
        for invalid in ([["Total"]], "Total", ["Unknown"]):
            with self.subTest(invalid=invalid), self.assertRaisesRegex(ValueError, "flat list"):
                sheets.render(None, [CREATE | {"chart": CREATE["chart"] | {"series": invalid}}], {})

    def test_create_then_edit(self):
        original = sheets.render(
            None, [CREATE], {"accent": "F9DB71", "font": "Georgia"}
        )
        ws = read(original)
        self.assertEqual(ws["D6"].value, "=B6*C6")
        self.assertEqual(read(original, True)["D3"].value, 70)
        self.assertEqual(ws["A1"].font.name, "Georgia")
        self.assertEqual(ws["A5"].font.color.rgb[-6:], "000000")
        edit = sheets.render(
            original,
            [{"op": "set_cell", "sheet": ws.title, "cell": "C6", "value": 12}],
            {},
        )
        self.assertEqual(read(edit, True)["D3"].value, 76)
        self.assertEqual(read(original, True)["D3"].value, 70)
        series = read(edit)._charts[0].series[0]
        self.assertEqual([v.v for v in series.val.numRef.numCache.pt], [36, 40])
        edited = sheets.render(
            edit,
            [
                {
                    "op": "append_rows",
                    "sheet": ws.title,
                    "table": "Data1",
                    "rows": [["July", 5, 12, {"formula": "=B8*C8"}]],
                }
            ],
            {},
        )
        self.assertEqual(read(edited, True)["D3"].value, 136)
        self.assertEqual(read(edited)["D3"].value, "=SUM(D6:D8)")
        self.assertEqual(read(edited).tables["Data1"].ref, "A5:D8")
        self.assertTrue(read(edited)._charts[0].series[0].val.numRef.f.endswith("$D$8"))
        shortened = sheets.render(
            edited,
            [
                {
                    "op": "remove_last_rows",
                    "sheet": ws.title,
                    "table": "Data1",
                    "count": 2,
                }
            ],
            {},
        )
        self.assertEqual(read(shortened, True)["D3"].value, 36)
        self.assertEqual(read(shortened).tables["Data1"].ref, "A5:D6")

    def test_foreign_chart_table_and_untouched_sheet(self):
        source = external()
        changes = [
            {"op": "set_cell", "sheet": "Planning", "cell": "B2", "value": 90},
            {
                "op": "append_rows",
                "sheet": "Planning",
                "table": "ExternalBudget",
                "rows": [["Print", 12]],
            },
        ]
        edited = sheets.render(source, changes, {})
        ws = read(edited)
        self.assertEqual(read(edited, True)["D2"].value, 212)
        self.assertEqual(ws["B2"].fill.fgColor.rgb, "00447788")
        chart = ws._charts[0].series[0]
        self.assertEqual(
            [p.v for p in chart.cat.strRef.strCache.pt], ["Studio", "Events", "Print"]
        )
        self.assertEqual([p.v for p in chart.val.numRef.numCache.pt], [90, 110, 12])
        with ZipFile(BytesIO(source)) as a, ZipFile(BytesIO(edited)) as b:
            self.assertEqual(a.namelist(), b.namelist())
            for name in a.namelist():
                if name not in {
                    "xl/worksheets/sheet1.xml",
                    "xl/charts/chart1.xml",
                    "xl/tables/table1.xml",
                }:
                    self.assertEqual(a.read(name), b.read(name), name)
        self.assertEqual(
            sheets.inspect(edited)["sheets"][0]["tables"][0]["ref"], "A1:B4"
        )

    def test_refuse_unsupported_or_conflicting_changes(self):
        source = external()
        for change in [
            {"op": "set_cell", "cell": "B1", "value": "NewHeader"},
            {"op": "set_cell", "cell": "D2", "value": {"formula": "=NOW()"}},
            {"op": "remove_last_rows", "table": "ExternalBudget", "count": 2},
        ]:
            with self.subTest(change=change), self.assertRaises(ValueError):
                sheets.render(source, [{"sheet": "Planning", **change}], {})
        occupied = sheets.render(
            source,
            [{"op": "set_cell", "sheet": "Planning", "cell": "B4", "value": "Retain"}],
            {},
        )
        with self.assertRaisesRegex(ValueError, "occupied"):
            sheets.render(
                occupied,
                [
                    {
                        "op": "append_rows",
                        "sheet": "Planning",
                        "table": "ExternalBudget",
                        "rows": [["Print", 12]],
                    }
                ],
                {},
            )

    def test_remove_first_record_then_append(self):
        source = external()
        data = sheets.render(
            source,
            [
                {
                    "op": "remove_rows",
                    "sheet": "Planning",
                    "table": "ExternalBudget",
                    "index": 1,
                    "count": 1,
                },
                {
                    "op": "append_rows",
                    "sheet": "Planning",
                    "table": "ExternalBudget",
                    "rows": [["Print", 12]],
                },
            ],
            {},
        )
        ws = read(data, True)
        self.assertEqual(
            [ws["A2"].value, ws["A3"].value, ws["D2"].value], ["Events", "Print", 122]
        )
        self.assertEqual(
            [p.v for p in ws._charts[0].series[0].val.numRef.numCache.pt], [110, 12]
        )

    def test_cross_sheet_and_structured_totals(self):
        book = openpyxl.load_workbook(BytesIO(external()))
        summary = book["Notes"]
        summary["B1"] = "=SUM('Planning'!$B$2:$B$3)"
        summary["B2"] = "=SUM(ExternalBudget[Budget])"
        summary["B3"] = "=Planning!D2+B2"
        out = BytesIO()
        book.save(out)
        edited = sheets.render(
            out.getvalue(),
            [
                {
                    "op": "update_record",
                    "sheet": "Planning",
                    "table": "ExternalBudget",
                    "key": "Category",
                    "equals": "Events",
                    "column": "Budget",
                    "value": 130,
                },
                {
                    "op": "remove_record",
                    "sheet": "Planning",
                    "table": "ExternalBudget",
                    "key": "Category",
                    "equals": "Studio",
                },
                {
                    "op": "append_rows",
                    "sheet": "Planning",
                    "table": "ExternalBudget",
                    "rows": [["Spring", 30], ["Winter", 25]],
                },
            ],
            {},
        )
        summary = openpyxl.load_workbook(BytesIO(edited), data_only=True)["Notes"]
        self.assertEqual([summary[f"B{i}"].value for i in (1, 2, 3)], [185, 185, 370])
        formulas = openpyxl.load_workbook(BytesIO(edited))["Notes"]
        self.assertEqual(formulas["B1"].value, "=SUM('Planning'!$B$2:$B$4)")
        self.assertEqual(formulas["B2"].value, "=SUM(ExternalBudget[Budget])")

    def test_min_max_inputs_update_linked_formulas_totals_and_chart(self):
        inputs = {
            "op": "sheet",
            "sheet": "Sam's rates, USD",
            "headers": ["Group", "Price"],
            "rows": [["First", 9], ["Second", 2]],
        }
        price = "'Sam''s rates, USD'!$B$6"
        rows = [
            ["Red", 4, 8, {"formula": "=MAX(B6,C6)"}],
            ["Blue", 7, 10, {"formula": f"=MIN(C7, {price}, 12)"}],
        ]
        linked = {
            "op": "sheet",
            "sheet": "Report",
            "headers": ["Group", "Value"],
            "rows": [["Overall", {"formula": f"=MAX({price},'Quarterly sales'!D3)"}]],
        }
        original = sheets.render(None, [CREATE | {"rows": rows}, inputs, linked], {})
        self.assertEqual(read(original)["D7"].value, f"=MIN(C7, {price}, 12)")
        edited = sheets.render(
            original,
            [{"op": "set_cell", "sheet": inputs["sheet"], "cell": "B6", "value": 3}],
            {},
        )
        for data, expected in ((original, 9), (edited, 3)):
            book = openpyxl.load_workbook(BytesIO(data), data_only=True)
            self.assertEqual(book.active["D6"].value, 8)
            self.assertEqual(book.active["D7"].value, expected)
            self.assertEqual(book.active["D3"].value, 8 + expected)
            self.assertEqual(book["Report"]["B6"].value, 8 + expected)
            series = book.active._charts[0].series[0]
            self.assertEqual([p.v for p in series.val.numRef.numCache.pt], [8, expected])

    def test_min_max_reject_unsupported_operands_and_deleted_references(self):
        original = external()
        cell = {"op": "set_cell", "sheet": "Notes", "cell": "B1"}
        for expr in (
            "=MIN(B1,1)", "=MAX(Planning!B2,Missing!B3)", "=MIN(1,2+3)",
            "=MIN(1,,2)", "=MIN(1,)", "=MAX(1,NOW())", "=MAX(A1,XFE1)",
            "=MIN(1,'[External.xlsx]Planning'!A1)",
        ):
            with self.subTest(expr=expr), self.assertRaises(ValueError):
                sheets.render(original, [cell | {"value": {"formula": expr}}], {})
        linked = sheets.render(
            original, [cell | {"value": {"formula": "=min( A1, A2, 'Planning'!$B$3 )"}}], {}
        )
        # Blank and text references are ignored, even when the numeric operand is positive.
        self.assertEqual(openpyxl.load_workbook(BytesIO(linked), data_only=True)["Notes"]["B1"].value, 110)
        with self.assertRaisesRegex(ValueError, "positional formulas"):
            sheets.render(
                linked,
                [{"op": "remove_last_rows", "sheet": "Planning", "table": "ExternalBudget", "count": 1}],
                {},
            )

    def test_overlap_partial_ranges_and_formula_dependencies_fail(self):
        for case in ("overlap", "partial", "positional", "bad_formula"):
            book = openpyxl.load_workbook(BytesIO(external()))
            ws = book.active
            if case == "overlap":
                ws["A4"] = "Other"
                ws["A5"] = "Keep"
                ws.add_table(Table(displayName="OtherTable", ref="A4:A5"))
            elif case == "partial":
                ws._charts[0].series[0].val.numRef.f = "'Planning'!$B$2:$B$2"
            elif case == "positional":
                book["Notes"]["B3"] = "=Planning!B2*2"
            else:
                ws["D2"] = "=MEDIAN(B2:B3)"
            out = BytesIO()
            book.save(out)
            op = (
                {"op": "remove_rows", "index": 1, "count": 1}
                if case == "positional"
                else {"op": "append_rows", "rows": [["New", 4]]}
            )
            with self.subTest(case=case), self.assertRaises(ValueError):
                sheets.render(
                    out.getvalue(),
                    [{"sheet": "Planning", "table": "ExternalBudget", **op}],
                    {},
                )

    def test_literals_restyle_and_untouched_style(self):
        new = {
            **CREATE,
            "rows": [
                ["{=B6*C6}", 3, 10, {"formula": "=B6*C6"}],
                ["=NOT_A_FORMULA()", 4, 10, {"formula": "=B7*C7"}],
            ],
        }
        data = sheets.render(None, [new], {})
        self.assertEqual(read(data)["A6"].data_type, "s")
        self.assertEqual(read(data)["A6"].value, "{=B6*C6}")
        theme = {
            "font": "Georgia",
            "accent": "FFDD77",
            "foreground": "222222",
            "background": "FFFFFF",
        }
        restyled = sheets.render(data, [{"op": "restyle"}], theme)
        ws = read(restyled)
        self.assertEqual(ws["A1"].font.name, "Georgia")
        self.assertEqual(ws["A1"].fill.fgColor.rgb, "FFFFDD77")
        self.assertEqual(ws["A1"].font.color.rgb, "FF000000")
        self.assertEqual(ws["D6"].value, "=B6*C6")
        self.assertEqual(read(restyled, True)["D3"].value, 70)
        self.assertEqual(read(data)["A1"].font.name, "Aptos")

    def test_bounded_formula_and_unknown_edits(self):
        src = external()
        for op in [
            {"op": "set_cell", "cell": "D2", "value": {"formula": "=SUM(B3:B1048576)"}},
            {"op": "set_cell", "cell": "B2", "value": 432109876543210987654},
            {"op": "set_cell", "cell": "B2", "value": 90, "rename": "ignored"},
            {
                "op": "remove_record",
                "table": "ExternalBudget",
                "key": "Category",
                "equals": "Missing",
            },
        ]:
            with self.subTest(op=op), self.assertRaises(ValueError):
                sheets.render(src, [{"sheet": "Planning", **op}], {})

    def test_wrap_long_cell_without_modifying_other_cells(self):
        src = external()
        value = "Night market tickets for members and invited guests"
        edited = sheets.render(
            src,
            [{"op": "set_cell", "sheet": "Planning", "cell": "A2", "value": value}],
            {},
        )
        ws = read(edited)
        self.assertEqual(ws["A2"].value, value)
        self.assertTrue(ws["A2"].alignment.wrap_text)
        self.assertGreater(ws.row_dimensions[2].height, 20)
        self.assertEqual(ws["A3"].value, "Events")
        self.assertEqual(ws["B2"].fill.fgColor.rgb, "00447788")

    def test_preserve_live_total_when_a_formula_is_passed_as_text(self):
        src = external()
        with self.assertRaisesRegex(ValueError, "disable calculation"):
            sheets.render(
                src,
                [
                    {
                        "op": "set_cell",
                        "sheet": "Planning",
                        "cell": "D2",
                        "value": "=SUM(ExternalBudget[Budget])",
                    }
                ],
                {},
            )
        changed = sheets.render(
            src,
            [
                {
                    "op": "set_cell",
                    "sheet": "Planning",
                    "cell": "D2",
                    "value": {"formula": "=SUM(ExternalBudget[Budget])"},
                }
            ],
            {},
        )
        self.assertEqual(read(changed)["D2"].value, "=SUM(ExternalBudget[Budget])")
        self.assertEqual(read(changed, True)["D2"].value, 190)

        literal = sheets.render(
            src,
            [
                {
                    "op": "set_cell",
                    "sheet": "Planning",
                    "cell": "D2",
                    "value": {"text": "=Not an active formula"},
                }
            ],
            {},
        )
        self.assertEqual(read(literal)["D2"].value, "=Not an active formula")
        self.assertEqual(read(literal)["D2"].data_type, "s")

    def test_external_missing_chart_categories_after_single_numeric_edit(self):
        revised = sheets.render(
            external(),
            [{"op": "set_cell", "sheet": "Planning", "cell": "B2", "value": 85}],
            {},
        )
        series = read(revised)._charts[0].series[0]
        self.assertEqual(
            [p.v for p in series.cat.strRef.strCache.pt], ["Studio", "Events"]
        )
        self.assertEqual([p.v for p in series.val.numRef.numCache.pt], [85, 110])

    def test_chart_edits_preserve_declared_overlay_and_separate_automatic_labels(self):
        for declared in (None, True, False):
            book = openpyxl.load_workbook(BytesIO(external()))
            chart = book.active._charts[0]
            chart.title = "Club budget"
            chart.legend.overlay = declared
            chart.title.overlay = declared
            out = BytesIO()
            book.save(out)
            data = sheets.render(
                out.getvalue(),
                [{"op": "set_cell", "sheet": "Planning", "cell": "B2", "value": 85}],
                {},
            )
            chart = read(data)._charts[0]
            self.assertEqual(chart.legend.overlay, bool(declared))
            self.assertEqual(chart.title.overlay, bool(declared))

    def test_editable_dashboard_charts_and_moveable_supplied_picture(self):
        from PIL import Image

        picture = BytesIO()
        Image.new("RGB", (200, 80), "#12675e").save(picture, format="PNG")
        op = {
            "op": "sheet",
            "sheet": "Club",
            "headers": ["Month", "Tickets", "Visitors"],
            "rows": [["May", 12, 30], ["June", 18, 40]],
            "totals": ["Tickets"],
            "charts": [
                {
                    "type": "column",
                    "category": "Month",
                    "series": ["Tickets"],
                    "position": "beside",
                    "width": 400,
                    "height": 210,
                },
                {
                    "type": "line",
                    "category": "Month",
                    "series": ["Visitors"],
                    "position": "below",
                    "width": 320,
                    "height": 200,
                },
            ],
            "asset": picture.getvalue(),
            "image": {
                "position": "M1",
                "width": 90,
                "height": 40,
                "description": "Club badge",
            },
        }
        src = sheets.render(None, [op], {})
        ws = read(src)
        self.assertEqual(len(ws._charts), 2)
        self.assertEqual(len(ws._images), 1)
        self.assertEqual(ws._images[0]._data(), picture.getvalue())
        below = ws._charts[1].anchor._from.row
        revised = sheets.render(
            src,
            [
                {
                    "op": "append_rows",
                    "sheet": "Club",
                    "table": "Data1",
                    "rows": [["July", 20, 42], ["August", 24, 52], ["Sep", 22, 50]],
                }
            ],
            {},
        )
        edited = read(revised)
        self.assertEqual(edited.tables["Data1"].ref, "A5:C10")
        for chart, values in zip(
            edited._charts, ([12, 18, 20, 24, 22], [30, 40, 42, 52, 50])
        ):
            series = chart.series[0]
            self.assertEqual([p.v for p in series.val.numRef.numCache.pt], values)
            self.assertTrue(series.val.numRef.f.endswith("$10"))
        self.assertGreater(edited._charts[1].anchor._from.row, below)
        self.assertGreaterEqual(edited._charts[1].anchor._from.row, 10)
        self.assertEqual(edited._images[0]._data(), picture.getvalue())

    def test_drawing_overlap_is_an_explicit_failure(self):
        chart = {"category": "Month", "series": ["Revenue"]}
        for positions in (["A1"], ["A6"], ["F5", "G6"], ["A999999"]):
            op = {k: v for k, v in CREATE.items() if k != "chart"}
            op["charts"] = [{**chart, "position": pos} for pos in positions]
            with self.subTest(positions=positions), self.assertRaises(ValueError):
                sheets.render(None, [op], {})

def test_explicit_table_names_survive_record_edits_and_preserve_default_names():
    operation = {"op": "sheet", "sheet": "Sales", "headers": ["Item", "Count"],
                 "rows": [["Pen", 3]], "totals": ["Count"],
                 "chart": {"category": "Item", "series": ["Count"]}}
    original = sheets.render(None, [operation | {"table": "SalesTable"}], {})
    assert list(read(original).tables) == ["SalesTable"]
    updated = sheets.render(original, [{"op": "update_record", "sheet": "Sales", "table": "SalesTable",
                                       "key": "Item", "equals": "Pen", "column": "Count", "value": 7}], {})
    assert list(read(updated).tables) == ["SalesTable"]
    assert read(updated, True)["B3"].value == 7 and read(original, True)["B3"].value == 3
    assert read(updated)._charts[0].series[0].val.numRef.numCache.pt[0].v == 7
    reserved = sheets.render(None, [operation, operation | {"sheet": "Orders", "table": "Data1"}], {})
    wb = openpyxl.load_workbook(BytesIO(reserved))
    assert list(wb["Sales"].tables) == ["Data2"] and list(wb["Orders"].tables) == ["Data1"]


def test_invalid_and_duplicate_named_excel_tables_are_rejected():
    import pytest
    for name in ("1bad", "", "Jan sales", "R", "r1c1", "C4", "XFD1048576", "A" * 256, None):
        with pytest.raises(ValueError, match="Excel table name"):
            sheets.render(None, [CREATE | {"table": name}], {})
    with pytest.raises(ValueError, match="distinct"):
        sheets.render(None, [CREATE | {"table": "SalesTable"},
                             CREATE | {"sheet": "Other", "table": "SALESTABLE"}], {})
