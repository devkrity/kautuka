"""On-demand lookup in the two locations accepted by the Office file reader."""

from heapq import nsmallest

from storage.attachments import leaf

from tool_errors import report_errors


def register_lookup(app, root, suffix, name):
    @app.tool(
        name=name,
        description=f"Find {suffix} files in Agent Files from any conversation or current uploads. Optional partial filename. Omit query for the latest files.",
    )
    @report_errors()
    def find_files(query: str = "") -> dict:
        """Return newest matches first, preferring an exact name."""

        def matches():
            for folder in (root, root / "attachments"):
                if folder.is_symlink() or not folder.is_dir():
                    continue
                for item in folder.iterdir():
                    if (
                        item.suffix.lower() != suffix
                        or query.casefold() not in item.name.casefold()
                    ):
                        continue
                    if item.is_symlink() or not item.is_file():
                        continue
                    try:
                        leaf(item.name)
                    except ValueError:
                        continue
                    path = item.relative_to(root).as_posix()
                    if folder == root and (root / "attachments" / item.name).exists():
                        path = "/workspace/" + item.name
                    yield (
                        item.name.casefold() != query.casefold(),
                        -item.stat().st_mtime_ns,
                        path,
                    )

        found = nsmallest(21, matches())
        return {"files": [p for _, _, p in found[:20]], "more": len(found) > 20}
