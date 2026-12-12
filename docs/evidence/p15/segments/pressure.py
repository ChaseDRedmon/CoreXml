"""Check all processes and summarize first-large and warmed observations separately."""
import csv
from hashlib import sha256
from itertools import product
from math import isfinite
from pathlib import Path
from statistics import median
import sys


def require(ok, detail):
    if not ok:
        raise ValueError(detail)


def check(root, manifest, names):
    for line in (root / manifest).read_text().splitlines():
        digest, name = line.split()
        names.remove(name)
        require(sha256((root / name).read_bytes()).hexdigest() == digest, name)
    require(not names, names)


def verify(root, runtimes, cases):
    require((root / "base/inputs.sha256").read_bytes() ==
            (root / "candidate/inputs.sha256").read_bytes(), "probe identity")
    phases = ["base", "candidate"]
    check(root, "roots.sha256", {"version.txt", "order.txt", *(p + "/samples.sha256" for p in phases)})
    loads = {}
    for phase in phases:
        folder = root / phase
        files = {"identity.txt", "inputs.sha256", "assemblies.sha256"}
        files.update(f"{n}-{kind}-{mode}-{trial}.{ext}"
                     for (n, kind, mode), trial, ext in product(cases, range(1, 5), ("csv", "log")))
        check(folder, "samples.sha256", files)
        assemblies = {}
        for line in (folder / "assemblies.sha256").read_text().splitlines():
            digest, path = line.split()
            assemblies[path] = digest
        for n in runtimes:
            loads[phase, n] = {name: assemblies.pop(f"build/bin/Control/release_net{n}.0/{name}.dll")
                               for name in ("Control", "WebProbe", "System.Text.Xml", "System.Text.Xml.AspNetCore")}
        require(not assemblies, assemblies)
    order = []
    for (n, kind, mode), trial in product(cases, range(1, 5)):
        tag = f"{n}-{kind}-{mode}-{trial}"
        for phase in phases if trial % 2 else reversed(phases):
            order.append(phase + " " + tag)
            hashes = {name: digest.lower() for name, digest in
                      [line.split() for line in (root / phase / (tag + ".log")).read_text().splitlines()]}
            require(hashes == loads[phase, n], tag)
    require((root / "order.txt").read_text().splitlines() == order, "process order")


def summarize(folder, case, runtime):
    n, kind, mode = case
    first, samples = [], []
    for trial in range(1, 5):
        with (folder / f"{n}-{kind}-{mode}-{trial}.csv").open() as f:
            rows = list(csv.DictReader(f))
        require(len(rows) == 6, case)
        for i, row in enumerate(rows, -1):
            require((row["runtime"], row["workload"], row["mode"]) == (runtime, kind, mode), case)
            require(int(row["interval"]) == i and int(row["ops"]) == (1 if i == -1 else 256), row)
            require(all(isfinite(float(row[k])) and float(row[k]) >= 0
                        for k in ("managed_B_op", "us_op", "gen0", "gen1", "gen2", "pause_ms",
                                  "heap_B", "fragmented_B", "committed_B")), row)
            require(int(row["fragmented_B"]) <= int(row["heap_B"]), row)
        first.append(float(rows[0]["managed_B_op"]))
        samples.append(rows[1:])

    def middle(field):
        estimates = [median(float(row[field]) for row in proc) for proc in samples]
        return round(median(estimates), 4)

    allocations = [float(r["managed_B_op"]) for proc in samples for r in proc]
    gen2 = sum(int(r["gen2"]) for proc in samples for r in proc)
    pause_ms = sum(float(r["pause_ms"]) for proc in samples for r in proc)
    return [median(first), middle("managed_B_op"), min(allocations), max(allocations),
            middle("us_op"), gen2, round(pause_ms * 1000 / 5120, 3), int(middle("heap_B")),
            int(middle("fragmented_B")), int(middle("committed_B"))]


root = Path(sys.argv[1])
runtimes = {"10": "10.0.8", "11": "11.0.1"}
cases = list(product(runtimes, ("plain", "escaped", "partial", "kestrel"), ("reflection", "generated")))
verify(root, runtimes, cases)
report = csv.writer(sys.stdout, lineterminator="\n")
report.writerow(["runtime", "workload", "mode", "phase", "warm_ops", "first_large_B", "managed_B_op",
                 "min_B", "max_B", "us_op", "gen2", "pause_us_op", "heap_B", "fragmented_B", "committed_B"])
for case in cases:
    for phase in ("base", "candidate"):
        runtime = runtimes[case[0]]
        report.writerow([runtime, *case[1:], phase, 5120, *summarize(root / phase, case, runtime)])
