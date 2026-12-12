"""Verify the archived deferred discovery measurements and summarize complete pairs."""
import csv
import math
from pathlib import Path
import runpy
from statistics import median
import sys

HERE = Path(__file__).resolve().parent
SYNC = runpy.run_path(str(HERE.parents[1] / "p15/xcpd/summary.py"))
ROOT = Path(sys.argv[1]) if len(sys.argv) > 1 else HERE / "data"
SYNC["verify"](HERE, "probe.sha256", {"Sequence/Program.cs", "Sequence/Sequence.csproj", "verify.py", "measure.sh", "ihe.sha256"})
files = {f"{tfm}-{mode}-{idx}.csv": (runtime, mode) for tfm, runtime in SYNC["RUNTIMES"].items()
         for mode in SYNC["MODES"] for idx in range(1, 4)}
SYNC["verify"](ROOT, "samples.sha256", set(files) | {"assemblies.sha256", "identity.txt"})
cells = {}
for filename, expected in files.items():
    with (ROOT / filename).open() as source:
        row, = csv.DictReader(source)
    if (row["runtime"], row["mode"]) != expected:
        raise ValueError(row)
    if tuple(int(row[key]) for key in ("warm_pairs", "pairs", "discoveries", "http_exchanges")) != (256, 512, 1024, 2048):
        raise ValueError(row)
    data = tuple(float(row[key]) for key in ("B_per_discovery", "discoveries_per_s", "p95_pair_ms", "gen0", "gen1", "gen2"))
    if any(value < 0 or not math.isfinite(value) for value in data):
        raise ValueError(row)
    cells.setdefault(expected, []).append(data)
print("runtime mode B_per_discovery discoveries_per_s p95_pair_ms total_gen0 total_gen1 total_gen2")
for key, rows in cells.items():
    print(*key, *(median(col) if idx < 3 else int(sum(col)) for idx, col in enumerate(zip(*rows))))
