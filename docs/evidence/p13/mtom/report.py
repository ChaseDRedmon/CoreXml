"""Condense the matched SOAP observations, captured MIME roots and sampled stacks."""

import argparse
import csv
import hashlib
import itertools
import json
from pathlib import Path
import statistics
import xml.etree.ElementTree as xml

MODES = ("stock", "reflection", "generated")
TRANSACTIONS = ("iti41", "iti43")
SIZES = ("65536", "1048576")
ENCODINGS = ("text", "mtom")


def save(path, data):
    with path.open("x", encoding="utf-8") as output:
        json.dump(data, output, ensure_ascii=False, indent=2)
        output.write("\n")


def capture(wire):
    records = {}
    for meta in sorted(wire.glob("*.json")):
        mode, kind, size, count, transaction, direction = meta.stem.split("-")
        row = json.loads(meta.read_bytes())
        docs = row["documents"]
        carries = (transaction, direction) in {("iti41", "request"), ("iti43", "response")}
        assert len(docs) == (int(count) if carries else 0)
        assert mode in MODES and kind in ENCODINGS and transaction in TRANSACTIONS
        if kind == "mtom":
            root = meta.with_suffix(".xml").read_bytes()
            assert hashlib.sha256(root).hexdigest() == row["rootSha256"]
            assert xml.fromstring(root).tag == "{http://www.w3.org/2003/05/soap-envelope}Envelope"
            parts = {part["Id"]: part for part in row["parts"]}
            assert parts[row["root"]]["sha256"] == row["rootSha256"]
            for doc in docs:
                if int(size) == 64:
                    assert doc["cid"] is None
                else:
                    part = parts[doc["cid"]]
                    assert part["Length"] == doc["Length"] and part["sha256"] == doc["sha256"]
            row["rootXml"] = root.decode("utf-8")
        records[meta.stem] = row
    assert len(records) == 72 and sum("rootXml" in row for row in records.values()) == 48
    return records


def samples(path, size):
    # ObjectSize includes alignment and object overhead. Count events, never expand
    # AllocationAmount64 into a byte or instance estimate for an individual type.
    n = int(size)
    base64_bytes = 8 * ((n + 2) // 3)
    record = {"events": 0, "base64Strings": 0, "mtomCopies": 0, "documentArrays": 0, "stacks": {}}
    with path.open() as events:
        for line in events:
            event = json.loads(line)
            record["events"] += 1
            actual = event["ObjectSize"]
            frames = [frame.split("(", 1)[0] for frame in event["calls"]]
            if event["TypeName"] == "System.String" and base64_bytes <= actual <= base64_bytes + 128:
                label = "base64Strings"
            elif event["TypeName"] == "System.Byte[]" and n <= actual <= n + 128:
                label = "mtomCopies" if "CoreWCF.Xml.MtomBinaryData..ctor" in frames else "documentArrays"
            else:
                continue
            record[label] += 1
            key = label + "/" + "/".join(frames[:2])
            record["stacks"].setdefault(key, {"exampleSize": actual, "count": 0, "frames": frames[:9]})
            record["stacks"][key]["count"] += 1
    assert record["events"] > 0
    return record


def report(root, traces, output):
    with (root / "observations.csv").open(newline="") as source:
        data = list(csv.DictReader(source))
    assert len(data) == 144 and sum(int(r["operations"]) for r in data) == 9216
    runs = sorted(set(r["runtime"] for r in data))
    assert len(runs) == 2
    ticks = {}
    with (output / "medians.csv").open("x", newline="") as dest:
        writer = csv.writer(dest, lineterminator="\n")
        values = ["request_bytes", "response_bytes", "allocated_B_op", "requests_sec"]
        writer.writerow(["runtime", "bytes", "transaction", "mode", "encoding"] + values +
                        ["min_requests_sec", "max_requests_sec", "base64_string_samples", "mtom_copy_samples"])
        for runtime, size, tx, mode, enc in itertools.product(runs, SIZES, TRANSACTIONS, MODES, ENCODINGS):
            group = [r for r in data if (r["runtime"], r["bytes"], r["transaction"], r["mode"], r["encoding"])
                     == (runtime, size, tx, mode, enc)]
            assert sorted(r["trial"] for r in group) == ["1", "2", "3"]
            speeds = [float(r["requests_sec"]) for r in group]
            tfm = "net" + runtime.rsplit(".", 1)[0]
            identifier = "-".join([tfm, size, tx, enc, mode])
            stat = samples(traces / (identifier + ".ndjson"), size)
            ticks[identifier] = stat
            writer.writerow([runtime, size, tx, mode, enc] +
                            [statistics.median(float(r[v]) for r in group) for v in values] +
                            [min(speeds), max(speeds), stat["base64Strings"], stat["mtomCopies"]])
    save(output / "allocation-stacks.json", ticks)
    for runtime in runs:
        tfm = "net" + runtime.rsplit(".", 1)[0]
        save(output / (tfm + ".json"), capture(root / ("wire-" + tfm)))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for field in ("observations", "traces", "output"):
        parser.add_argument(field, type=Path)
    args = parser.parse_args()
    args.output.mkdir()
    report(args.observations, args.traces, args.output)
