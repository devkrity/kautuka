"""Local Gemma benchmark. One temporary workspace per invocation, one fresh context per prompt."""

import asyncio
from contextlib import asynccontextmanager
import json
import re
import sys
import tempfile
import time
import urllib.error
import urllib.request
from pathlib import Path
from mcp import Client, StdioServerParameters
from mcp.extensions.skills.client import SkillsClientExtension
from docx import Document
from pptx import Presentation
from openpyxl import load_workbook
from pypdf import PdfReader

ROOT = Path(__file__).resolve().parents[2]
LOAD = {
    "name": "load_skill",
    "description": "Load the instructions and available files for a resolved skill by skillId.",
    "parameters": {
        "type": "object",
        "properties": {"skillId": {"type": "string"}},
        "required": ["skillId"],
    },
}


READ = {
    "name": "read_skill_resource",
    "description": "Read a reference listed in a loaded skill.",
    "parameters": {
        "type": "object",
        "properties": {
            "skillId": {"type": "string"},
            "resourcePath": {"type": "string"},
        },
        "required": ["skillId", "resourcePath"],
    },
}


def model(messages, functions, model_name="gemma4:12b"):
    body = dict(
        model=model_name,
        stream=False,
        **({"think": True} if model_name == "gemma4:12b" else {}),
        messages=messages,
        tools=[dict(type="function", function=f) for f in functions],
        options=dict(num_ctx=16384, num_predict=1800, temperature=0, seed=42),
    )
    req = urllib.request.Request(
        "http://127.0.0.1:11434/api/chat",
        json.dumps(body).encode(),
        {"Content-Type": "application/json"},
    )
    with urllib.request.urlopen(req, timeout=180) as r:
        data = json.load(r)
    return data["message"], data.get("done_reason")


async def attempt(
    client, catalog, tools, prompt, trace, *, workflow=None, model_name="gemma4:12b"
):
    msgs = [
        dict(
            role="system",
            content="You are a helpful assistant. Skills\n"
            + "\n".join(
                f'- Kautuka Office / {v.frontmatter["name"]} (skillId: "{k}"): '
                + v.frontmatter["description"]
                for k, v in catalog.items()
            )
            + "\nTo use a skill, call load_skill(skillId) to read its instructions first. Skill names are not tool names. Use run_skill_script when those instructions require it, and read_skill_resource when you need supporting files.",
        ),
        dict(role="user", content=prompt),
    ]
    active = {"load_skill": LOAD, "read_skill_resource": READ}
    references = {}
    if workflow:
        active.update(workflow.tools)
        msgs[0]["content"] += "\nUse send_file_to_chat to deliver the completed file."
    for _ in range(10 if workflow else 6):
        msg, stop = model(msgs, list(active.values()), model_name)
        msg.pop("thinking", None)
        msgs.append(msg)
        if not msg.get("tool_calls"):
            trace.append(stop or "stop")
            return msg.get("content", "")
        images = []
        allowed = set(active)
        for call in msg["tool_calls"]:
            f = call["function"]
            name, args = f["name"], f["arguments"]
            trace.append(name)
            if name not in allowed:
                result = "Unknown function: " + name
            elif name == "load_skill":
                skill = catalog.get(args.get("skillId"))
                if skill:
                    resource = await client.extension(SkillsClientExtension).read_file(
                        skill
                    )
                    paths = re.findall(
                        r"\((references/[\w-]+\.md)\)", resource.content.decode()
                    )
                    references[args["skillId"]] = paths
                    result = json.dumps(
                        dict(
                            skill_id=args["skillId"],
                            source_scope="connector",
                            instructions_markdown=resource.content.decode(),
                            resources=paths,
                        )
                    )
                    for tool in skill.frontmatter["metadata"]["kautuka-tools"].split():
                        active[tool] = tools[tool]
                else:
                    result = "Unknown skill"
            elif name == "read_skill_resource":
                key, path = args.get("skillId"), args.get("resourcePath")
                if path in references.get(key, []):
                    resource = await client.extension(SkillsClientExtension).read_file(
                        catalog[key], path
                    )
                    result = resource.content.decode()
                else:
                    result = "Unknown reference in loaded skill."
            elif workflow and name in workflow.tools:
                result = workflow.invoke(name, args)
            else:
                reply = await client.call_tool(name, args)
                result = "\n".join(c.text for c in reply.content if c.type == "text")
                if workflow and workflow.previews:
                    images.extend(c.data for c in reply.content if c.type == "image")
                if reply.is_error:
                    trace.append({"args": args, "error": result[:250]})
                elif name.startswith(("create_", "edit_")):
                    trace.append({"saved": args})
                    if not workflow:
                        return
                    workflow.saved.extend(
                        doc["name"] for doc in reply.structured_content["documents"]
                    )
            msgs.append(dict(role="tool", tool_name=name, content=result))
        if images:
            msgs.append(dict(role="user", content="", images=images[:4]))


