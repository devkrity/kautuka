from concurrent.futures import ThreadPoolExecutor

import pytest

from kautuka_office.attachments import Attachments
from kautuka_office.working import save


@pytest.mark.parametrize("ext", ["docx", "xlsx", "pptx", "pdf"])
def test_revision_names(tmp_path, ext):
    original = f"Report.{ext}"
    assert save(tmp_path, original, b"one") == original
    second = save(tmp_path, original, b"two")
    assert second == f"Report - Rev 2.{ext}"
    assert save(tmp_path, second, b"three") == f"Report - Rev 3.{ext}"
    assert save(tmp_path, original, b"four") == f"Report - Rev 4.{ext}"
    assert (tmp_path / original).read_bytes() == b"one"
    assert (tmp_path / second).read_bytes() == b"two"


def test_parallel_working_copies_are_complete_without_clobbering_uploads(tmp_path):
    folder = tmp_path / "attachments"
    folder.mkdir()
    (folder / "Notes.txt").write_bytes(b"upload")
    (tmp_path / "Notes - Rev 2.txt").write_bytes(b"existing")

    def publish(n):
        data = str(n).encode() * 8192
        name = save(tmp_path, "Notes.txt", data)
        assert Attachments(tmp_path).read(name, {"txt"}) == data
        return name

    with ThreadPoolExecutor(8) as pool:
        assert len(set(pool.map(publish, range(16)))) == 16
    assert not list(tmp_path.glob(".office-*"))
    assert (tmp_path / "Notes - Rev 2.txt").read_bytes() == b"existing"
    assert (folder / "Notes.txt").read_bytes() == b"upload"


def test_explicit_mount_selection_and_missing_workspace(tmp_path):
    with pytest.raises(PermissionError, match="Can edit"):
        save(tmp_path / "absent", "File.txt", b"x")
    assert not (tmp_path / "absent").exists()
    save(tmp_path, "File.txt", b"working")
    with pytest.raises(ValueError, match="unavailable"):
        Attachments(tmp_path).read("attachments/File.txt", {"txt"})
    (tmp_path / "attachments").mkdir()
    (tmp_path / "attachments" / "File.txt").write_bytes(b"upload")
    assert Attachments(tmp_path).read("/workspace/File.txt", {"txt"}) == b"working"
    assert Attachments(tmp_path).read("attachments/File.txt", {"txt"}) == b"upload"
    for invalid in ("../bad.txt", "attachments/edit.txt", ".kautuka"):
        with pytest.raises(ValueError):
            save(tmp_path, invalid, b"x")


def test_publication_inherits_normal_workspace_permissions(tmp_path):
    reference = tmp_path / "reference.txt"
    reference.write_bytes(b"test")
    published = tmp_path / save(tmp_path, "File.txt", b"test")
    assert published.stat().st_mode == reference.stat().st_mode
