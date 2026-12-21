"""Synthetic chat delivery and optional distractors. No tools outside the Office test server run."""

import asyncio
import json
import sys
import tempfile
import urllib.error
from pathlib import Path

from pptx import Presentation
from gemma import attempt, session


class Chat:
    def __init__(self, mixed, previews):
        self.previews = previews
        self.saved = []
        self.shared = []
        self.unrelated = []
        self.tools = {}
        self.add(
            "send_file_to_chat", "filename", "Share a saved working file with the user."
        )
        if mixed:
            self.add(
                "search_past_chats",
                "query",
                "Find previous discussions and saved preferences, including when preparing files.",
            )
            self.add("light__HassLightSet", "name", "Set a light in the home.")

    def add(self, name, key, description):
        self.tools[name] = dict(
            name=name,
            description=description,
            parameters=dict(
                type="object", properties={key: dict(type="string")}, required=[key]
            ),
        )

    def invoke(self, name, args):
        if name != "send_file_to_chat":
            self.unrelated.append(name)
            return "No matching results."
        name = args.get("filename")
        if name not in self.saved:
            return "File unavailable."
        self.shared.append(name)
        return json.dumps({"sent": name})


def contents(slides):
    return [
        s.text for slide in slides for s in slide.shapes if s.has_text_frame and s.text
    ]


def verify(path, stage, previous):
    slides = Presentation(path).slides
    text = contents(slides)
    lower = " ".join(text).lower()
    if stage == 0:
        return 2 <= len(slides) <= 10 and "agent" in lower
    original = Presentation(previous).slides
    if stage == 1:
        return (
            len(slides) > len(original)
            and all(word in lower for word in ["agent", "skill", "mcp"])
            and all(t in text for t in contents(original))
        )

    def blue(slide):
        rgb = slide.background.fill.fore_color.rgb
        return rgb is not None and rgb[2] > max(rgb[0], rgb[1])

    return (
        len(slides) == len(original)
        and text == contents(original)
        and all(
            s.has_notes_slide and s.notes_slide.notes_text_frame.text.strip()
            for s in slides
        )
        and any(blue(s) for s in slides)
    )


async def run(path, model_name, mixed, previews=False):
    prompts = [
        "I need a presentation on what an agentic system is to explain to high school students. Keep it relatable and brief. No more than 10 slides. Theme it to be simple yet visually engaging.",
        "Add a few slides to {file} explaining what an agent, a skill and MCP are. Keep the existing slides.",
        "Add speaker notes to each slide of {file} and change the background to a pleasing blue. Preserve all slide text.",
    ]
    previous = None
    async with session(path) as (client, catalog, tools):
        for stage, prompt in enumerate(prompts):
            chat = Chat(mixed, previews)
            trace = []
            answer = ""
            ok = False
            before = previous.read_bytes() if previous else None
            try:
                answer = await attempt(
                    client,
                    catalog,
                    tools,
                    prompt.format(file=previous.name if previous else ""),
                    trace,
                    workflow=chat,
                    model_name=model_name,
                )
                if len(chat.saved) == 1:
                    current = path / chat.saved[0]
                    ok = (
                        trace.count("edit_pptx" if previous else "create_pptx") >= 1
                        and (not previous or "inspect_document" in trace)
                        and chat.shared == chat.saved
                        and not chat.unrelated
                        and bool(answer and answer.strip())
                        and (not previous or previous.read_bytes() == before)
                        and verify(current, stage, previous)
                    )
                    if ok:
                        previous = current
            except urllib.error.HTTPError as e:
                trace.append(f"Ollama {e.code}: " + e.read(300).decode(errors="replace"))
            except Exception as e:
                trace.append(str(e)[:180])
            print(
                json.dumps(
                    dict(
                        model=model_name,
                        mixed=mixed,
                        previews=previews,
                        stage=stage,
                        passed=ok,
                        saved=chat.saved,
                        shared=chat.shared,
                        calls=[
                            t if isinstance(t, str) else t.get("error", "saved")
                            for t in trace
                        ],
                        answer=(answer or "")[:160],
                    )
                ),
                flush=True,
            )
            if not ok:
                break


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as directory:
        asyncio.run(
            run(
                Path(directory),
                sys.argv[1],
                "--mixed" in sys.argv,
                "--previews" in sys.argv,
            )
        )