def batch(i):
    topic, day, new, a, b, x, y = [
        ("Coast", "Monday", "Friday", "North", "South", 12, 18),
        ("Festival", "Sunday", "Tuesday", "East", "West", 9, 16),
        ("Library", "Friday", "Saturday", "Blue", "Green", 14, 28),
        ("Workshop", "Monday", "Thursday", "Maple", "Cedar", 21, 32),
    ][i]
    for ext in ("pptx", "xlsx", "pdf", "docx"):
        file = topic + "." + ext
        marker = "Welcome " + day
        revised = "Welcome " + new
        keep = "Bring water"
        if ext == "docx":
            create = f'Create {file} with heading {topic}, a paragraph "{marker}" and a bullet "{keep}".'

            def verify(p, edit):
                text = [q.text for q in Document(p).paragraphs]
                return (
                    topic in text
                    and keep in text
                    and (revised if edit else marker) in text
                    and (marker if edit else revised) not in text
                )

        if ext == "pdf":
            create = f'Create a two-page PDF {file} with the invitation "{marker}" on page one and "{keep}" on page two.'

            def verify(p, edit):
                pages = [q.extract_text() for q in PdfReader(p).pages]
                return (
                    len(pages) == 2
                    and (revised if edit else marker) in pages[0]
                    and keep in pages[1]
                    and (not edit or day not in pages[0])
                )

        if ext == "pptx":
            create = f'Make {file}, a three-slide PowerPoint for {topic}. Title slide, then a slide saying "{marker}", then an editable chart comparing {a} {x} and {b} {y}.'

            def verify(p, edit):
                slides = Presentation(p).slides
                if len(slides) != 3:
                    return False
                text = [
                    " ".join(getattr(s, "text", "") for s in slide.shapes)
                    for slide in slides
                ]
                chart = next(s.chart for s in slides[2].shapes if s.has_chart)
                return (
                    topic in text[0]
                    and (revised if edit else marker) in text[1]
                    and (not edit or marker not in text[1])
                    and [c.label for c in chart.plots[0].categories] == [a, b]
                    and list(chart.series[0].values) == [x, y]
                )

        if ext == "xlsx":
            create = f"Create {file} with a sheet named Sales. Columns Region and Units. {a} {x}, {b} {y}. Include a formula for total units and a chart of Units by Region."

            def verify(p, edit):
                sheet = load_workbook(p)["Sales"]
                cached = load_workbook(p, data_only=True)["Sales"]
                rows = list(sheet.values)
                value = y + 3 if edit else y
                return (
                    any(a in row and x in row for row in rows)
                    and any(b in row and value in row for row in rows)
                    and bool(sheet._charts)
                    and any(
                        c.data_type == "f" and cached[c.coordinate].value == x + value
                        for row in sheet
                        for c in row
                    )
                )

        edit = (
            f'In {file}, replace "{marker}" with "{revised}". Preserve everything else.'
            if ext != "xlsx"
            else f"In {file}, change {b} from {y} to {y + 3} units. Keep the formula and chart."
        )
        ops = {
            "pptx": [
                dict(op="slide", layout="cover", title=topic),
                dict(op="slide", title="Details", body=[marker]),
                dict(
                    op="slide",
                    layout="chart",
                    title="Counts",
                    categories=[a, b],
                    series=[dict(name="Count", values=[x, y])],
                ),
            ],
            "docx": [
                dict(op="heading", text=topic),
                dict(op="paragraph", text=marker),
                dict(op="bullet", text=keep),
            ],
            "pdf": [
                dict(op="page", title="Event", body=[marker]),
                dict(op="page", title="Packing", body=[keep]),
            ],
            "xlsx": [
                dict(
                    op="sheet",
                    sheet="Sales",
                    headers=["Region", "Units"],
                    rows=[[a, x], [b, y]],
                    totals=["Units"],
                    chart=dict(type="column", category="Region", series=["Units"]),
                )
            ],
        }
        if i == 1:
            create = {
                "pptx": f'Prepare {file} for {topic}: cover, a slide containing "{marker}", then a native bar chart of attendance ({a} {x}, {b} {y}). Three slides total.',
                "xlsx": f"Build a workbook named {file}. On Sales show units by region ({a} sold {x}, {b} sold {y}), calculate the total with a formula and plot the two regions.",
                "docx": f'Write {file}. Title it {topic}, include the exact line "{marker}", then a bullet point: "{keep}".',
                "pdf": f'I need {file}. Page 1 should say "{marker}". Put "{keep}" on a separate second page.',
            }[ext]
            edit = (
                f"Update {file}: {b} now has {y + 3} units. Preserve the total calculation and chart."
                if ext == "xlsx"
                else f"Please change {day} to {new} in {file} without changing other content."
            )
        if i == 2:
            create = {
                "pptx": f'In {file}, use three slides. Start with the {topic} title. Put "{marker}" on slide two. End with an editable chart: {a} {x} versus {b} {y}.',
                "xlsx": f"Make {file}, with a chart and a formula to total units in the Sales worksheet. {a}: {x} units. {b}: {y} units.",
                "docx": f'Save a Word brief as {file}. Include heading "{topic}", the paragraph "{marker}" and the bullet "{keep}".',
                "pdf": f'Produce {file} as a two-page handout. First page: "{marker}". Second page: "{keep}".',
            }[ext]
            edit = (
                f"Correct {file} by increasing {b} from {y} to {y + 3}. Leave the formula and chart intact."
                if ext == "xlsx"
                else f'Move the event in {file} to {new}. Change only "{marker}" to "{revised}".'
            )
        yield ext, file, create, edit, verify, ops[ext]


