"""Only APK signing metadata may differ from the unsigned Android CI build."""
import hashlib
import sys
import zipfile


def payload(path):
    entries = {}
    with zipfile.ZipFile(path) as apk:
        for item in apk.infolist():
            if item.filename in entries:
                raise ValueError("Duplicate APK entry")
            with apk.open(item) as stream:
                entries[item.filename] = (item.compress_type, hashlib.file_digest(stream, "sha256").digest())
    return entries


if __name__ == "__main__":
    if payload(sys.argv[1]) != payload(sys.argv[2]):
        sys.exit("Signed content differs from the Android build")

