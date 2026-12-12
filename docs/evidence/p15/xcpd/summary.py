"""Validate XCPD benchmark data and tabulate medians for every outcome."""
import csv
import hashlib
import math
import sys
from pathlib import Path
from statistics import median

HERE = Path(__file__).resolve().parent
RUNTIMES = {"net10.0": "10.0.8", "net11.0": "11.0.1"}
MODES = ("stock", "reflection", "generated")


def verify(folder, manifest, files):
    seen = set()
    for row in (folder / manifest).read_text().splitlines():
        digest, path = row.split("  ")
        if path in seen or path not in files or hashlib.sha256((folder / path).read_bytes()).hexdigest() != digest:
            raise ValueError(row)
        seen.add(path)
    if files != seen:
        raise ValueError(files ^ seen)


def read(folder):
    files = {f"{tfm}-{mode}-{trial}.csv": (version, mode) for tfm, version in RUNTIMES.items()
             for mode in MODES for trial in range(1, 4)}
    verify(folder, "samples.sha256", set(files) | {"identity.txt", "assemblies.sha256"})
    groups = {}
    for name, (version, mode) in sorted(files.items()):
        with (folder / name).open() as stream:
            for row, seed in zip(csv.DictReader(stream), range(1, 5), strict=True):
                if (row["runtime"], row["mode"], int(row["seed"]), int(row["warm"]), int(row["requests"])) != (
                        version, mode, seed, 512, 1024):
                    raise ValueError(row)
                for key in ("request_bytes", "response_bytes", "B_per_op", "rps", "p95_ms", "gen0", "gen1", "gen2"):
                    if float(row[key]) < 0 or not math.isfinite(float(row[key])):
                        raise ValueError(row)
                groups.setdefault((version, seed, mode), []).append(row)
    return groups


if __name__ == "__main__":
    verify(HERE, "probe.sha256", {"Pipeline/Program.cs", "Pipeline/Pipeline.csproj", "measure.sh", "verify.py", "ihe.sha256"})
    data = read(Path(sys.argv[1]) if len(sys.argv) > 1 else HERE / "data")
    print("runtime seed mode B/op requests/s p95_ms total_gen0 total_gen1 total_gen2")
    for key, rows in sorted(data.items()):
        print(*key, *(round(median(float(r[s]) for r in rows), 3) for s in ("B_per_op", "rps", "p95_ms")),
              *(sum(int(r[s]) for r in rows) for s in ("gen0", "gen1", "gen2")))
