"""Verify retained two-process measurements or import a new measurement directory."""
import argparse
import csv
from hashlib import sha256
from itertools import product
import json
from pathlib import Path
import re
from statistics import median

MIB = 1 << 20
SHAPES = ("text", "mtom", "document")
MODES = ("stock", "reflection", "generated")
DIRECTIONS = ("upload", "download")
ROLES = ("server", "client")
BATCHES = ("wire-1", "wire-64", "controls", "flow-1", "flow-2", "flow-3", "pause", "stacks")


def require(ok, message):
    if not ok:
        raise ValueError(message)


def reference(size):
    block = bytes(((i * 31) ^ (i >> 9)) & 255 for i in range(1 << 17))
    h = sha256()
    for _ in range(size * 8):
        h.update(block)
    return h.hexdigest()


def load_rows(folder):
    with (folder / "samples.ndjson").open() as stream:
        yield from map(json.loads, stream)


def collect(source, output):
    with (output / "samples.ndjson").open("x") as retained:
        for batch in BATCHES:
            for row in load_rows(source / batch):
                for role in ROLES:
                    raw = source / batch / row["case"] / (role + ".txt")
                    sample, = [json.loads(line) for line in raw.read_text().splitlines() if line.startswith('{"role"')]
                    require(sample == row[role], f"Different {role} result at {raw}")
                print(json.dumps(dict(batch=batch, **row), separators=(",", ":")), file=retained)
    traces = {}
    for file in sorted((source / "trace-data").glob("*.ndjson")):
        counts = file.with_suffix(".counts").read_text()
        total, lost, ticks = map(int, re.fullmatch(r"Total (\d+) lost (\d+)\s+Allocation ticks (\d+)\s*", counts).groups())
        large = []
        maximum = seen = 0
        with file.open() as records:
            for sample in map(json.loads, records):
                seen += 1
                size = sample["ObjectSize"]
                maximum = max(maximum, size)
                if size >= MIB:
                    calls = [s.split("(")[0] for s in sample["calls"][:12]]
                    large.append(dict(type=sample["TypeName"], bytes=size, stack=calls))
        require(seen == ticks > 0 and lost == 0, f"Incomplete trace {file}")
        traces[file.stem] = dict(events=total, lost=lost, ticks=ticks, largest=maximum, large=large)
    (output / "stacks.json").write_text(json.dumps(traces, indent=2) + "\n")


def validate(folder):
    data = {}
    hashes = {size: reference(size) for size in (1, 64)}
    for row in load_rows(folder):
        client = row["client"]
        shape, mode, direction, test = [client[key] for key in ("Shape", "Mode", "Direction", "Experiment")]
        size = client["Size"] // MIB
        batch = row["batch"]
        name = f"{shape}-{mode}-{direction}-{test}-{size}"
        key = (shape, mode, direction, test, size, batch)
        require(row["case"] == name and key not in data and row["expected"] == hashes[size], name)
        require(row["traced"] == (batch == "stacks"), "Diagnostics mixed with untraced rows")
        for role in ROLES:
            actor = row[role]
            require(actor["role"] == role and all(actor[field] == client[field] for field in
                    ("runtime", "Size", "Shape", "Mode", "Direction", "Experiment", "Encoder")), name)
            require(actor["memory"]["allocated"] > 0 and actor["memory"]["TotalMilliseconds"] > 0, name)
        server = row["server"]
        source, sink = (client, server) if direction == "upload" else (server, client)
        signals = server["signals"]
        require(signals["ServerDone"] == 1 and signals["Finished"] == 1, name)
        if test == "quota":
            require(client["Failure"] and signals["Consumed"] < size * MIB and
                    (server["StatusCode"] == 413 or "QuotaExceeded" in str((client["Failure"], server["Failure"]))), name)
        elif test == "cancel":
            require(client["Failure"] and signals["Cancel"] == signals["Paused"] == 1 and
                    signals["Consumed"] < size * MIB, name)
        else:
            require(not server["Failure"] and not client["Failure"] and server["StatusCode"] == 200 and
                    server["ServiceCalls"] == 1 and sink["Digest"] == hashes[size] and
                    signals["Consumed"] == signals["Produced"] == size * MIB, name)
            if test == "wire":
                wire = row["wire"]
                require(wire["contentHash"] == hashes[size] and wire["contentBytes"] == size * MIB and
                        wire["representation"] == ("inline" if shape == "text" else "xop"), name)
            if test == "prefix":
                require(signals["Acknowledged"] in (1, -1), name)
            if test == "pause":
                require(signals["Paused"] and signals["After"] >= signals["Before"] and
                        all(row[role]["memory"]["pausedLive"] > 0 for role in ROLES), name)
        if shape != "document":
            require(source["signals"]["SourceDisposed"] == 1 and
                    (test == "quota" or sink["signals"]["SinkDisposed"] == 1), name)
        data[key] = row
    expected = set()
    for shape, mode, direction, size in product(SHAPES, MODES, DIRECTIONS, (1, 64)):
        prefix = (shape, mode, direction)
        for test, batch in (("wire", f"wire-{size}"), ("pause", "pause"),
                            ("flow", "flow-1"), ("flow", "flow-2"), ("flow", "flow-3")):
            expected.add(prefix + (test, size, batch))
        if size == 64:
            expected.add(prefix + ("flow", size, "stacks"))
        if shape != "document":
            for test in ("prefix", "quota", "cancel"):
                expected.add(prefix + (test, size, "controls"))
    require(data.keys() == expected, "Incomplete transfer matrix")
    stacks = json.loads((folder / "stacks.json").read_text())
    require(stacks.keys() == {row["case"] + "-" + role for row in data.values() if row["traced"] for role in ROLES},
            "Missing trace")
    require(all(s["ticks"] > 0 and s["lost"] == 0 for s in stacks.values()), "Incomplete trace")
    print(f"{len(data)} transfers, {len(stacks)} traces and {sum(s['ticks'] for s in stacks.values())} ticks")
    return data


