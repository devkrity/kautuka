from io import BytesIO

import openpyxl
import pytest

from kautuka_office import sheets
from kautuka_office.sheet_recovery import hints


@pytest.mark.parametrize("arguments,expected", [
    ({"operations": [{"op": "update_record", "100": "secret"}]}, ("Remove numeric field", '"value"', "top-level source")),
    ({"operations": [{"op": "remove_record", "value": "secret"}]}, ("top-level source", "key (column header)", "equals")),
    ({"source": "file.xlsx", "operations": [{"op": "remove_rows", "rows": [1]}]}, ("one-based data row", "count")),
    ({"operations": [{"op": "set_cell", "source": "secret", "cell": "B3"}]}, ("top-level source", "A1 address", "value")),
    ({"source": "file.xlsx", "operations": [{"op": "remove_row", "rows": [1]}]}, ("remove_record", "remove_rows")),
    ({"source": "file.xlsx", "operations": [{"op": "append_rows", "rows": [[1]]}]}, ("sheet", "table", "header order")),
])
def test_malformed_edits_offer_complete_syntax_without_repeating_attachment_data(arguments, expected):
    guidance = " ".join(hints(arguments))
    assert all(fragment in guidance for fragment in expected)
    assert "secret" not in guidance
    assert len(guidance) <= 200


def test_hints_ignore_other_errors_and_unstructured_arguments():
    valid = {"source": "source.xlsx", "operations": [
        {"op": "remove_record", "sheet": "Sales", "table": "Tickets", "key": "Month", "equals": "Jan"},
        {"op": "append_rows", "sheet": "Sales", "table": "Tickets", "rows": [["Apr", 150]]},
    ]}
    for arguments in (valid, None, [], {"operations": [{"op": []}, None]}, {"operations": [{"op": "sheet"}]}):
        assert hints(arguments) == []


def test_corrected_record_batch_preserves_source_and_returns_the_complete_revision():
    source = sheets.render(None, [dict(op="sheet", sheet="Sales", table="Tickets", headers=["Month", "Tickets"],
                                       rows=[["January", 80], ["February", 120], ["March", 95]],
                                       totals=["Tickets"], chart={"category": "Month", "series": ["Tickets"]})], {})
    remove = dict(op="remove_record", sheet="Sales", table="Tickets", key="Month", equals="January")
    append = dict(op="append_rows", sheet="Sales", table="Tickets", rows=[["April", 150]])
    for malformed, message in [(remove | {"key": "January"}, "key column"),
                                (remove | {"sheet": "Missing"}, "worksheet"),
                                (append | {"table": "Missing"}, "table")]:
        with pytest.raises(ValueError, match=message):
            sheets.render(source, [remove, malformed], {})
    def verify(data, months, total):
        ws = openpyxl.load_workbook(BytesIO(data), data_only=True).active
        values = list(ws.values)
        assert [row[0] for row in values if row[0] in {"January", "February", "March", "April"}] == months
        assert any(total in row for row in values)
        assert len(ws._charts) == 1
        assert sum(point.v for point in ws._charts[0].series[0].val.numRef.numCache.pt) == total
    verify(sheets.render(source, [remove, append], {}), ["February", "March", "April"], 365)
    verify(source, ["January", "February", "March"], 295)
