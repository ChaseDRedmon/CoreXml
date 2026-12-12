"""Reconcile extended warmup trials against both Directory wire shapes."""
import csv
from hashlib import sha256
from itertools import product
from pathlib import Path
from statistics import median
import runpy
import sys

HERE = Path(__file__).resolve().parent
common = runpy.run_path(str(HERE.parent / "summary.py"))
check = common["check"]
sizes = {
    # XML, JSON and compact XML, respectively.
    "old": {"50": (86353, 68519, 84772), "500": (861846, 684037, 846090)},
    "updated": {"50": (134380, 107609, 132443), "500": (1342205, 1075089, 1322898)},
}
metrics = ["requests_per_second", "managed_b_per_req", "p50_ms", "p95_ms", "p99_ms",
           "first_read_p50_ms", "gen0_per_1k", "gen1_per_1k", "gen2_per_1k"]


def report():
    for line in (HERE / "inputs.sha256").read_text().splitlines():
        digest, file = line.split("  ")
        check(sha256((HERE / file).read_bytes()).hexdigest() == digest, file)
    writer = csv.writer(sys.stdout, lineterminator="\n")
    writer.writerow(["fixture", "entries", "direction", "mode", "request_bytes", "response_bytes",
                     "requests", *metrics])
    for fixture in sizes:
        folder = HERE / fixture
        revision, tree = (folder / "identity").read_text().splitlines()
        rows = [r for i in ("1", "2", "3") for r in common["load"](folder, i, long_run=True)]
        check(len(tree) == 40 and {r["commit"] for r in rows} == {revision}, fixture)
        check(sum(int(r["requests"]) for r in rows) == 126432, fixture)
        for n, direction, mode in product(common["SHAPES"], common["OPERATIONS"], common["MODES"]):
            group = [r for r in rows if r["workload"] == "bundle-" + n and r["operation"] == direction
                     and r["mode"] == mode]
            xml, json, compact = sizes[fixture][n]
            expected = (xml, json) if direction == "xml-to-json" else (json, compact if mode == "inline" else xml)
            check(len(group) == 9 and all((int(r["request_bytes"]), int(r["response_bytes"])) == expected
                                         for r in group), (fixture, n, direction, mode))
            writer.writerow([fixture, n, direction, mode, *expected, sum(int(r["requests"]) for r in group),
                             *(median(float(r[k]) for r in group) for k in metrics)])


if __name__ == "__main__":
    report()
