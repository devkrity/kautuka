"""Offline smoke test of the installed server using its own skill examples."""

import asyncio
import json
import tempfile
from pathlib import Path

from mcp import ClientSession
from mcp.shared.memory import create_client_server_memory_streams

from kautuka_office.server import build_server


async def check(workspace):
    office = build_server(workspace, {}, False)
    async with create_client_server_memory_streams() as (streams, peer), asyncio.TaskGroup() as group:
        group.create_task(office.run(*peer, office.create_initialization_options()))
        async with ClientSession(*streams) as client:
            await client.initialize()
            assert len((await client.list_tools()).tools) == 10
            for ext in ("docx", "xlsx", "pptx", "pdf"):
                for action in ("create", "edit"):
                    guide = (Path("skills") / f"{action}-{ext}" / "SKILL.md").read_text()
                    args = json.loads(guide.split("```json")[1].split("```")[0])
                    result = await client.call_tool(f"{action}_{ext}", args)
                    assert not result.is_error, result.content[0].text
                    saved = result.structured_content["documents"][0]["name"]
                    assert (workspace / saved).is_file()
                    assert (" - Rev 2." in saved) == (action == "edit")
                    assert any(item.type == "image" for item in result.content), result.structured_content
                    print(ext, action, saved)


with tempfile.TemporaryDirectory() as directory:
    asyncio.run(check(Path(directory)))
