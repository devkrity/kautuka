"""Run in each read-only image with a missing or read-only agent workspace."""

import asyncio
from pathlib import Path

from mcp.server.mcpserver.exceptions import ToolError
from server import app, root

cases = {
    "create_document": {"filename": "Denied.docx", "title": "Denied", "blocks": []},
    "create_workbook": {"path": "Denied.xlsx"},
    "create_presentation": {"filename": "Denied.pptx", "slides": [{"title": "Denied"}]},
}


async def main():
    before = set(root.iterdir()) if root.exists() else set()
    names = {tool.name for tool in await app.list_tools()}
    (tool,) = names.intersection(cases)
    declared = set()
    for skill in Path("skills").glob("*/SKILL.md"):
        for line in skill.read_text().splitlines():
            if "kautuka-tools:" in line:
                declared.update(line.split(":", 1)[1].strip().strip('"').split())
    assert names - declared in (
        {"find_documents"},
        {"find_presentations"},
        {"find_workbooks"},
    )
    assert declared <= names
    try:
        result = await app.call_tool(tool, cases[tool])
    except ToolError as exc:
        assert any(
            message in str(exc).lower()
            for message in [
                "permission",
                "read-only",
                "can edit",
                "no such file",
                "could not save",
            ]
        ), str(exc)
    else:
        assert result.is_error
    assert (set(root.iterdir()) if root.exists() else set()) == before
    print(
        tool,
        "blocked as expected",
        len(names),
        "tools, one lookup visible before skill loading",
    )


asyncio.run(main())
