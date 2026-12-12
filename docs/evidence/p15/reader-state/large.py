"""Recheck large, warmed HTTP reads using an alternating set of paired processes."""
import csv
import hashlib
import itertools
import math
from pathlib import Path
from statistics import median
import sys


def digests(file):
    entries = [line.split(maxsplit=1) for line in file.read_text().splitlines()]
    result = {name: digest for digest, name in entries}
    assert len(entries) == len(result) and all(len(h) == 64 and int(h, 16) for h in result.values())
    return result


def main(root):
    cases = list(itertools.product(("10", "11"), ("generated", "reflection"),
                                   ("windows-1252", "us-ascii"), ("read-known", "read-chunked")))
    phases = ("base", "candidate")
    runs = [(case, phase, trial, f"{phase}-{'-'.join(case)}-{trial}")
            for case in cases for trial in range(1, 5) for phase in (phases if trial % 2 else phases[::-1])]
    assert (root / "order").read_text().splitlines() == [key for _, _, _, key in runs]
    receipts = digests(root / "large-receipts.sha256")
    assert set(receipts) == {"host", "order", "inputs.sha256", "assemblies.sha256",
                             "base.identity", "candidate.identity"} | {key + ".log" for _, _, _, key in runs}
    for name, digest in receipts.items():
        assert hashlib.sha256((root / name).read_bytes()).hexdigest() == digest, name
    assemblies = digests(root / "assemblies.sha256")
    values = {}
    for case, phase, trial, name in runs:
        n, mode, charset, operation = case
        runtime = {"10": "10.0.8", "11": "11.0.1"}[n]
        header = (root / (name + ".log")).read_text().splitlines()
        assert header[0] == f"{runtime} 1 {operation} {charset} {mode} 1048576"
        for assembly in ("EncodingProbe", "System.Net.Http.Xml", "System.Text.Xml", "System.Text.Xml.Healthcare.Contracts"):
            path = f"{phase}/bin/EncodingProbe/release_net{n}.0/{assembly}.dll"
            assert f"{assembly} {assemblies[path].upper()}" in header[1:5]
        data = list(csv.reader(header[5:]))
        assert len(data) == 5
        for i, row in enumerate(data):
            assert len(row) == 16
            assert row[:8] == [runtime, operation, mode, "1048576", charset, "1048576", str(i), "128"]
            assert all(math.isfinite(float(x)) and float(x) > 0 for x in row[8:10])
        values.setdefault((case, phase), []).append(data)
    output = csv.writer(sys.stdout, lineterminator="\n")
    output.writerow(["runtime", "mode", "charset", "operation", "phase", "calls", "managed_B_op",
                     "min_B", "max_B", "us_op", "gen0", "gen1", "gen2"])
    for case in cases:
        runtime = {"10": "10.0.8", "11": "11.0.1"}[case[0]]
        for phase in phases:
            procs = values[case, phase]
            assert len(procs) == 4
            sizes = [float(row[8]) for proc in procs for row in proc]
            stats = [median(median(float(row[i]) for row in proc) for proc in procs) for i in (8, 9)]
            counts = [sum(int(row[i]) for proc in procs for row in proc) for i in (12, 13, 14)]
            output.writerow([runtime, *case[1:], phase, 2560, round(stats[0], 3), min(sizes), max(sizes),
                             round(stats[1], 3), *counts])


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Assertions required")
    main(Path(sys.argv[1]))
