"""Run only inside the managed connector container. Its mounts are the access boundary."""

import base64
from io import BytesIO
import os
from pathlib import Path
import signal
import subprocess
import sys
import tempfile
from typing import Literal

from mcp.extensions.skills.server import Skills
from mcp.server import MCPServer
from mcp.types import CallToolResult, ImageContent, TextContent
from PIL import Image
from mcp.server.mcpserver.exceptions import ToolError

ROOT = Path(__file__).resolve().parents[2]
server = MCPServer("kautuka-office", extensions=[Skills(ROOT / "skills")])
LIMIT = 16384
# Preserve Manager's package routing without forwarding connector credentials.
PACKAGE_ENV = (
    "NPM_CONFIG_REGISTRY", "NPM_CONFIG_CACHE", "PIP_INDEX_URL", "PIP_TRUSTED_HOST",
    "PIP_CACHE_DIR", "UV_INDEX_URL", "UV_DEFAULT_INDEX", "UV_CACHE_DIR",
)


def _result(text: str, preview) -> CallToolResult:
    preview.seek(0)
    data = preview.read(240 * 1024 + 1)
    blocks = [TextContent(type="text", text=text)]
    if data:
        try:
            if len(data) > 240 * 1024:
                raise ValueError("preview exceeds 240 KiB")
            with Image.open(BytesIO(data), formats=["PNG", "JPEG"]) as image:
                if max(image.size) > 1600 or image.is_animated:
                    raise ValueError("use a single frame up to 1600 pixels per side")
                mime = Image.MIME[image.format]
                image.load()
            blocks.append(ImageContent(type="image", mime_type=mime, data=base64.b64encode(data).decode("ascii")))
        except (ValueError, OSError, SyntaxError, Image.DecompressionBombError) as exc:
            blocks.append(TextContent(type="text", text=f"Preview unavailable: {exc}"))
    return CallToolResult(content=blocks)


@server.tool()
def office_run_code(language: Literal["python", "javascript"], code: str) -> CallToolResult:
    """For DOCX, PPTX, XLSX or PDF only. Load the matching skill, then run Python or Node.js (CommonJS) inside Office.
    Working directory is the granted Agent Files mount, with read-only attachments/; without
    a mount only temporary storage is available. The SKILLS_DIR environment variable points to docx/, pptx/, xlsx/ and pdf/
    and original scripts. Use fresh filenames for edits, preserve originals, and check
    the output. Use the included libraries described by the loaded skill.
    Print the saved relative path and verification result.
    Each call starts a new interpreter. Limit output to 16 KiB.
    For visual inspection write one PNG or JPEG to the OFFICE_PREVIEW environment path
    (up to 240 KiB, 1600 pixels per side). It is returned with this call and discarded.
    """
    if len(code.encode()) > 262144:
        raise ToolError("Code exceeds 256 KiB.")
    with (tempfile.TemporaryDirectory() as temp, tempfile.TemporaryFile() as output,
          tempfile.NamedTemporaryFile(dir=temp, suffix=".png", delete=False) as preview):
        command = [sys.executable, "-I", "-"] if language == "python" else ["node", "-"]
        env = {"PATH": str(Path(sys.executable).parent) + os.pathsep + os.environ["PATH"], "HOME": temp, "TMPDIR": temp,
               "SKILLS_DIR": str(ROOT / "skills"), "NODE_PATH": os.pathsep.join((str(ROOT / "modules"), "/opt/office/node_modules")),
               "LANG": "C.UTF-8", "OFFICE_PREVIEW": preview.name}
        env.update({key: os.environ[key] for key in PACKAGE_ENV if key in os.environ})
        if os.name == "nt":
            env["SystemRoot"] = os.environ["SystemRoot"]
        with subprocess.Popen(command, stdin=subprocess.PIPE, stdout=output, stderr=subprocess.STDOUT,
                              env=env, cwd=os.environ.get("KAUTUKA_AGENT_FILES") or temp,
                              start_new_session=True) as process:
            try:
                process.communicate(code.encode(), timeout=45)
            except subprocess.TimeoutExpired as error:
                raise ToolError(str(error)) from error
            finally:
                if os.name == "posix":
                    try:
                        os.killpg(process.pid, signal.SIGKILL)
                    except ProcessLookupError:
                        pass
                elif process.poll() is None:
                    process.kill()
            size = output.seek(0, os.SEEK_END)
            output.seek(max(0, size - LIMIT))
            text = output.read(LIMIT).decode(errors="replace")
            if size > LIMIT:
                text = "[Earlier output truncated]\n" + text
            if process.returncode:
                raise ToolError(text or f"Interpreter exited with status {process.returncode}")
            return _result(text or "Completed without output.", preview)


if __name__ == "__main__":
    server.run()
