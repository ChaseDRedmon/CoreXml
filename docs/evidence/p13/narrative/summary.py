"""Validate the two archived measurement sets and print the median per cell."""
import csv
import hashlib
import math
from pathlib import Path
from statistics import median

ROOT = Path(__file__).resolve().parent
PHASES = {"d": "e67f9a293a94fe5d61ce4ce8506dbb3036669615",
          "e": "dff8934fdc6cf5fac393d28dddb725fa2ed9adef"}
RUNTIMES = {"net10.0": "10.0.8", "net11.0": "11.0.1"}
SHAPES = {0: (51, 6000), 1: (99, 6000), 16: (870, 1200), 256: (13506, 160)}
SAMPLES = {}


def verify(folder, manifest, files):
    names = set()
    for line in (folder / manifest).read_text().splitlines():
        digest, name = line.split("  ")
        if name in names or name not in files or hashlib.sha256((folder / name).read_bytes()).hexdigest() != digest:
            raise ValueError(line)
        names.add(name)
    if names != files:
        raise ValueError(files ^ names)


verify(ROOT, "probe.sha256", {"Probe/Probe.csproj", "Probe/Program.cs", "measure.sh"})
for phase, rev in PHASES.items():
    folder = ROOT / "data" / phase
    paths = {f"{stage}-{tfm}-{i}.csv": (stage, version)
             for stage in ("base", "candidate") for tfm, version in RUNTIMES.items() for i in range(1, 7)}
    verify(folder, "samples.sha256", set(paths) | {"assemblies.sha256", "identity.txt"})
    identity = (folder / "identity.txt").read_text().splitlines()
    if identity[:4] != ["11.0.101", "f11b2b47c57c547773fb96b993651ffe81dc36b8",
                        "6bff18204186099da6b135c7a56710d12735d931", rev]:
        raise ValueError(identity)
    for filename, (stage, runtime) in paths.items():
        expected = {(n, mode, action) for n in SHAPES if n == 0 or stage == "candidate"
                    for mode in ("reflection", "generated") for action in ("read", "pipe", "write")}
        with (folder / filename).open() as source:
            for row in csv.DictReader(source):
                key = (int(row["items"]), row["binder"], row["operation"])
                expected.remove(key)
                if runtime != row["runtime"] or SHAPES[key[0]] != (int(row["bytes"]), int(row["iterations"])):
                    raise ValueError(row)
                stats = float(row["B_per_op"]), float(row["us_per_op"]), *(int(row[f"gen{i}"]) for i in range(3))
                if any(value < 0 or not math.isfinite(value) for value in stats):
                    raise ValueError(row)
                SAMPLES.setdefault((runtime, *key), {}).setdefault((phase, stage), []).append(stats)
        if expected:
            raise ValueError(expected)

print("runtime items binder action D-base_B D_B E-base_B E_B E_us min_us max_us gen0 gen1 gen2")
for key, groups in sorted(SAMPLES.items()):
    def allocation(phase, stage):
        return round(median(sample[0] for sample in groups[phase, stage])) if (phase, stage) in groups else "-"
    final = groups["e", "candidate"]
    times = [sample[1] for sample in final]
    print(*key, *(allocation(p, s) for p in PHASES for s in ("base", "candidate")),
          round(median(times), 3), min(times), max(times), *(sum(row[i] for row in final) for i in range(2, 5)))
