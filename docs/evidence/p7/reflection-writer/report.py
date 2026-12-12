"""Reconstruct the #648 three-way comparison, including every trial and trace control."""
import csv
import hashlib
import itertools
import json
import math
from collections import defaultdict
from pathlib import Path
from statistics import median
import sys


STAGES = ("before", "binding", "after")
MODES = ("native", "stx-reflection", "stx-sourcegen")
CASES = ("optional", "required", "directory-50", "directory-500")
WRITERS = ("stream", "bytes", "async", "pipe")
PROFILES = ("general", "default")
SIZES = {"bundle-50": 134380, "bundle-500": 1342205, "bundle-5000": 13442515}
ORDER = (STAGES, STAGES[::-1], ("binding", "after", "before"), ("before", "after", "binding"),
         ("after", "before", "binding"), ("binding", "before", "after"))


def rows(path):
    with path.open(newline="") as f:
        return list(csv.DictReader(f))


def emit(path, values):
    with path.open("x", newline="") as f:
        writer = csv.DictWriter(f, fieldnames=values[0].keys(), lineterminator="\n")
        writer.writeheader()
        writer.writerows(values)


def manifest(path):
    parts = [line.split(maxsplit=1) for line in path.read_text().splitlines()]
    assert all(len(h) == 64 and int(h, 16) for h, _ in parts)
    hashes = {name.removeprefix("./"): h for h, name in parts}
    assert len(hashes) == len(parts)
    return hashes


def identities(bins, n):
    core = "System.Text.Xml.dll"
    stamps = []
    for group in (f"net{n}.0", f"probe-net{n}.0"):
        sets = [manifest(bins / stage / (group + ".sha256")) for stage in STAGES]
        assert all("System.Text.Xml.Healthcare.Contracts.dll" in d for d in sets)
        assert {k for k in sets[0] if len({d[k] for d in sets}) > 1} == {core}
        assert all(d.keys() == sets[0].keys() for d in sets)
        hashes = [(d[core], d["System.Text.Xml.Healthcare.Contracts.dll"]) for d in sets]
        assert len({h[0] for h in hashes}) == 3
        stamps.append(hashes)
    assert stamps[0] == stamps[1]


def summarize(records, identifier, metrics, expected):
    results = []
    for key, group in sorted(records.items()):
        entry = dict(zip(identifier, key, strict=True))
        for phase in STAGES:
            values = group[phase]
            assert len(values) == expected
            for metric in metrics:
                nums = [float(v[metric]) for v in values]
                assert all(math.isfinite(x) and x >= 0 for x in nums)
                entry[phase + "_" + metric] = round(median(nums), 4)
                if metric in ("managed_b_per_req", "requests_per_second", "b_op", "us_op"):
                    entry[phase + "_min_" + metric] = min(nums)
                    entry[phase + "_max_" + metric] = max(nums)
        for start, end in (("before", "binding"), ("binding", "after"), ("before", "after")):
            for metric in metrics[:2]:
                a, b = entry[start + "_" + metric], entry[end + "_" + metric]
                entry[start + "_" + end + "_" + metric + "_pct"] = round(100 * (b / a - 1), 3) if a else ""
        results.append(entry)
    return results


