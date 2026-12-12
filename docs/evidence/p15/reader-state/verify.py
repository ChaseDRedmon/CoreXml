"""Verify the archived identities, traces and measurements and reproduce each CSV."""
from pathlib import Path
import csv
import json
import runpy
import subprocess
import sys
import tempfile


HERE = Path(__file__).resolve().parent
SEGMENTS = HERE.parent / "segments"
ENCODING = HERE.parent / "encoding"
CHECKS = runpy.run_path(str(SEGMENTS / "verify.py"))
COMMAND = [sys.executable, "-I", "-B"]
BINDERS = {
    "bulk": "2700259e03b7e5249808c1904925bc8e0b1df56d",
    "stream": "60ebf6599c8205aaee908c49e53b952fdbfd59bf",
    "tail": "69831fa4d89858d38921e52ac1b9b2a01139c6e0",
    "state": "c90609f90d751d8f3baba191a3ee5aa463958c92",
    "plans": "f451e9a8329590bef24d121705ade81e9a2e2909",
    "pipe": "075990762563120d12d424a74134f2925c927a49",
    "reuse": "5ea739bf6797405f8a79d830f73c1d3ca0bb84a5",
}
QUOTA = ("4cf4f0e854fe0129d6e81044c73dbf70884cd0db", "84fb6618a485fe51f3c73aeb3ba6c580991175c5")
LITERAL = ("ac6a01b514ab5f145aee38c2109692bac6d592cf", "6d71a5e0fbca4b1495825d560fde9ee42d632bd8")
CONTROLS = {
    "core": "f11b2b47c57c547773fb96b993651ffe81dc36b8",
    "read": BINDERS["bulk"],
    "pressure": BINDERS["tail"],
}


def compare(tag, content):
    assert content == (HERE / (tag + ".csv")).read_bytes(), tag
    print("PASS", tag, len(list(csv.DictReader(content.decode().splitlines()))), "rows")


def verify():
    if not __debug__:
        raise SystemExit("Assertions required")
    for directory, name in [(HERE, "probe.sha256"), (HERE, "source.sha256"), (HERE, "large.sha256"),
                            (HERE, "calls.sha256"), (HERE, "background.sha256"), (HERE, "studies.sha256"),
                            (SEGMENTS / "gc", "diagnostics.sha256"),
                            (ENCODING, "probe.sha256"), (SEGMENTS, "pressure.sha256")]:
        CHECKS["manifest"](directory, name)
    gc = runpy.run_path(str(HERE / "diagnose.py"))
    shapes = gc["SHAPES"]
    assert {p.stem for p in HERE.glob("*.json")} == set(BINDERS) | set(CONTROLS) | {"literal", "literal_gc", "heap", "known", "quotas", "final-pressure", "large", "calls", "background", "on", "off", *shapes}
    trees = {}

    def identity(path, expected):
        head, tree = path.read_text().splitlines()[:2]
        assert head == expected and trees.setdefault(head, tree) == tree, path

    with tempfile.TemporaryDirectory() as scratch:
        root = Path(scratch)
        for label in ["final-pressure", *BINDERS, *CONTROLS, "large", "calls", *shapes]:
            contents = json.loads((HERE / (label + ".json")).read_text())
            CHECKS["restore"](contents, root / label)
        for label, expected in BINDERS.items():
            identity(root / label / "identity", expected)
        subprocess.run([*COMMAND, HERE / "report.py", root / "results",
                        *(root / label for label in BINDERS)], check=True)
        for tag in ["timed", "samples"]:
            compare(tag, (root / "results" / (tag + ".csv")).read_bytes())
        large = root / "large"
        identity(large / "base.identity", BINDERS["bulk"])
        identity(large / "candidate.identity", BINDERS["reuse"])
        compare("large", subprocess.check_output([*COMMAND, HERE / "large.py", large]))
        calls = root / "calls"
        identity(calls / "base.identity", BINDERS["bulk"])
        identity(calls / "candidate.identity", BINDERS["reuse"])
        compare("calls", subprocess.check_output([*COMMAND, HERE / "calls.py", calls]))
        study = root / "background"
        CHECKS["restore"](json.loads((HERE / "background.json").read_text()), study)
        for mode in ("on", "off"):
            CHECKS["restore"](json.loads((HERE / (mode + ".json")).read_text()), study / mode)
            compare(mode, subprocess.check_output([*COMMAND, HERE / "calls.py", study / mode]))
        compare("background", subprocess.check_output([*COMMAND, HERE / "background.py", calls, study]))
        compare("histograms", subprocess.check_output([*COMMAND, HERE / "histograms.py"]))
        for shape in shapes:
            tools, study = root / (shape + "-tools"), root / shape
            gc["prepare"](SEGMENTS / "gc", tools, shape)
            for side in ["base", "candidate"]:
                for suffix, target in [("txt", "identity.txt"), ("sha256", "assemblies.sha256")]:
                    assert (study / f"{side}.{suffix}").read_bytes() == (root / "pressure" / side / target).read_bytes()
            report = root / (shape + ".csv")
            gc["report"](tools, study, report)
            compare(shape, report.read_bytes())
        final = root / "final-pressure"
        CHECKS["verify_order"](final)
        identity(final / "base/identity.txt", BINDERS["tail"])
        identity(final / "candidate/identity.txt", QUOTA[0])
        assert trees[QUOTA[0]] == QUOTA[1]
        compare("final-pressure", subprocess.check_output([*COMMAND, SEGMENTS / "pressure.py", final]))
        path = HERE / "quotas.json"
        quotas = json.loads(path.read_text())
        for role, folder in [("tail", root / "pressure/base"), ("reuse", root / "pressure/candidate"),
                             ("quota", final / "candidate")]:
            assert (folder / "identity.txt").read_text() == quotas["identities"][role]
            assert (folder / "assemblies.sha256").read_text() == quotas["assemblies"][role]
        compare("quotas", subprocess.check_output([*COMMAND, HERE / "quota.py", path]))
        compare("literal", subprocess.check_output([
            *COMMAND, HERE / "known.py", HERE / "literal.json", *QUOTA, *LITERAL]))
        compare("literal_gc", subprocess.check_output([
            *COMMAND, HERE / "literal_gc.py", HERE / "literal.json", HERE / "literal_gc.json"]))
        compare("heap", subprocess.check_output([*COMMAND, HERE / "heap.py", HERE / "heap.json"]))
        compare("known", subprocess.check_output([*COMMAND, HERE / "known.py", HERE / "known.json", *QUOTA]))
        for tag, expected in CONTROLS.items():
            folder = root / tag
            identity(folder / "base/identity.txt", expected)
            identity(folder / "candidate/identity.txt", BINDERS["reuse"])
            if tag == "pressure":
                CHECKS["verify_order"](folder)
                data = subprocess.check_output([*COMMAND, SEGMENTS / "pressure.py", folder])
            else:
                report = root / (tag + ".csv")
                subprocess.run([*COMMAND, ENCODING / "summary.py", tag, folder, report], check=True)
                data = report.read_bytes()
            compare(tag, data)


if __name__ == "__main__":
    verify()
