"""Verify an isolated baseline and candidate captured with pair.sh."""
from pathlib import Path
from statistics import median
import csv
import itertools
import hashlib
import math
import sys


def digests(file):
    rows = [line.split() for line in file.read_text().splitlines()]
    data = {name: digest for digest, name in rows}
    assert len(data) == len(rows)
    return data


def summarize(folder):
    sums = digests(folder / "samples.sha256")
    assert set(sums) == {"runs.csv", "runs.log", "assemblies.sha256", "identity.txt"}
    for name, digest in sums.items():
        assert hashlib.sha256((folder / name).read_bytes()).hexdigest() == digest
    assembly = digests(folder / "assemblies.sha256")
    settings = (folder / "identity.txt").read_text().splitlines()
    with (folder / "runs.csv").open() as fp:
        rows = list(csv.DictReader(fp))
    lines = (folder / "runs.log").read_text().splitlines()
    expected = list(itertools.product(("10.0.8", "11.0.1"), (24, 64, 256, 1024, 4096), ("single", "resume")))
    assert len(lines) == len(expected) and len(rows) == 7 * len(expected)
    results = {}
    for i, (runtime, count, mode) in enumerate(expected):
        samples = rows[7*i:7*i+7]
        data = ("<r" + "".join(f" fieldKey{j}='v'" for j in range(count)) + "/>").encode()
        file = f"build/bin/Wide/release_net{runtime[:2]}.0/System.Text.Xml.dll"
        assert lines[i].split() == [runtime, str(count), mode, "1",
                                    hashlib.sha256(data).hexdigest().upper(), assembly[file].upper()]
        assert [r["sample"] for r in samples] == list("0123456")
        iterations = {24: 8192, 64: 4096, 256: 512, 1024: 32, 4096: 3}[count]
        for r in samples:
            assert (r["runtime"], int(r["count"]), r["mode"]) == (runtime, count, mode)
            assert int(r["wire_bytes"]) == len(data) and int(r["ops"]) == iterations
            assert 0 < float(r["us_op"]) < math.inf and 0 <= float(r["managed_B_op"]) < math.inf
            assert all(int(r[k]) >= 0 for k in ("gen0", "gen1", "gen2"))
        results[runtime, count, mode] = dict(
            managed_B_op=median(float(r["managed_B_op"]) for r in samples),
            us_op=median(float(r["us_op"]) for r in samples),
            **{k: sum(int(r[k]) for r in samples) for k in ("gen0", "gen1", "gen2")})
    print(settings, sum(int(r["ops"]) for r in rows), "measured calls")
    return results, settings[2:]


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Assertions required")
    source, target = map(Path, sys.argv[1:])
    base, config = summarize(source / "base")
    candidate, other = summarize(source / "candidate")
    assert config == other
    rows = []
    for key, before in base.items():
        after = candidate[key]
        row = dict(zip(("runtime", "count", "mode"), key))
        for k in before:
            row["before_" + k] = before[k]
            row["after_" + k] = after[k]
        rows.append(row)
    with target.open("x", newline="") as fp:
        writer = csv.DictWriter(fp, fieldnames=list(rows[0]), lineterminator="\n")
        writer.writeheader()
        writer.writerows(rows)