def compare(bins, raw, out):
    out.mkdir()
    revisions = {stage: (bins / (stage + ".sha")).read_text().strip() for stage in STAGES}
    assert len(set(revisions.values())) == 3 and all(len(x) == 40 for x in revisions.values())
    assert set(ORDER) == set(itertools.permutations(STAGES))
    tagged = [line.split()[-1] for line in (raw / "status").read_text().splitlines() if " PASS " in line]
    inputs = manifest(raw / "timed.sha256")
    assert len(inputs) == 48
    for file, digest in inputs.items():
        assert hashlib.sha256((raw / file).read_bytes()).hexdigest() == digest
    direct, http = (defaultdict(lambda: defaultdict(list)) for _ in range(2))
    ticks = []
    xml = {}
    operations = {}
    server_calls = direct_ops = 0
    expected_order = []
    for n in (10, 11):
        identities(bins, n)
        expected_order.extend(f"verify-{n}-{s}" for s in STAGES)
        for direction in ("forward", "reverse"):
            phases = STAGES if direction == "forward" else STAGES[::-1]
            for stage in phases:
                tag = f"direct-{n}-{direction}-{stage}"
                expected_order.append(tag)
                assert tag + ".csv" in inputs
                data = rows(raw / (tag + ".csv"))
                assert len(data) == 32 and {(r["case"], r["writer"], r["plan"]) for r in data} == set(
                    itertools.product(CASES, WRITERS, PROFILES))
                for r in data:
                    assert r["revision"] == revisions[stage] and r["order"] == direction
                    assert r["runtime"].startswith(str(n) + ".")
                    scale = r["case"]
                    key = tuple(r[k] for k in ("runtime", "case", "writer", "plan", "wire", "sha256", "requests"))
                    shared = "same-xml" if scale in ("optional", "required") else scale
                    assert (r["wire"], r["sha256"]) == xml.setdefault(shared, (r["wire"], r["sha256"]))
                    assert len(r["sha256"]) == 64 and int(r["sha256"], 16) and int(r["wire"]) > 0
                    assert int(r["requests"]) == {"directory-50": 64, "directory-500": 12}.get(scale, 192)
                    direct[key][stage].append(r)
                    direct_ops += int(r["requests"])
    for n in (10, 11):
        for trial, phases in enumerate(ORDER, 1):
            for phase in phases:
                tag = f"kestrel-{n}-{trial}-{phase}"
                expected_order.append(tag)
                assert tag + ".csv" in inputs
                data = rows(raw / (tag + ".csv"))
                assert len(data) == 21
                seen = set()
                for r in data:
                    assert r["commit"] == revisions[phase][:7] and r["runtime"].startswith(".NET " + str(n) + ".")
                    assert r["concurrency"] == "1" and r["mode"] in MODES
                    kind, op = r["workload"], r["operation"]
                    if r["suite"] == "fhir-aspnetcore":
                        assert op in ("GET", "POST") and kind in SIZES
                        assert int(r["request_bytes"]) == (SIZES[kind] if op == "POST" else 0)
                        assert int(r["response_bytes"]) == SIZES[kind] + (99 if r["mode"] == "native" else 0)
                    else:
                        assert (r["suite"], kind, op) == ("fhir-httpclient", "sync-50", "GET+DESER")
                        assert r["request_bytes"] == "0" and not r["response_bytes"]
                    assert int(r["requests"]) > 0 and float(r["requests_per_second"]) > 0
                    assert float(r["managed_b_per_req"]) > 0 and float(r["p99_ms"]) >= float(r["p50_ms"])
                    assert (kind, op, r["mode"]) not in seen
                    seen.add((kind, op, r["mode"]))
                    key = tuple(r[k] for k in ("runtime", "suite", "workload", "operation", "mode", "request_bytes", "response_bytes"))
                    assert r["requests"] == operations.setdefault(key, r["requests"])
                    http[key][phase].append(r)
                    server_calls += int(r["requests"])
    assert tagged[:len(expected_order)] == expected_order
    assert len(direct) == 64 and len(http) == 42
    emit(out / "direct.csv", summarize(direct,
         ("runtime", "case", "writer", "plan", "wire", "sha256", "requests"),
         ("b_op", "us_op", "gen0", "gen1", "gen2"), 2))
    emit(out / "kestrel.csv", summarize(http,
         ("runtime", "suite", "workload", "operation", "mode", "request_bytes", "response_bytes"),
         ("managed_b_per_req", "requests_per_second", "p50_ms", "p95_ms", "p99_ms",
          "gen0_per_1k", "gen1_per_1k", "gen2_per_1k"), 6))
    trace_hashes = manifest(raw / "traces.sha256")
    for n, stage in itertools.product((10, 11), STAGES):
        for group, prefix in (("control", "control-"), ("kestrel", "")):
            key = f"{prefix}trace-{n}-{stage}"
            path = raw / (key + ".json")
            assert hashlib.sha256(path.read_bytes()).hexdigest() == trace_hashes[path.name]
            d = json.loads(path.read_text())
            assert d["EventsLost"] == 0 and d["all"] > 0
            assert d["writing"] == sum(v["Count"] for v in d["ticks"])
            for category, starts in (("closures", "<>c__DisplayClass"), ("enumerators", "Enumerator[")):
                assert d[category] == sum(v["Count"] for v in d["ticks"] if v["Type"].startswith(starts))
            if group == "control" or stage == "before":
                assert d["writing"] > 0, (n, stage, group)
            if stage == "before":
                assert d["closures"] > 0
            ticks.append(dict(runtime=n, stage=stage, group=group, trace=trace_hashes[key + ".nettrace"],
                              **{k: v for k, v in d.items() if k != "ticks"}))
    emit(out / "samples.csv", ticks)
    print(f"{direct_ops:,} writer operations and {server_calls:,} Kestrel/client operations across 48 timed runs")
    print(f"{len(direct)} direct comparisons, {len(http)} pipeline comparisons and {len(ticks)} separate traces")


if __name__ == "__main__":
    compare(*map(Path, sys.argv[1:]))
