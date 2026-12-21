"""Compare the first model-chosen action with full and discoverable Office schemas.

Run with the Office virtual environment. Only synthetic prompts go to loopback.
This measures selection and argument validity. Use run.py for end-to-end delivery.
"""
import argparse
import json
import time
import urllib.request
from pathlib import Path

import jsonschema
from kautuka_office.server import tools


def function(name, description, parameters):
    return {"type": "function", "function": {"name": name, "description": description, "parameters": parameters}}


def invoke(model, thinking, messages, definitions):
    body = dict(model=model, messages=messages, tools=definitions, stream=True,
                options={"temperature": 0, "seed": 42, "num_predict": 1800})
    if thinking != "default":
        body["think"] = thinking == "on"
    request = urllib.request.Request("http://127.0.0.1:11434/api/chat", json.dumps(body).encode(),
                                    {"Content-Type": "application/json"})
    started = time.monotonic()
    stats = {"schemas": len(definitions), "complete": False}
    calls = []
    with urllib.request.urlopen(request, timeout=120) as response:
        for line in response:
            frame = json.loads(line)
            if frame.get("error"):
                stats["provider_error"] = True
                break
            message = frame.get("message", {})
            for kind in ("thinking", "content", "tool_calls"):
                if message.get(kind):
                    stats.setdefault(kind + "_first_ms", round((time.monotonic() - started) * 1000))
            calls.extend(message.get("tool_calls", []))
            if frame.get("done"):
                stats.update(complete=True, finish=frame.get("done_reason"),
                             input=frame.get("prompt_eval_count"), output=frame.get("eval_count"))
    stats["ms"] = round((time.monotonic() - started) * 1000)
    return stats, calls


def trial(model, thinking, case, prompt, mode):
    definitions = {t.name: function(t.name, t.description, t.input_schema) for t in tools({}, False)}
    discover = function("discover_office", "Load Office tools for Word, Excel, PowerPoint or PDF.",
                        {"type": "object", "properties": {"format": {"type": "string",
                         "enum": ["docx", "xlsx", "pptx", "pdf"]}}, "required": ["format"]})
    messages = [{"role": "user", "content": prompt}]
    initial = list(definitions.values()) if mode == "full" else [discover]
    if mode == "skill":
        messages.insert(0, {"role": "system", "content": "Available skill: office — Word, Excel, PowerPoint and PDF documents."})
        initial = [function("load_skill", "Load the instructions and available files for a resolved skill by skillId.",
                            {"type": "object", "properties": {"skillId": {"type": "string"}}, "required": ["skillId"]})]
    result = dict(model=model, thinking=thinking, case=case, mode=mode, steps=[], valid=False)
    try:
        stats, calls = invoke(model, thinking, messages, initial)
        result["steps"].append(stats)
        if mode == "skill" and len(calls) == 1 and calls[0]["function"]["name"] == "load_skill":
            if calls[0]["function"]["arguments"].get("skillId") != "office":
                return result
            skill = {"skill_id": "office", "resources": [], "scripts": [],
                     "instructions_markdown": "Office supports inspecting documents and writing Word, Excel, PowerPoint and PDF files."}
            messages.extend([{"role": "assistant", "content": "", "tool_calls": calls},
                             {"role": "tool", "tool_name": "load_skill", "content": json.dumps(skill)}])
            stats, calls = invoke(model, thinking, messages, list(definitions.values()))
            result["steps"].append(stats)
        if mode == "discover" and len(calls) == 1 and calls[0]["function"]["name"] == "discover_office":
            selected = calls[0]["function"]["arguments"].get("format")
            key = "create_" + str(selected)
            if key not in definitions:
                return result
            messages.extend([{"role": "assistant", "content": "", "tool_calls": calls},
                             {"role": "tool", "tool_name": "discover_office", "content": "Available: inspect_document, " + key}])
            stats, calls = invoke(model, thinking, messages, [definitions["inspect_document"], definitions[key]])
            result["steps"].append(stats)
        if case == "chat":
            result["valid"] = not calls and "content_first_ms" in stats and stats["complete"]
        elif (mode == "full" or len(result["steps"]) == 2) and len(calls) == 1 and calls[0]["function"]["name"] == "create_" + case:
            jsonschema.validate(calls[0]["function"]["arguments"], definitions["create_" + case]["function"]["parameters"])
            result["valid"] = stats["complete"]
    except (OSError, ValueError, KeyError, TypeError, jsonschema.ValidationError) as exc:
        result["error"] = type(exc).__name__
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--models", nargs="+", default=["gemma4:12b"])
    parser.add_argument("--thinking", nargs="+", choices=["default", "on", "off"], default=["default", "off", "on"])
    parser.add_argument("--cases", nargs="+", choices=["chat", "docx", "xlsx", "pptx", "pdf"], default=["chat", "docx"])
    args = parser.parse_args()
    prompts = json.loads(Path(__file__).with_name("prompts.json").read_text(encoding="utf-8"))
    for model in args.models:
        for thinking in args.thinking:
            for case in args.cases:
                prompt = "What is 37 plus 16? Answer with the number only." if case == "chat" else prompts[case]["create"]
                for mode in ("full", "discover", "skill"):
                    print(json.dumps(trial(model, thinking, case, prompt, mode)), flush=True)
