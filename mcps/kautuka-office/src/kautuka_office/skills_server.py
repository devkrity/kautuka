"""Run only inside the managed connector container. Its mounts are the access boundary."""

import os
from pathlib import Path
import signal
import subprocess
import sys
import tempfile
from typing import Literal

from mcp.extensions.skills.server import Skills
from mcp.server import MCPServer
from mcp.server.mcpserver.exceptions import ToolError

ROOT = Path(__file__).resolve().parents[2]
server = MCPServer("kautuka-office", extensions=[Skills(ROOT / "skills")])
LIMIT = 16384
# Preserve Manager's package routing without forwarding connector credentials.
PACKAGE_ENV = (
    "NPM_CONFIG_REGISTRY", "NPM_CONFIG_CACHE", "PIP_INDEX_URL", "PIP_TRUSTED_HOST",
    "PIP_CACHE_DIR", "UV_INDEX_URL", "UV_DEFAULT_INDEX", "UV_CACHE_DIR",
)


@server.tool()
def office_run_code(language: Literal["python", "javascript"], code: str) -> str:
    """For DOCX, PPTX, XLSX or PDF only. Load the matching skill, then run Python or Node.js (CommonJS) inside Office.
    Working directory is the granted Agent Files mount, with read-only attachments/; without
    a mount only temporary storage is available. The SKILLS_DIR environment variable points to docx/, pptx/, xlsx/ and pdf/
    and original scripts. Use fresh filenames for edits, preserve originals, and check
    the output. Use the included libraries described by the loaded skill.
    Print the saved relative path and verification result.
    Each call starts a new interpreter. Limit output to 16 KiB.
    """
    if len(code.encode()) > 262144:
        raise ToolError("Code exceeds 256 KiB.")
    with tempfile.TemporaryDirectory() as temp, tempfile.TemporaryFile() as output:
        command = [sys.executable, "-I", "-"] if language == "python" else ["node", "-"]
        env = {"PATH": str(Path(sys.executable).parent) + os.pathsep + os.environ["PATH"], "HOME": temp, "TMPDIR": temp,
               "SKILLS_DIR": str(ROOT / "skills"), "NODE_PATH": os.pathsep.join((str(ROOT / "modules"), "/opt/office/node_modules")),
               "LANG": "C.UTF-8"}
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
            return text or "Completed without output."


if __name__ == "__main__":
    server.run()
