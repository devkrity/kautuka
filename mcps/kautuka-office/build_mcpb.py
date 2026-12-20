"""Package the reviewed connector sources without local configuration, wheels or test inputs."""

import argparse
import json
import tomllib
from hashlib import sha256
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo

ROOT = Path(__file__).resolve().parent


def build(destination, filename=None):
    manifest = json.loads((ROOT / "manifest.json").read_text())
    project = tomllib.loads((ROOT / "pyproject.toml").read_text())["project"]
    assert manifest["name"] == project["name"] and manifest["version"] == project["version"]
    sources = [
        "manifest.json", "pyproject.toml", "uv.lock", "README.md", "INSTALL.md", "tests/acceptance/README.md",
        "THIRD_PARTY.md", "THIRD_PARTY_NOTICES.txt",
        *(f"src/kautuka_office/{name}.py" for name in
          ("__init__", "attachments", "working", "diagnostics", "sheet_recovery",
           "preview", "preview_worker", "frames", "operations", "text_runs", "themes", "specs", "server", "word_fields", "word", "slides", "sheets", "pdf")),
    ]
    contents = {name: (ROOT / name).read_bytes() for name in sources}
    for name in ("LICENSE", "NOTICE"):
        contents[name] = (ROOT.parents[1] / name).read_bytes()
    target = destination / (filename or f"{manifest['name']}-{manifest['version']}.mcpb")
    target.parent.mkdir(parents=True, exist_ok=True)
    with ZipFile(target, "w") as bundle:
        for name, body in sorted(contents.items()):
            entry = ZipInfo(name, (2000, 1, 1, 0, 0, 0))
            entry.create_system = 3
            entry.external_attr = 0o100644 << 16
            bundle.writestr(entry, body.replace(b"\r\n", b"\n"), compress_type=ZIP_DEFLATED)
    print(f"{sha256(target.read_bytes()).hexdigest()}  {target}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    outputs = parser.add_mutually_exclusive_group()
    outputs.add_argument("--output-dir", type=Path, default=ROOT / "artifacts")
    outputs.add_argument("--output", type=Path, help="Exact path for a release asset")
    args = parser.parse_args()
    if args.output:
        build(args.output.parent, args.output.name)
    else:
        build(args.output_dir)
