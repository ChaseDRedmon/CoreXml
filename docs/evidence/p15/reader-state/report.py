"""Regenerate per-process allocation and sample tables. Only untraced rows are timed."""
from pathlib import Path
from statistics import median
import csv
import hashlib
import json
import math
import sys


def hashes(path):
    pairs = [line.split(maxsplit=1) for line in path.read_text().splitlines()]
    result = {name: digest for digest, name in pairs}
    assert len(pairs) == len(result) and all(len(h) == 64 and int(h, 16) for h in result.values())
    return result


def export(path, rows):
    with path.open("x", newline="") as f:
        out = csv.DictWriter(f, fieldnames=list(rows[0]), lineterminator="\n")
        out.writeheader()
        out.writerows(rows)


def analyze(folder, label, timed, samples):
    order = (folder / "order").read_text().splitlines()
    expected = [f"{phase}-{n}-{mode}-{encoding}"
                for phase in ("time", "trace")
                for n in (10, 11) for mode in ("reflection", "generated")
                for encoding in ("utf-8", "iso-8859-1", "windows-1252", "us-ascii", "utf-16le", "utf-16be", "utf-16")
                if phase == "time" or encoding in {"utf-8", "iso-8859-1", "utf-16le"}]
    assert order == expected
    receipts = hashes(folder / "receipts.sha256")
    assert set(receipts) == {"order", "assemblies.sha256", "inputs.sha256", "identity"} | {
        key + ext for key in order for ext in ((".log",) if key.startswith("time") else (".log", ".json", ".nettrace"))}
    for file, digest in receipts.items():
        if not file.endswith(".nettrace"):
            assert hashlib.sha256((folder / file).read_bytes()).hexdigest() == digest
    commit, tree, sdk, tool, cpu = (folder / "identity").read_text().splitlines()
    assert len(commit) == len(tree) == 40
    assemblies = hashes(folder / "assemblies.sha256")
    for key in order:
        phase, n, mode, charset = key.split("-", 3)
        log = (folder / (key + ".log")).read_text().splitlines()
        runtime = "10.0.8" if n == "10" else "11.0.1"
        assert log[0] == f"{runtime} 1 read-chunked {charset} {mode} 4096"
        for name in ("System.Text.Xml", "System.Net.Http.Xml", "System.Text.Xml.Healthcare.Contracts", "EncodingProbe"):
            assembly = f"build/bin/EncodingProbe/release_net{n}.0/{name}.dll"
            assert f"{name} {assemblies[assembly].upper()}" in log[1:5]
        data = list(csv.reader(log[5:]))
        assert len(data) == 5
        for number, row in enumerate(data):
            assert row[:8] == [runtime, "read-chunked", mode, "4096", charset,
                               "4098" if charset == "utf-16" else "4096", str(number), "8192"]
            assert len(row) == 16
            assert all(math.isfinite(float(x)) and float(x) > 0 for x in row[8:10])
        ids = dict(stage=label, commit=commit, runtime=runtime, mode=mode, charset=charset)
        if phase == "time":
            sizes = [float(row[8]) for row in data]
            timed.append(dict(**ids, operations=40960, managed_B_op=median(sizes), min_B=min(sizes), max_B=max(sizes),
                              us_op=median(float(row[9]) for row in data),
                              **{f"gen{g}": sum(int(row[12 + g]) for row in data) for g in range(3)}))
        else:
            d = json.loads((folder / (key + ".json")).read_text())
            assert d["EventsLost"] == 0 and d["ticks"] == sum(x["Count"] for x in d["sites"]) > 0
            for site in d["sites"]:
                assert site["Bytes"] >= 0 and site["Count"] > 0
                samples.append(dict(**ids, **site))
    return sdk, tool, cpu, receipts["inputs.sha256"]


if __name__ == "__main__":
    output = Path(sys.argv[1])
    output.mkdir()
    timed, samples, keys = [], [], set()
    inputs = None
    for path in map(Path, sys.argv[2:]):
        assert path.name not in keys
        keys.add(path.name)
        actual = analyze(path, path.name, timed, samples)
        if inputs is None:
            inputs = actual
        assert inputs == actual
    assert len(timed) == len(keys) * 28 and len(set(row["commit"] for row in timed)) == len(keys)
    export(output / "timed.csv", timed)
    export(output / "samples.csv", samples)
