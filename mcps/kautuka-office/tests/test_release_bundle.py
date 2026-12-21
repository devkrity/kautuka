"""Ensure a clean release runner packages the same source as the normal local build."""

import json
import subprocess
import sys
from pathlib import Path
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]


def test_release_archive_matches_local_build_and_contains_all_runtime_modules(tmp_path):
    builder = [sys.executable, "-I", "-S", str(ROOT / "build_mcpb.py")]
    manifest = json.loads((ROOT / "manifest.json").read_text(encoding="utf-8"))
    folder = tmp_path / "local"
    release = tmp_path / "release" / "kautuka-office.mcpb"
    subprocess.run([*builder, "--output-dir", str(folder)], check=True)
    subprocess.run([*builder, "--output", str(release)], check=True)
    local = folder / f"{manifest['name']}-{manifest['version']}.mcpb"
    assert local.read_bytes() == release.read_bytes()

    with ZipFile(release) as archive:
        names = set(archive.namelist())
        assert len(names) == len(archive.infolist())
        assert archive.testzip() is None
        assert {n for n in names if n.startswith("src/")} == {
            path.relative_to(ROOT).as_posix() for path in (ROOT / "src/kautuka_office").glob("*.py")
        }
        assert {"LICENSE", "NOTICE", "THIRD_PARTY.md", "THIRD_PARTY_NOTICES.txt",
                "manifest.json", "pyproject.toml", "uv.lock"} <= names
        skill_names = {f"{action}-{ext}" for ext in ("docx", "xlsx", "pptx", "pdf")
                       for action in ("create", "edit")}
        assert {tool["name"] for tool in manifest["tools"]} == {
            "inspect_document", "render_document", *(name.replace("-", "_") for name in skill_names)}
        for name in skill_names:
            path = f"skills/{name}/SKILL.md"
            assert archive.read(path) == (ROOT / path).read_bytes()
