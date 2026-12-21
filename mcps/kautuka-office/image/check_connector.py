"""Offline image smoke test. Use a temporary workspace and the packaged examples."""

import json
import tempfile
from pathlib import Path

from kautuka_office.server import execute, tools

assert len(tools({}, False)) == 6
with tempfile.TemporaryDirectory() as directory:
    for ext in ("docx", "xlsx", "pptx", "pdf"):
        for action in ("create", "edit"):
            guide = (Path("skills") / ext / (action + ".md")).read_text()
            args = json.loads(guide.split("```json")[1].split("```")[0])
            result = execute("write_" + ext, args, Path(directory), {}, False)
            saved = result.structured_content["documents"][0]["name"]
            assert (Path(directory) / saved).is_file()
            assert (" - Rev 2." in saved) == (action == "edit")
            assert any(item.type == "image" for item in result.content), result.structured_content
            print(ext, action, saved)
