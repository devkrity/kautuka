"""Run inside the Word image with a writable disposable /workspace."""

from docx import Document
from mcp.server.mcpserver.exceptions import ToolError
from server import (
    Change,
    Table,
    Text,
    create_document,
    edit_document,
    inspect_document,
    root,
)

a = create_document(
    "Brief.docx",
    "Project brief",
    [
        Text(text="Scope", style="Heading 1"),
        Text(text="Pilot", bold=True),
        Table(rows=[["Item", "Cost"], ["Design", "$100"]]),
    ],
    compact=True,
)
original = root / a["filename"]
doc = Document(original)
assert doc.sections[0].left_margin.inches == 0.7
assert doc.styles["Title"].font.size.pt == 20
doc.paragraphs[2].add_run(" project").italic = True
doc.save(original)
before = original.read_bytes()
b = edit_document(
    original.name,
    [
        Change(find="Pilot project", replace="Rollout"),
        Change(find="$100", replace="$250"),
    ],
)
assert b["filename"] == "Brief - Rev 2.docx" and b["revisions"] == 4
view = inspect_document(b["filename"])
assert view["paragraphs"][2] == "Rollout" and view["tables"][0][1][1] == "$250", view
doc = Document(root / b["filename"])
doc.revisions.reject_all()
assert (
    doc.paragraphs[2].text == "Pilot project"
    and doc.tables[0].cell(1, 1).text == "$100"
)
assert doc.paragraphs[2].runs[0].bold and doc.paragraphs[2].runs[-1].italic
assert original.read_bytes() == before
assert 2 in view["bold_paragraphs"]
previous = set(root.iterdir())
try:
    edit_document(
        original.name,
        [
            Change(find="Scope", replace="Area"),
            Change(find="Does not exist", replace="X"),
        ],
    )
except ToolError as exc:
    assert "TargetNotFoundError" in str(exc), str(exc)
else:
    raise AssertionError("A missing target must abort the whole batch")
assert set(root.iterdir()) == previous and original.read_bytes() == before
print(b, view)
