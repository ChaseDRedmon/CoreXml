"""Check paired wire, flow, pause and allocation evidence for typed MTOM documents."""
import argparse
import csv
import hashlib
import itertools
import json
from pathlib import Path
import re
from statistics import median

MIB = 1 << 20
MODES = ("stock", "reflection", "generated")
PHASES = ("before", "after")
ROLES = ("client", "server")
BATCHES = ("wire", "flow-1", "flow-2", "flow-3", "pause", "stacks")


def require(ok, context):
    if not ok:
        raise ValueError(context)


def reference(size):
    block = bytes(((i * 31) ^ (i >> 9)) & 255 for i in range(1 << 17))
    h = hashlib.sha256()
    for _ in range(size * 8):
        h.update(block)
    return h.hexdigest()


def collect(source, dst):
    dst.mkdir()
    traces = {}
    builds = {}
    with (dst / "samples.ndjson").open("x") as retained:
        for phase in PHASES:
            src = source / phase
            builds[phase] = dict(revision=(src / "revision").read_text().splitlines(),
                                 assemblies=(src / "assemblies.sha256").read_text().splitlines())
            for batch in BATCHES:
                folder = src / batch
                for row in map(json.loads, (folder / "samples.ndjson").read_text().splitlines()):
                    for role in ROLES:
                        raw = folder / row["case"] / (role + ".txt")
                        sample, = [json.loads(line) for line in raw.read_text().splitlines() if line.startswith('{"role"')]
                        require(sample == row[role], raw)
                    print(json.dumps(dict(phase=phase, batch=batch, **row), separators=(",", ":")), file=retained)
            for file in sorted((src / "trace-data").glob("*.ndjson")):
                counts = file.with_suffix(".counts").read_text()
                events, lost, ticks = map(int, re.fullmatch(r"Total (\d+) lost (\d+)\s+Allocation ticks (\d+)\s*", counts).groups())
                grouped = {}
                seen = 0
                with file.open() as records:
                    for sample in map(json.loads, records):
                        seen += 1
                        size = sample["ObjectSize"]
                        if size < MIB:
                            continue
                        calls = tuple(s.split("(")[0] for s in sample["calls"][:14])
                        key = (sample["TypeName"], size, calls)
                        grouped[key] = grouped.get(key, 0) + 1
                require(seen == ticks > 0 and lost == 0, file)
                traces[phase + "-" + file.stem] = dict(events=events, lost=lost, ticks=ticks, large=[
                    dict(type=t, bytes=n, count=count, stack=calls) for (t, n, calls), count in grouped.items()])
    for name, value in (("stacks", traces), ("builds", builds)):
        (dst / (name + ".json")).write_text(json.dumps(value, indent=2) + "\n")


def check(folder):
    hashes = {size: reference(size) for size in (1, 64)}
    rows = {}
    for row in map(json.loads, (folder / "samples.ndjson").read_text().splitlines()):
        phase, batch = row["phase"], row["batch"]
        server, client = row["server"], row["client"]
        mode, direction = server["Mode"], server["Direction"]
        size = server["Size"] // MIB
        test = "flow" if batch == "stacks" else batch.split("-")[0]
        key = (phase, mode, direction, size, batch)
        require(key not in rows and row["case"] == f"document-{mode}-{direction}-{test}-{size}", key)
        require(row["expected"] == hashes[size] and row["traced"] == (batch == "stacks"), key)
        for role in ROLES:
            a = row[role]
            require(a["role"] == role and a["runtime"] == "11.0.1" and a["Shape"] == "document" and
                    a["Mode"] == mode and a["Direction"] == direction and a["Size"] == size * MIB and
                    a["Experiment"] == test and a["Encoder"] == "Mtom" and not a["Failure"], key)
            memory = a["memory"]
            require(memory["allocated"] > 0 and memory["TotalMilliseconds"] > 0 and
                    memory["peakRss"] > 0 and memory["startPeakRss"] > 0 and memory["collections"] >= 0, key)
        signal = server["signals"]
        formatter = ("CoreWCF.Dispatcher.XmlSerializerOperationFormatter" if mode == "stock" else
                     "System.Text.Xml.CoreWCF.StxOperationFormatter")
        require(server["ServiceCalls"] == 1 and server["StatusCode"] == 200 and
                server["TransferMode"] == "Buffered" and server["Formatter"] == formatter and
                signal["Warmed"] == signal["Finished"] == signal["ServerDone"] == 1 and
                signal["Produced"] == signal["Consumed"] == size * MIB, key)
        require((server if direction == "upload" else client)["Digest"] == hashes[size], key)
        if test == "wire":
            wire = row["wire"]
            require(wire["contentHash"] == hashes[size] and wire["contentBytes"] == size * MIB and
                    wire["representation"] == "xop" and wire["media"].startswith("multipart/related"), key)
        if test == "pause":
            require(signal["Paused"] == 1 and all(row[r]["memory"]["pausedLive"] > 0 for r in ROLES), key)
        rows[key] = row
    require(rows.keys() == set(itertools.product(PHASES, MODES, ("upload", "download"), (1, 64), BATCHES)),
            "Missing paired cells")
    stacks = json.loads((folder / "stacks.json").read_text())
    expected = {r["phase"] + "-" + r["case"] + "-" + role for r in rows.values() if r["traced"] for role in ROLES}
    require(stacks.keys() == expected and all(s["lost"] == 0 and s["ticks"] > 0 for s in stacks.values()), "Traces")
    for key, sample in stacks.items():
        for event in sample["large"]:
            if key.startswith("after-") and any("Base64Accumulator.ReadNextSegment" in c for c in event["stack"]):
                require(event["bytes"] < MIB + 64, key)
    return rows


def summary(folder):
    rows = check(folder)
    for size, mode, direction in itertools.product((1, 64), MODES, ("upload", "download")):
        for phase in PHASES:
            key = (phase, mode, direction, size)
            for role in ("server", "client"):
                flow = [rows[key + (f"flow-{i}",)][role]["memory"] for i in (1, 2, 3)]
                pause = rows[key + ("pause",)][role]["memory"]
                yield [phase, mode, size, direction, role, median(s["allocated"] for s in flow),
                       round(median(s["TotalMilliseconds"] for s in flow), 3), sum(s["collections"] for s in flow),
                       median(s["sampled"] - s["baseline"] for s in flow), pause["pausedLive"] - pause["baseline"],
                       median(s["peakRss"] for s in flow), median(s["peakRss"] - s["startPeakRss"] for s in flow)]


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", type=Path)
    parser.add_argument("--output", type=Path, default=Path(__file__).resolve().parent / "data")
    args = parser.parse_args()
    if args.source:
        collect(args.source, args.output)
    table = [["phase", "mode", "MiB", "direction", "role", "allocated", "milliseconds", "gen2_total",
              "sampled_delta", "paused_live_delta", "peak_rss", "peak_delta"], *summary(args.output)]
    matrix = args.output / "matrix.csv"
    if args.source:
        with matrix.open("x") as output:
            csv.writer(output, lineterminator="\n").writerows(table)
    with matrix.open() as stream:
        require(list(csv.reader(stream)) == [list(map(str, r)) for r in table], "Summary mismatch")
    for row in table:
        if row[3:5] == ["upload", "server"] or row is table[0]:
            print(*row)
