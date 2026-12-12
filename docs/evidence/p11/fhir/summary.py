"""Check FHIR HTTP/2 trial counts, wire receipts, timing and allocation evidence."""
import csv
from hashlib import sha256
from itertools import product
import json
from pathlib import Path
import re
from statistics import median

DATA = Path(__file__).resolve().parent / "data"
PHASES = {
    "initial": "a",
    "primitives": "b",
    "tokens": "cdefg",
    "adapter": "ijklm",
    "steady": "nop",
}
SHAPES = ("50", "500")
OPERATIONS = ("xml-to-json", "json-to-xml")
MODES = ("inline", "poco")


def check(ok, context):
    if not ok:
        raise ValueError(context)


def load(folder, key, long_run):
    with (folder / (key + ".csv")).open() as source:
        rows = list(csv.DictReader(source))
    log = (folder / (key + ".log")).read_text()
    receipts = re.findall(r"Verified (\w+)/(\d+)/([a-z-]+) \((\d+) -> (\d+)\)", log)
    trials = re.findall(r"Trial (\d+) (\w+)/(\d+)/([a-z-]+) ([0-9.]+) req/s (\d+) B/req", log)
    check(len(rows) == len(trials) == 24 and len(receipts) == len(set(receipts)) == 8, key)
    expected = set(product(("1", "2", "3"), MODES, SHAPES, OPERATIONS))
    data = {}
    for r, captured in zip(rows, trials, strict=True):
        k = r["trial"], r["mode"], r["workload"].removeprefix("bundle-"), r["operation"]
        check(k in expected and k not in data and k == captured[:4], k)
        data[k] = r
        check((*k[1:], r["request_bytes"], r["response_bytes"]) in receipts, k)
        check(r["runtime"] == ".NET 10.0.8" and re.fullmatch(r"[a-f0-9]{40}", r["commit"]), k)
        count = (3000 if long_run else 200) if k[2] == "50" else (512 if long_run else 60)
        check(int(r["requests"]) == count, k)
        speed = float(r["requests_per_second"])
        check(speed > 0 and abs(speed - float(captured[4])) < 0.06, k)
        # Elapsed seconds and throughput were rounded separately (4 and 2 decimal places).
        elapsed = float(r["elapsed_s"])
        check(count / (speed + 0.005) <= elapsed + 0.00005 and count / (speed - 0.005) >= elapsed - 0.00005, k)
        check(int(r["managed_b_per_req"]) > 0 and r["managed_b_per_req"] == captured[5], k)
        check(0 < float(r["p50_ms"]) <= float(r["p95_ms"]) <= float(r["p99_ms"]), k)
        check(all(0 <= float(r[f"gen{g}_per_1k"]) < 10000 for g in range(3)), k)
    check(data.keys() == expected, key)
    return rows


def measure():
    samples = 0
    receipts = {}
    for phase, keys in PHASES.items():
        rows = [row for key in keys for row in load(DATA, key, phase == "steady")]
        revision, = {r["commit"] for r in rows}
        samples += sum(int(r["requests"]) for r in rows)
        print(phase, revision, len(rows), "trials")
        print("entries direction mode B/req req/s p95-ms gen0/1/2-per-1000 req/s-by-trial B/req-range")
        for size, direction, mode in product(SHAPES, OPERATIONS, MODES):
            key = f"bundle-{size}", direction, mode
            group = [r for r in rows if (r["workload"], r["operation"], r["mode"]) == key]
            for r in group:
                pair = (r["request_bytes"], r["response_bytes"])
                check(receipts.setdefault(key, pair) == pair, key)
            values = [median(float(r[k]) for r in group) for k in
                      ("managed_b_per_req", "requests_per_second", "p95_ms", "gen0_per_1k", "gen1_per_1k", "gen2_per_1k")]
            speeds = [median(float(r["requests_per_second"]) for r in group if int(r["trial"]) == i) for i in (1, 2, 3)]
            sizes = [int(r["managed_b_per_req"]) for r in group]
            print(size, direction, mode, *values, speeds, min(sizes), max(sizes))
    print(samples, "measured responses")


def profile():
    for phase in "efhi":
        for mode, summary in json.loads((DATA / f"profile-{phase}.json").read_text()).items():
            check(summary["lost"] == 0 and summary["samples"] == sum(r["hits"] for r in summary["counts"]), phase)
            strings = sum(r["hits"] for r in summary["counts"] if r["type"] == "System.String" and
                          r["method"] == "System.Text.Xml.Utf8XmlWriter.AttributeUtf8")
            print(phase, mode, strings, "sampled attribute strings out of", summary["samples"], "ticks")
    observed = [line.split() for line in (DATA / "stream-options.txt").read_text().splitlines()]
    check(len(observed) == 30, "option count")
    for size, segment in product(SHAPES, (4096, 8192, 16384, 32768, 65536)):
        group = [r for r in observed if r[1] == size and int(r[2]) == segment]
        check(sorted(r[0] for r in group) == ["1", "2", "3"] and all(r[5] == r[6] for r in group), segment)
        print(size, segment, median(int(r[9]) for r in group), "B/op", median(float(r[7]) for r in group), "ms")


if __name__ == "__main__":
    for line in (DATA / "sha256.txt").read_text().splitlines():
        digest, path = line.split("  ")
        check(sha256((DATA / path).read_bytes()).hexdigest() == digest, path)
    measure()
    profile()
