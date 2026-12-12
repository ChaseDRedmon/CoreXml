"""Validate the FHIR subset and print per-field medians, retaining each workload size."""
import csv
import itertools
from math import isfinite
from pathlib import Path
from statistics import median
import sys

ROOT = Path(__file__).resolve().parent
REQUESTS = {("GET", 50): 200, ("GET", 500): 60, ("GET", 5000): 10,
            ("POST", 50): 150, ("POST", 500): 40, ("POST", 5000): 6, ("GET+DESER", 50): 100}
MODES = ("native", "stx-reflection", "stx-sourcegen")
RUNTIMES = {10: ".NET 10.0.8", 11: ".NET 11.0.1"}
METRICS = ("requests_per_second", "managed_b_per_req", "p50_ms", "p95_ms", "p99_ms", "ttfb_p50_ms",
           "mib_per_second", "gen0_per_1k", "gen1_per_1k", "gen2_per_1k")
SIZES = {"f11b2b4": {50: 86353, 500: 861846, 5000: 8631154},
         "8856577": {50: 134380, 500: 1342205, 5000: 13442515}}


def require(condition, value):
    if not condition:
        raise ValueError(value)


def read(commit, version, trial):
    path = ROOT / "timings" / f"{commit}-{version}-{trial}.csv"
    result = {}
    with path.open(newline="") as source:
        for row in csv.DictReader(source):
            require(row["commit"] == commit and row["runtime"] == RUNTIMES[version], path)
            require(row["os"] == "CachyOS" and row["concurrency"] == "1", row)
            op, mode = row["operation"], row["mode"]
            client = op == "GET+DESER"
            size = int(row["workload"].split("-")[-1])
            key = op, size, mode
            require(row["workload"] == ("sync-50" if client else f"bundle-{size}"), key)
            require(row["suite"] == ("fhir-httpclient" if client else "fhir-aspnetcore"), key)
            require(key not in result and mode in MODES and int(row["requests"]) == REQUESTS[op, size], key)
            length = SIZES[commit][size]
            require(int(row["request_bytes"]) == (length if op == "POST" else 0), key)
            require(row["response_bytes"] == ("" if client else str(length + (99 if mode == "native" else 0))), key)
            for metric in METRICS:
                if client and metric in ("mib_per_second", "ttfb_p50_ms"):
                    require(row[metric] == "", key)
                else:
                    value = float(row[metric])
                    require(isfinite(value) and value >= 0 and (value > 0 or metric.startswith("gen")), key)
            require(float(row["p50_ms"]) <= float(row["p95_ms"]) <= float(row["p99_ms"]), key)
            result[key] = row
    require(len(result) == len(REQUESTS) * len(MODES), path)
    return result


def report():
    writer = csv.writer(sys.stdout, lineterminator="\n")
    writer.writerow(["commit", "runtime", "operation", "entries", "mode", "request_bytes", "response_bytes",
                     "requests", *METRICS])
    for commit, version in itertools.product(SIZES, RUNTIMES):
        trials = [read(commit, version, i) for i in (1, 2, 3)]
        for (op, size), mode in itertools.product(REQUESTS, MODES):
            rows = [t[op, size, mode] for t in trials]
            row = rows[0]
            values = [median(float(r[k]) for r in rows) if row[k] else "" for k in METRICS]
            writer.writerow([commit, RUNTIMES[version], op, size, mode, row["request_bytes"], row["response_bytes"],
                             sum(int(r["requests"]) for r in rows), *values])


if __name__ == "__main__":
    report()
