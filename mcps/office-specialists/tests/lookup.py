import asyncio
import json

from server import app, root


async def check():
    functions = {tool.name for tool in await app.list_tools()}
    (name,) = functions.intersection(
        {"find_documents", "find_presentations", "find_workbooks"}
    )
    suffix = {
        "find_documents": "docx",
        "find_presentations": "pptx",
        "find_workbooks": "xlsx",
    }[name]

    async def find(q):
        result = await app.call_tool(name, {"query": q})
        return json.loads(result.content[0].text)

    assert (await find(""))["files"] == []
    (root / "attachments").mkdir()
    base = "Team." + suffix
    for folder in [root, root / "attachments"]:
        (folder / base).touch()
    (root / ("link." + suffix)).symlink_to(root / base)
    (root / (".hidden." + suffix)).touch()
    (root / "Team.txt").touch()
    assert set((await find("TEAM"))["files"]) == {
        "/workspace/" + base,
        "attachments/" + base,
    }
    for i in range(25):
        (root / f"Report {i}.{suffix}").touch()
    assert len((await find(""))["files"]) == 20
    assert (await find(""))["more"]
    assert (await find(base))["files"]
    print(name, "passed")


asyncio.run(check())