def summarize(data, output):
    passed = 0
    with (output / "matrix.csv").open("x", newline="") as stream:
        table = csv.writer(stream, lineterminator="\n")
        table.writerow(["shape", "mode", "direction", "MiB", "entity_bytes", "representation", "first_read",
                        "prefix_ack", "paused_at", "produced_before", "produced_after", "budget"] +
                       [role + "_" + field for role in ROLES for field in
                        ("median_ms", "allocated", "allocated_slope_B_per_B", "pause_live_delta", "live_slope_B_per_B",
                         "max_peak_rss_delta")])
        for shape, mode, direction in product(SHAPES, MODES, DIRECTIONS):
            prefix = (shape, mode, direction)

            def row(test, size, batch):
                return data[prefix + (test, size, batch)]

            def cost(role, field, size):
                return median(row("flow", size, "flow-" + i)[role]["memory"][field] for i in "123")

            def live(role, size):
                memory = row("pause", size, "pause")[role]["memory"]
                return memory["pausedLive"] - memory["baseline"]

            for size in (1, 64):
                wire = row("wire", size, f"wire-{size}")["wire"]
                pause = row("pause", size, "pause")
                signals = pause["server"]["signals"]
                ack = row("prefix", size, "controls")["server"]["signals"] if shape != "document" else {}
                lead = signals["After"] - signals["AtPause"]
                good = ack.get("Acknowledged") == 1 and 0 <= lead <= 16 * MIB and signals["After"] < size * MIB
                values = []
                for role in ROLES:
                    snapshots = [pause[role]["memory"]] + [
                        row("flow", size, "flow-" + i)[role]["memory"] for i in "123"]
                    peak = max(m["peakRss"] - m["startPeakRss"] for m in snapshots)
                    good &= live(role, size) <= 8 * MIB and peak <= 16 * MIB
                    values += [cost(role, "TotalMilliseconds", size), cost(role, "allocated", size),
                               round((cost(role, "allocated", 64) - cost(role, "allocated", 1)) / (63 * MIB), 6),
                               live(role, size), round((live(role, 64) - live(role, 1)) / (63 * MIB), 6), peak]
                budget = ""
                if size == 64 and shape != "document":
                    budget = "pass" if good else "fail"
                    passed += int(good)
                table.writerow([*prefix, size, wire["entityBytes"], wire["representation"],
                                ack.get("First", ""), ack.get("Acknowledged", ""), signals["AtPause"],
                                signals["Before"], signals["After"], budget, *values])
    print(f"{passed} of 12 raw 64 MiB cases met the budget")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("destination", type=Path)
    parser.add_argument("--source", type=Path, help="Directory produced by measure.sh")
    args = parser.parse_args()
    args.destination.mkdir()
    if args.source:
        collect(args.source, args.destination)
        folder = args.destination
    else:
        folder = Path(__file__).resolve().parent / "data"
    summarize(validate(folder), args.destination)


if __name__ == "__main__":
    main()
