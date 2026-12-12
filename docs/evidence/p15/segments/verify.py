"""Recompute the segmented-text summaries without rerunning benchmarks."""
import csv
import hashlib
import itertools
import json
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
PHASES = ("base", "candidate")
BASE = "00b42f18577075bbb9bc726929b36f092f219f25"
B = "247752e739c1d882ef6e504982f8ef5438c4d129"
C = "201fbc055b0cec092d86c21a142f41351acb20a6"
D = "e24b160982a16b379214ad04a1fa5086c554f7fd"
E = "d1624d2cd976c8fc1f634ca7a8875905cca94f51"
F = "2b54c18471e8510d94b36e6aeb7a8f225a319c77"
CASES = {
    "pressure-tail": ("60ebf6599c8205aaee908c49e53b952fdbfd59bf", "a45912ef3d61b1928762cb85e74afcbc296af79a"),
    "bounded": (BASE, B), "direct": (BASE, C), "compact": (BASE, D), "final": (BASE, F),
    "profile-c": (BASE, C), "profile-d": (BASE, D), "profile-f": (BASE, F),
    "pressure-d": (BASE, D), "pressure-f": (BASE, F),
    "core": ("f11b2b47c57c547773fb96b993651ffe81dc36b8", F),
    "read": ("2700259e03b7e5249808c1904925bc8e0b1df56d", F),
}
for order in ("ab", "ba"):
    CASES["long-" + order] = (BASE, F)
    CASES["mixed-e-" + order] = (D, E)
    CASES["mixed-f-" + order] = (D, F)


def check(condition, detail):
    if not condition:
        raise ValueError(detail)


def manifest(directory, name):
    for line in (directory / name).read_text().splitlines():
        digest, file = line.split()
        check(hashlib.sha256((directory / file).read_bytes()).hexdigest() == digest, file)


def variant(name, dest):
    check(name in ("long", "mixed"), name)
    dest.mkdir()
    shutil.copytree(HERE / "Probe", dest / "Probe")
    for file in ("run.sh", "report.py"):
        shutil.copy(HERE / file, dest)
    shutil.copy(HERE / (name + ".sha256"), dest / "probe.sha256")
    subprocess.run(["patch", "-s", "--batch", "-p1", "-i", HERE / (name + ".patch")], cwd=dest, check=True)
    manifest(dest, "probe.sha256")


def restore(data, folder):
    # Recreate only the expected directory depth under a fresh private scratch directory.
    for name, value in data.items():
        check(re.fullmatch(r"(?:(?:base|candidate)/)?[A-Za-z0-9][A-Za-z0-9._-]*", name), name)
        file = folder / name
        file.parent.mkdir(parents=True, exist_ok=True)
        with file.open("xb") as stream:
            stream.write(value.encode())


def verify_order(folder):
    expected = []
    for runtime, kind, mode in itertools.product(
            ("10", "11"), ("plain", "escaped", "partial", "kestrel"), ("reflection", "generated")):
        for n in range(1, 5):
            for phase in PHASES if n % 2 else PHASES[::-1]:
                expected.append(f"{phase} {runtime}-{kind}-{mode}-{n}")
    check((folder / "order.txt").read_text().splitlines() == expected, "pressure process order")
    for phase in PHASES:
        for line in (folder / phase / "inputs.sha256").read_text().splitlines():
            digest, file = line.split()
            check(file in ("Probe/Program.cs", "Probe/WebProbe.csproj"), file)
            check(hashlib.sha256((HERE.parent / "mvc" / file).read_bytes()).hexdigest() == digest, file)


def run():
    command = [sys.executable, "-I", "-B"]
    manifest(HERE, "probe.sha256")
    manifest(HERE, "pressure.sha256")
    check({f.stem for f in HERE.glob("*.json")} == set(CASES), "sample sets")
    check({f.stem for f in HERE.glob("*.csv")} == set(CASES), "summary sets")
    trees = {}
    with tempfile.TemporaryDirectory() as work:
        directory = Path(work)
        for template in ("long", "mixed"):
            variant(template, directory / template)
        for tag, commits in CASES.items():
            folder = directory / tag
            data = json.loads((HERE / (tag + ".json")).read_text())
            restore(data, folder)
            for phase, revision in zip(PHASES, commits, strict=True):
                head, tree = (folder / phase / "identity.txt").read_text().splitlines()[:2]
                check(head == revision and trees.setdefault(head, tree) == tree, (tag, phase))
            if tag in ("core", "read"):
                result = directory / (tag + ".csv")
                subprocess.run([*command, HERE.parent / "encoding/summary.py", tag, folder, result], check=True)
                output = result.read_bytes()
            else:
                script = HERE / "report.py"
                if tag.startswith("profile-"):
                    script = HERE.parent / "mvc/profile.py"
                elif tag.startswith("pressure-"):
                    verify_order(folder)
                    script = HERE / "pressure.py"
                elif tag.startswith("long-"):
                    script = directory / "long/report.py"
                output = subprocess.check_output([*command, script, folder])
            check(output == (HERE / (tag + ".csv")).read_bytes(), tag)
            print("PASS", tag, len(list(csv.DictReader(output.decode().splitlines()))), "rows")


if __name__ == "__main__":
    if len(sys.argv) == 1:
        run()
    elif len(sys.argv) == 3:
        variant(sys.argv[1], Path(sys.argv[2]))
    else:
        raise SystemExit("Supply no arguments to verify, or long|mixed and a new directory to create a variant.")
