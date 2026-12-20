"""Package the reviewed connector sources without local configuration, wheels or test inputs."""

import argparse
import json
import subprocess
import tomllib
from hashlib import sha256
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo

ROOT = Path(__file__).resolve().parent


def build(destination, filename=None):
    manifest = json.loads((ROOT / "manifest.json").read_text())
    project = tomllib.loads((ROOT / "pyproject.toml").read_text())["project"]
    assert manifest["name"] == project["name"] and manifest["version"] == project["version"]
    sources = ["manifest.json", "pyproject.toml", "uv.lock", "README.md", "INSTALL.md",
               "THIRD_PARTY.md", "THIRD_PARTY_NOTICES.txt", "package.json", "package-lock.json",
               "src/kautuka_office/__init__.py", "src/kautuka_office/skills_server.py"]
    contents = {name: (ROOT / name).read_bytes() for name in sources}
    for path in (ROOT / "skills").rglob("*"):
        if path.is_file() and path.name != ".gitattributes" and "__pycache__" not in path.parts:
            contents[path.relative_to(ROOT).as_posix()] = path.read_bytes()
    # Bundle the Node runtime dependencies ahead of time. No npm or network at execution.
    for module in json.loads((ROOT / "package.json").read_text())["dependencies"]:
        contents[f"modules/{module}.js"] = subprocess.check_output(
            ["node", "-e", "require('esbuild').buildSync({stdin:{contents:require('fs').readFileSync(0,'utf8'),"
             "resolveDir:process.cwd()},bundle:true,platform:'node',legalComments:'inline'})"], cwd=ROOT,
            input=f"module.exports = require('{module}')".encode())
    for package in (ROOT / "node_modules").glob("*/LICENSE*"):
        if package.is_file():
            contents[f"licenses/{package.parent.name}/{package.name}"] = package.read_bytes()
    for name in ("LICENSE", "NOTICE"):
        contents[name] = (ROOT.parents[1] / name).read_bytes()
    target = destination / (filename or f"{manifest['name']}-{manifest['version']}.mcpb")
    target.parent.mkdir(parents=True, exist_ok=True)
    with ZipFile(target, "w") as bundle:
        for name, body in sorted(contents.items()):
            entry = ZipInfo(name, (2000, 1, 1, 0, 0, 0))
            entry.create_system = 3
            entry.external_attr = 0o100644 << 16
            bundle.writestr(entry, body if name.startswith("skills/") else body.replace(b"\r\n", b"\n"), compress_type=ZIP_DEFLATED)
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
