"""Verify the captured inputs and summarize all three intervals per case."""
import csv
from hashlib import sha256
from itertools import product
from math import isfinite
from pathlib import Path
from statistics import median
import sys


def require(ok, context):
    if not ok:
        raise ValueError(context)


def verify_files(path):
    expected = {"identity.txt", "assemblies.sha256", "net10.csv", "net11.csv", "net10.log", "net11.log"}
    for line in (path / "samples.sha256").read_text().splitlines():
        digest, name = line.split()
        expected.remove(name)
        require(sha256((path / name).read_bytes()).hexdigest() == digest, name)
    require(not expected, expected)


def load_samples(path):
    verify_files(path)
    head, tree, sdk, run = (path / "identity.txt").read_text().splitlines()
    require(len(head) == len(tree) == 40 and sdk, "source identity")
    affinity, *options = run.split()
    assemblies = {}
    for line in (path / "assemblies.sha256").read_text().splitlines():
        digest, name = line.split()
        assemblies[name] = digest
    for target in ("10", "11"):
        label = "net" + target
        pending = set(PROJECTS)
        for line in (path / (label + ".log")).read_text().splitlines():
            name, digest = line.split()
            pending.remove(name)
            key = f"build/bin/WebProbe/release_{label}.0/{name}.dll"
            require(assemblies.pop(key) == digest.lower(), key)
        require(not pending, pending)
        with (path / (label + ".csv")).open() as f:
            groups = {}
            for row in csv.DictReader(f):
                require(row["runtime"].split(".")[0] == target and row["cpus"] == "4", row)
                key = tuple(row[k] for k in FIELDS)
                groups.setdefault(key, []).append(row)
        require(groups.keys() == expected_cases(*options), "incomplete matrix")
        for key, samples in sorted(groups.items()):
            require(sorted(s["sample"] for s in samples) == ["0", "1", "2"], key)
            first = samples[0]
            for name in ("runtime", "request_bytes", "reply_bytes", "ops"):
                require(len({s[name] for s in samples}) == 1, key)
            check_wire(first)
            require(int(first["reply_bytes"]) > 0, key)
            result = [first["runtime"], *key, first["request_bytes"], first["reply_bytes"], 3 * int(first["ops"])]
            for metric in ("us_op", "managed_B_op"):
                values = [float(s[metric]) for s in samples]
                require(all(isfinite(v) and v > 0 for v in values), key)
                result.extend((median(values), min(values), max(values)))
            for n in range(3):
                counts = [int(s["gen" + str(n)]) for s in samples]
                require(min(counts) >= 0, key)
                result.append(sum(counts))
            yield result
    require(not assemblies, assemblies)


FIELDS = ("soap", "addressing", "codepage", "mode")
PROJECTS = ("WebProbe", "System.Text.Xml", "System.Text.Xml.CoreWCF", "CoreWCF.Primitives")


def expected_cases():
    return set(product(("11", "12"), ("0", "10", "2004"), ("65001", "1200", "1201"),
                       ("stock", "reflection", "generated")))


def check_wire(row):
    require(int(row["ops"]) == 128 and int(row["request_bytes"]) > 0, row)


if __name__ == "__main__":
    rows = list(load_samples(Path(sys.argv[1])))
    output = csv.writer(sys.stdout, lineterminator="\n")
    output.writerow(["runtime", *FIELDS, "request_bytes", "reply_bytes", "ops", "us_op", "min_us", "max_us",
                     "managed_B_op", "min_B", "max_B", "gen0", "gen1", "gen2"])
    output.writerows(rows)
