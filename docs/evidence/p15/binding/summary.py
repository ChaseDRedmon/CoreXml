"""Compare all paired Kestrel trials. Pass the xcpd tools directory when inspecting an external copy."""
import csv
import math
import runpy
import sys
from pathlib import Path
from statistics import median

HERE = Path(__file__).resolve().parent
xcpd = Path(sys.argv[1]) if len(sys.argv) > 1 else HERE.parent / "xcpd"
probe = runpy.run_path(str(xcpd / "summary.py"))
modes = probe["MODES"]
verify = probe["verify"]


def focus(folder):
    groups = {}
    files = {f"net11.0-{mode}-{trial}.csv": mode for mode in modes for trial in range(1, 7)}
    verify(folder, "samples.sha256", set(files) | {"identity.txt", "assemblies.sha256"})
    for name, mode in sorted(files.items()):
        with (folder / name).open() as stream:
            row, = csv.DictReader(stream)
        if (row["runtime"], row["mode"], row["seed"], row["warm"], row["requests"]) != (
                "11.0.1", mode, "1", "8192", "8192"):
            raise ValueError(row)
        groups.setdefault(("11.0.1", 1, mode), []).append(row)
    return groups


def traces(folder):
    with (folder / "allocations.csv").open() as stream:
        rows = list(csv.DictReader(stream))
    names = {f"{tfm}-{mode}" for tfm in probe["RUNTIMES"] for mode in modes}
    for row in rows:
        tag = row["runtime"] + "-" + row["mode"]
        names.remove(tag)
        counts = (folder / (tag + ".counts")).read_text().split()
        if counts != ["Total", row["events"], "lost", "0", "Allocation", "ticks", row["ticks"]] or row["lost"] != "0":
            raise ValueError(row)
    if names:
        raise ValueError(names)


def metrics(rows):
    for row in rows:
        for key in ("B_per_op", "rps", "p95_ms", "gen0", "gen1", "gen2"):
            if float(row[key]) < 0 or not math.isfinite(float(row[key])):
                raise ValueError(row)
    return [median(float(row[key]) for row in rows) for key in ("B_per_op", "rps", "p95_ms")] + [
        sum(int(row[key]) for row in rows) for key in ("gen0", "gen1", "gen2")]


def compare(name, read):
    root = HERE / "data" / name
    before, after = (read(root / phase) for phase in ("base", "candidate"))
    if before.keys() != after.keys():
        raise ValueError("Unmatched results")
    for key in sorted(before):
        a, b = before[key], after[key]
        if len({(row["request_bytes"], row["response_bytes"]) for row in a + b}) != 1:
            raise ValueError(key)
        old, new = metrics(a), metrics(b)
        wins = [sum(float(y[m]) < float(x[m]) for x, y in zip(a, b, strict=True)) for m in ("B_per_op", "rps")]
        print(name, *key, *(f"{x:.3f}/{y:.3f}" for x, y in zip(old[:3], new[:3])),
              *(f"{x}/{y}" for x, y in zip(old[3:], new[3:])), *wins, sep=" ")


if __name__ == "__main__":
    verify(HERE, "probe.sha256", {"Trace/Program.cs", "Trace/Trace.csproj", "allocations.py", "pair.sh", "focus.sh"})
    for phase in ("base", "candidate"):
        traces(HERE / "data/pair" / phase)
        if (HERE / "data/pair" / phase / "identity.txt").read_bytes() != (
                HERE / "data/focus" / phase / "identity.txt").read_bytes():
            raise ValueError(phase)
    print("job runtime seed mode B/op req/s p95_ms Gen0 Gen1 Gen2 pairs_with_lower_B pairs_with_lower_rate")
    compare("pair", probe["read"])
    compare("focus", focus)
