"""Reuse the segments GC collector on the two direct UTF-8 text cases."""
import hashlib
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

SHAPES = ("plain", "partial")


def digest(file):
    return hashlib.sha256(file.read_bytes()).hexdigest()


def prepare(source, target, shape):
    if shape not in SHAPES:
        raise ValueError(shape)
    subprocess.run(["sha256sum", "--check", "--quiet", "diagnostics.sha256"], cwd=source, check=True)
    if digest(source / "diagnostics.sha256") != "be12ed33becc683c9b45b4cf4a4263b73af8ed48c38e15a9d4e2f54d20640dbb":
        raise ValueError("Collector identity")
    if digest(source / "summarize.py") != "b7d01f9e5d211ffac1bb661e1fe8f4c179c3167a8f355da624edbd1115b70a47":
        raise ValueError("Summary identity")
    target.mkdir()
    shutil.copytree(source / "Reader", target / "Reader")
    for file, count in (("run.sh", 2), ("summarize.py", 1)):
        original = (source / file).read_text()
        if original.count("kestrel") != count:
            raise ValueError(file)
        (target / file).write_text(original.replace("kestrel", shape))
    manifest = (source / "diagnostics.sha256").read_text()
    (target / "diagnostics.sha256").write_text(manifest.replace(digest(source / "run.sh"), digest(target / "run.sh")))


def report(tools, study, csv):
    subprocess.run([sys.executable, "-I", "-B", tools / "summarize.py", study, csv], check=True)


if __name__ == "__main__":
    _, source, pressure, output, cpu = sys.argv
    work = Path(output)
    work.mkdir()
    with tempfile.TemporaryDirectory() as tmp:
        for shape in SHAPES:
            tools = Path(tmp) / shape
            prepare(Path(source), tools, shape)
            subprocess.run(["bash", tools / "run.sh", pressure, work / shape, cpu], check=True)
            report(tools, work / shape, work / (shape + ".csv"))
