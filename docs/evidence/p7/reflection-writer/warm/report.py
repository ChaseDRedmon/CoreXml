"""Check run order and output identity before extracting early and sustained intervals."""
import csv
import hashlib
import json
from math import isclose
from pathlib import Path
from statistics import median
import sys


def manifest(path):
    data = [line.split(maxsplit=1) for line in path.read_text().splitlines()]
    m = {file.removeprefix("./"): h for h, file in data}
    assert len(data) == len(m) and all(len(h) == 64 and int(h, 16) for h in m.values())
    return m


def export(output, rows):
    with output.open("x", newline="") as fp:
        w = csv.DictWriter(fp, fieldnames=list(rows[0]), lineterminator="\n")
        w.writeheader()
        w.writerows(rows)


root = Path(sys.argv[1])
output = Path(sys.argv[2])
output.mkdir()
order = (root / "order").read_text().splitlines()
expected = [f"{n}-{i}-{stage}" for n in (10, 11) for i in range(1, 7)
            for stage in (("binding", "after") if i % 2 else ("after", "binding"))]
assert order == expected
hashes = manifest(root / "samples.sha256")
assert set(hashes) == {"order", "build.sha256", *(key + ".json" for key in expected)}
for name, h in hashes.items():
    assert hashlib.sha256((root / name).read_bytes()).hexdigest() == h
build = manifest(root / "build.sha256")
assert set(build) == {f"{stage}-{n}{ext}" for n in (10, 11) for stage in ("binding", "after")
                      for ext in (".sha256", "/Host.dll")}
for n in (10, 11):
    assert build[f"binding-{n}/Host.dll"] == build[f"after-{n}/Host.dll"]
    pair = []
    for stage in ("binding", "after"):
        key = f"{stage}-{n}.sha256"
        assert hashlib.sha256((root / key).read_bytes()).hexdigest() == build[key]
        pair.append(manifest(root / key))
    assert pair[0].keys() == pair[1].keys()
    assert {k for k in pair[0] if pair[0][k] != pair[1][k]} == {"System.Text.Xml.dll"}

identity = set()
samples = []
trials = []
for key in order:
    n, trial, stage = key.split("-")
    doc = json.loads((root / (key + ".json")).read_text())
    runtime = "11.0.1" if n == "11" else "10.0.8"
    assert doc["runtime"] == runtime and doc["ProcessorCount"] > 0
    identity.add((doc["ProcessorCount"], doc["wire"]))
    assert len(doc["wire"]) == 64 and int(doc["wire"], 16)
    files = manifest(root / f"{stage}-{n}.sha256")
    assert set(doc["assemblies"]) == {f"System.Text.Xml{suffix}.dll" for suffix in
                                     ("", ".AspNetCore", ".IntegrationBenchmarks", ".Healthcare.Contracts")}
    for dll, h in doc["assemblies"].items():
        assert files[dll] == h.lower()
    assert len(doc["intervals"]) == 6
    labels = dict(runtime=runtime, trial=trial, stage=stage)
    for i, item in enumerate(doc["intervals"]):
        r = item["row"]
        assert item["warm"] == (3 if i == 0 else 128 if i == 1 else 0)
        assert (r["Suite"], r["Workload"], r["Operation"], r["Mode"], r["Concurrency"]) == (
            "fhir-aspnetcore", "bundle-5000", "GET", "stx-sourcegen", 1)
        assert r["Requests"] == (10 if i == 0 else 40)
        assert r["ResponseBytes"] == 13_442_515 and r["PayloadBytes"] == 0
        assert isclose(r["Requests"] / r["ElapsedSeconds"], r["RequestsPerSecond"])
        assert isclose(r["MiBPerSecond"] * 1048576, 13_442_515 * r["RequestsPerSecond"])
        assert r["AllocatedBytesPerReq"] > 0 and 0 < r["P50Ms"] <= r["P95Ms"] <= r["P99Ms"]
        samples.append(dict(**labels, interval=i, warmup=item["warm"], requests=r["Requests"],
                            B_req=r["AllocatedBytesPerReq"], req_s=r["RequestsPerSecond"],
                            p50_ms=r["P50Ms"], p95_ms=r["P95Ms"], p99_ms=r["P99Ms"],
                            gen0_per_1k=r["Gen0Per1k"], gen1_per_1k=r["Gen1Per1k"], gen2_per_1k=r["Gen2Per1k"]))
    early, *late = samples[-6:]
    trials.append(dict(**labels, early_B_req=early["B_req"], early_req_s=early["req_s"],
                       warm_B_req=median(x["B_req"] for x in late), warm_req_s=median(x["req_s"] for x in late),
                       warm_min_req_s=min(x["req_s"] for x in late), warm_max_req_s=max(x["req_s"] for x in late)))
assert len(identity) == 1
export(output / "intervals.csv", samples)
export(output / "trials.csv", trials)
for runtime in ("10.0.8", "11.0.1"):
    for stage in ("binding", "after"):
        rows = [x for x in trials if (x["runtime"], x["stage"]) == (runtime, stage)]
        print(runtime, stage, *(round(median(x[k] for x in rows), 2) for k in list(rows[0])[3:7]))
