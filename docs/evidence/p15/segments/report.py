"""Check the assembly manifests and join timed and instrumented observations."""
import csv
from hashlib import sha256
from itertools import product
from pathlib import Path
from statistics import median
import sys


def require(ok, case):
    if not ok:
        raise ValueError(case)


def read(root):
    result = {}
    names = {"identity.txt", "assemblies.sha256"}
    names.update(f"net{n}-{kind}.{ext}" for n, kind, ext in product(
        (10, 11), ("rentals", "timing"), ("log", "csv")))
    for line in (root / "samples.sha256").read_text().splitlines():
        digest, name = line.split()
        names.remove(name)
        require(digest == sha256((root / name).read_bytes()).hexdigest(), name)
    require(not names, names)
    source, tree, sdk, run = (root / "identity.txt").read_text().splitlines()
    require(len(source) == len(tree) == 40 and sdk and run.split()[1] == root.name, run)
    assemblies = {}
    for line in (root / "assemblies.sha256").read_text().splitlines():
        digest, name = line.split()
        assemblies[name] = digest
    for n in (10, 11):
        label = f"net{n}"
        hashes = {p: assemblies.pop(f"build/bin/Segmented/release_{label}.0/{p}.dll")
                  for p in ("System.Text.Xml", "Segmented")}
        for kind in ("rentals", "timing"):
            tag = root / f"{label}-{kind}"
            loaded = {name: digest.lower() for name, digest in
                      (line.split() for line in tag.with_suffix(".log").read_text().splitlines())}
            require(hashes == loaded, tag)
            expected = set(product(("reflection", "generated"), ("plain", "escaped"),
                                   ("4096", "1048576"), range(5 if kind == "timing" else 1)))
            with tag.with_suffix(".csv").open() as f:
                for r in csv.DictReader(f):
                    runtime, mode, shape, size = (r[k] for k in ("runtime", "mode", "shape", "wire_B"))
                    expected.remove((mode, shape, size, int(r["sample"])))
                    require(runtime.startswith(f"{n}."), r)
                    key = runtime, mode, shape, size
                    if kind == "rentals":
                        require(int(r["ops"]) == 8 and int(r["rents"]) >= 8, r)
                        result[key] = [r]
                    else:
                        require(int(r["ops"]) == (1024 if size == "4096" else 64), r)
                        require(float(r["us_op"]) > 0 and float(r["managed_B_op"]) > 0, r)
                        result[key].append(r)
            require(not expected, expected)
    require(not assemblies, assemblies)
    return result


def summarize(rows):
    rentals, *samples = rows
    require(len(samples) == 5, rentals)
    return [median(float(s["managed_B_op"]) for s in samples), median(float(s["us_op"]) for s in samples),
            sum(int(s["gen2"]) for s in samples), rentals["max_elements"], rentals["large_rents"]]


root = Path(sys.argv[1])
base = read(root / "base")
candidate = read(root / "candidate")
require(base.keys() == candidate.keys() and len(base) == 16, "unpaired samples")
output = csv.writer(sys.stdout, lineterminator="\n")
output.writerow(["runtime", "mode", "shape", "wire_B", "ops",
                 *(p + "_" + k for p in ("base", "candidate")
                   for k in ("managed_B_op", "us_op", "gen2", "max_elements", "rents_ge_131072"))])
for case in sorted(base):
    output.writerow([*case, sum(int(s["ops"]) for s in base[case][1:]),
                     *summarize(base[case]), *summarize(candidate[case])])
