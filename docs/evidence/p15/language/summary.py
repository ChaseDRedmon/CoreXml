"""Validate identical inputs and runtime binaries, then summarize paired generator runs."""
import csv
from hashlib import sha256
from itertools import product
from math import isfinite
from pathlib import Path
from statistics import median
import sys

HERE = Path(__file__).resolve().parent
ROOT = Path(sys.argv[1]) if len(sys.argv) > 1 else HERE / "data"
PHASES = ("base", "candidate")
VERSIONS = {10: "10.0.8", 11: "11.0.1"}
CASES = list(product(VERSIONS, (1, 250), range(1, 5)))
MODES = ("reflection", "generated")
DIRECTIONS = ("read", "write")


def require(condition, label):
    if not condition:
        raise ValueError(label)


def manifest(path, name):
    lines = (path / name).read_text().splitlines()
    result = {key: digest for digest, key in (line.split() for line in lines)}
    require(len(result) == len(lines) > 0, name)
    return result


def check(path, name, expected):
    files = manifest(path, name)
    require(set(files) == expected, name)
    for key, digest in files.items():
        require(sha256((path / key).read_bytes()).hexdigest() == digest, key)


check(HERE, "probe.sha256", {"Probe/Program.cs", "Probe/Localized.csproj", "pair.sh"})
check(ROOT, "roots.sha256", {"base/samples.sha256", "candidate/samples.sha256", "order.txt"})
order = [f"{phase}/{n}-{size}-{trial}" for n, size, trial in CASES
         for phase in (PHASES if trial % 2 else PHASES[::-1])]
require((ROOT / "order.txt").read_text().splitlines() == order, "order")
results = {}
inputs = {}
libraries = {}
for phase in PHASES:
    path = ROOT / phase
    files = {f"{n}-{size}-{trial}.{ext}" for n, size, trial in CASES for ext in ("csv", "log")}
    check(path, "samples.sha256", files | {"identity.txt", "assemblies.sha256", "generated.sha256"})
    head, tree, sdk, cpu = (path / "identity.txt").read_text().splitlines()
    require(len(head) == len(tree) == 40 and sdk == "11.0.101", phase)
    assemblies = manifest(path, "assemblies.sha256")
    require(len(assemblies) == 5 and sum(k.endswith("System.Text.Xml.SourceGeneration.dll") for k in assemblies) == 1,
            phase)
    for n, size, trial in CASES:
        tag = f"{n}-{size}-{trial}"
        loads = (path / (tag + ".log")).read_text().splitlines()
        require(len(loads) == 2, tag)
        for line, name in zip(loads, ("Localized", "System.Text.Xml"), strict=True):
            digest = assemblies[f"build/bin/Localized/release_net{n}.0/{name}.dll"]
            require(line == name + " " + digest.upper(), tag)
            if name == "System.Text.Xml":
                require(libraries.setdefault(n, digest) == digest, "Runtime mismatch")
        with (path / (tag + ".csv")).open() as f:
            records = csv.DictReader(f)
            for row, (mode, direction, sample) in zip(records, product(MODES, DIRECTIONS, range(5)), strict=True):
                require((row["runtime"], int(row["count"]), row["mode"], row["direction"], int(row["sample"])) ==
                        (VERSIONS[n], size, mode, direction, sample), row)
                require(row["fast"] == str(mode == "generated" and phase == "candidate"), row)
                require(int(row["ops"]) == (8192 if size == 1 else 128), row)
                wire = (row["bytes"], row["sha256"])
                require(inputs.setdefault(size, wire) == wire, "Wire mismatch")
                require(all(isfinite(float(row[k])) and float(row[k]) > 0 for k in ("managed_B_op", "us_op")), row)
                results.setdefault((n, size, mode, direction, phase, trial), []).append(row)

out = csv.writer(sys.stdout, lineterminator="\n")
out.writerow(["runtime", "count", "mode", "operation", "phase", "order", "wire_B",
              "total_ops", "managed_B_op", "us_op", "gen0", "gen1", "gen2"])
for n, size, mode, direction, phase, offset in product(VERSIONS, (1, 250), MODES, DIRECTIONS, PHASES, (1, 2)):
    samples = [results[n, size, mode, direction, phase, i] for i in (offset, offset + 2)]
    def middle(field):
        return round(median(median(float(r[field]) for r in window) for window in samples), 4)
    def total(field):
        return sum(int(r[field]) for window in samples for r in window)
    out.writerow([VERSIONS[n], size, mode, direction, phase, "AB" if offset == 1 else "BA", inputs[size][0],
                  total("ops"), middle("managed_B_op"), middle("us_op"), total("gen0"), total("gen1"), total("gen2")])