@asynccontextmanager
async def session(path):
    cmd = StdioServerParameters(
        command=sys.executable,
        args=["-B", "-m", "kautuka_office.server"],
        env={"KAUTUKA_AGENT_FILES": str(path), "PYTHONPATH": str(ROOT / "src")},
    )
    async with Client(cmd, extensions=[SkillsClientExtension()]) as client:
        catalog = {
            "mcp:kautuka-office:" + s.frontmatter["name"]: s
            for s in (
                await client.extension(SkillsClientExtension).list_skills()
            ).skills
        }
        tools = {
            t.name: dict(
                name=t.name, description=t.description, parameters=t.input_schema
            )
            for t in (await client.list_tools()).tools
        }
        yield client, catalog, tools


async def main(path, rounds):
    async with session(path) as (client, catalog, tools):
        for i in rounds:
            for ext, file, create, edit, verify, ops in batch(i):
                for action, prompt in (("create", create), ("edit", edit)):
                    source = path / file
                    if action == "edit":
                        source = source.with_stem("Original" + source.stem)
                        prompt = prompt.replace(file, source.name)
                        fixture = await client.call_tool(
                            "create_" + ext, dict(filename=source.name, operations=ops)
                        )
                        assert not fixture.is_error and verify(source, False), (
                            fixture.content[0].text
                        )
                    original = source.read_bytes() if action == "edit" else None
                    target = (
                        source
                        if original is None
                        else path / (source.stem + " - Rev 2." + ext)
                    )
                    trace = []
                    start = time.monotonic()
                    try:
                        await attempt(client, catalog, tools, prompt, trace)
                        ok = (
                            target.is_file()
                            and verify(target, original is not None)
                            and (original is None or source.read_bytes() == original)
                        )
                        if not ok:
                            trace.append(
                                "content mismatch"
                                if target.is_file()
                                else "missing expected filename"
                            )
                    except urllib.error.HTTPError as exc:
                        trace.append([exc.code, exc.read(240).decode(errors="replace")])
                        ok = False
                    except Exception as exc:
                        trace.append(repr(exc)[:200])
                        ok = False
                    print(
                        json.dumps(
                            [
                                i,
                                action,
                                ext,
                                ok,
                                round(time.monotonic() - start, 1),
                                trace,
                            ]
                        ),
                        flush=True,
                    )


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as work:
        asyncio.run(main(Path(work), list(map(int, sys.argv[1:])) or [0]))
