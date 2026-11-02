#!/usr/bin/env python3
"""Download, verify and extract the W3C 20130923 suite locally; never vendor it."""
import hashlib
import io
from pathlib import Path, PurePosixPath
import stat
import sys
import urllib.request
import zipfile

URL = "https://www.w3.org/XML/Test/xmlts20130923.zip"
SHA256 = "f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb"


def safe_name(name):
    path = PurePosixPath(name)
    if path.is_absolute() or ".." in path.parts or "\\" in name or ":" in name or not path.parts:
        raise ValueError("Unsafe archive path: " + name)
    return path


def main():
    if sys.argv[1:] == ["--self-test"]:
        assert str(safe_name("xmlconf/test.xml")) == "xmlconf/test.xml"
        for name in ("../x", "/x", "a/../../x", "C:/x", "a\\b"):
            try:
                safe_name(name)
            except ValueError:
                pass
            else:
                raise AssertionError(name)
        print("archive path checks passed")
        return
    destination = Path(__file__).resolve().parents[1] / "corpus" / "w3c-20130923"
    if destination.exists():
        raise SystemExit("Destination already exists; no files overwritten: " + str(destination))
    with urllib.request.urlopen(URL, timeout=30) as response:
        data = response.read(20_000_001)
    if hashlib.sha256(data).hexdigest() != SHA256:
        raise SystemExit("Archive digest mismatch; nothing extracted.")
    with zipfile.ZipFile(io.BytesIO(data)) as archive:
        entries = archive.infolist()
        if sum(e.file_size for e in entries) > 100_000_000:
            raise SystemExit("Archive exceeds extraction limit.")
        for entry in entries:
            safe_name(entry.filename)
            if stat.S_ISLNK(entry.external_attr >> 16):
                raise SystemExit("Archive contains a symbolic link.")
        destination.mkdir(parents=True)
        archive.extractall(destination)
    print("Local corpus: " + str(destination))
    print("Contributors retain their notices. Corpus excluded from git; see docs/CONFORMANCE.md.")


if __name__ == "__main__":
    main()
