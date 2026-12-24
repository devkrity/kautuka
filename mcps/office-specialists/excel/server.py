"""Register the published Excel handlers directly with the MCP skills extension."""

import os
from contextlib import contextmanager
from functools import wraps
from pathlib import Path
from tempfile import TemporaryDirectory

from excel_mcp.config import Limits
from excel_mcp.errors import ExcelMCPError, WorkbookError
from excel_mcp.operations.cells import write_range
from excel_mcp.operations.print_setup import FitToPages, PrintSetup, apply_print_setup
from excel_mcp.paths import PathPolicy
from excel_mcp.server import TOOL_MODULES, ToolRegistry
from excel_mcp.server.params import CellRef, SheetName, RangeRef
from excel_mcp.refs import parse_range
from excel_mcp.operations.formatting import CellFormat, format_range
from excel_mcp.values import CellValue
from excel_mcp.workspace import Workspace, get_sheet
from mcp.extensions.skills.server import Skills
from mcp.server import MCPServer
from pydantic import BaseModel, Field
from storage.attachments import MAX_FILE, Attachments, leaf
from storage.working import save

from discovery import register_lookup
from tool_errors import report_errors

root = Path(os.getenv("KAUTUKA_AGENT_FILES") or "/workspace")
skills = Path(__file__).with_name("skills")
app = MCPServer("excel", extensions=[Skills(skills)])
register_lookup(app, root, ".xlsx", "find_workbooks")


def invalidate_chart_caches(book):
    # openpyxl serializes old imported caches verbatim. Keep the native
    # references, leave literal series and linked external workbooks alone.
    for sheet in book:
        for chart in sheet._charts:
            for series in chart.series:
                for field in ("val", "cat", "xVal", "yVal", "bubbleSize", "tx"):
                    source = getattr(series, field, None)
                    for kind in ("num", "str", "multiLvlStr"):
                        ref = getattr(source, kind + "Ref", None)
                        if ref is not None and ref.f and "[" not in ref.f:
                            setattr(ref, kind + "Cache", None)


def fit_width(sheet):
    apply_print_setup(sheet, PrintSetup(fit_to_pages=FitToPages(wide=1, tall=0)))


class StagingWorkspace(Workspace):
    def create(self, raw_path, sheets, *, overwrite):
        path = super().create(raw_path, sheets, overwrite=overwrite)
        with self.edit(raw_path) as book:
            for sheet in book.worksheets:
                fit_width(sheet)
        return path

    @contextmanager
    def edit(self, raw_path):
        with super().edit(raw_path) as book:
            existing = set(book.worksheets)
            yield book
            for sheet in book.worksheets:
                if sheet not in existing:
                    fit_width(sheet)
            invalidate_chart_caches(book)


limits = Limits(max_file_bytes=MAX_FILE)
workspace = Workspace(PathPolicy([root]), limits, allow_macro_workbooks=False)
scratch = TemporaryDirectory()
staging = StagingWorkspace(
    PathPolicy([Path(scratch.name)]), limits, allow_macro_workbooks=False
)


def publish_edit(operation):
    # The upstream function only sees a private copy. A failed operation
    # never changes either the source file or an existing chat link.
    @wraps(operation)
    def run(path, **kwargs):
        try:
            name = leaf(Path(path).name)
            creating = operation.__name__ == "create_workbook"
            if creating and (name != path or not name.lower().endswith(".xlsx")):
                raise ValueError("Use a working filename ending in .xlsx")
            with TemporaryDirectory(dir=scratch.name) as tmp:
                candidate = Path(tmp) / "work.xlsx"
                if not creating:
                    candidate.write_bytes(Attachments(root).read(path, {"xlsx"}))
                result = operation(path=str(candidate), **kwargs)
                receipt = (
                    result.model_dump(exclude_defaults=True)
                    if isinstance(result, BaseModel)
                    else result
                )
                receipt["path"] = save(root, name, candidate.read_bytes())
                return receipt
        except (ValueError, OSError) as exc:
            raise WorkbookError(str(exc)) from exc

    run.__doc__ = (
        operation.__doc__ or ""
    ) + " Saves a new file. Use the returned path for subsequent operations."
    return run


class RevisionTools(ToolRegistry):
    def writer(self, title):
        register = super().writer(title)
        return lambda fn: register(publish_edit(fn))

    def destroyer(self, title):
        register = super().destroyer(title)
        return lambda fn: register(publish_edit(fn))


readers = ToolRegistry(
    app,
    True,
    frozenset(["describe_workbook", "describe_sheet", "read_range", "trace_formula"]),
)
writers = RevisionTools(
    app,
    False,
    frozenset(
        [
            "create_workbook",
            "create_sheet",
            "write_range",
            "insert_rows_or_columns",
            "copy_range",
            "set_sheet_layout",
            "create_chart",
            "delete_chart",
        ]
    ),
)
for module in TOOL_MODULES:
    module.register(readers, workspace)
    module.register(writers, staging)


class RangeStyle(BaseModel, extra="forbid"):
    range: RangeRef
    style: CellFormat


@app.tool()
@report_errors(ExcelMCPError)
@publish_edit
def format_ranges(path: str, sheet: SheetName, formats: list[RangeStyle]) -> dict:
    """Format one or more ranges on a sheet in order. Send all styles together for one revision."""
    if not formats or len(formats) > 100:
        raise ValueError("Supply 1 to 100 ranges.")
    with staging.edit(path) as book:
        target = get_sheet(book, sheet)
        remaining = limits.max_cells
        for item in formats:
            area = parse_range(item.range).within(remaining)
            format_range(target, item.range, item.style, remaining)
            remaining -= area.size
    return {"sheet": sheet, "formatted": len(formats)}


class Change(BaseModel, extra="forbid"):
    sheet: SheetName
    at: CellRef
    rows: list[list[CellValue]] = Field(min_length=1)


@app.tool()
@report_errors(ExcelMCPError)
@publish_edit
def revise_workbook(path: str, changes: list[Change]) -> dict:
    """Apply cell changes together in one new revision."""
    if not changes:
        raise ValueError("Supply at least one range.")
    with staging.edit(path) as book:
        for item in changes:
            write_range(
                get_sheet(book, item.sheet), item.at, item.rows, [], limits.max_cells
            )
    return {"ranges": len(changes)}


if __name__ == "__main__":
    app.run()
