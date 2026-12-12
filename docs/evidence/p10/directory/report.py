"""Validate the complete P10 directory measurements and display independent per-column medians."""
import argparse
import csv
import json
from pathlib import Path
from statistics import median
import subprocess
import sys


def show_stacks(folder):
    for mode in ("identity", "frames", "live"):
        with (folder / (mode + ".ndjson")).open() as ticks:
            events = [json.loads(line) for line in ticks]
        store = [e for e in events if any("ZstdXmlDirectoryStore" in c for c in e["calls"])]
        flush = [e for e in store if "ZstdXmlDirectoryStore" in e["TypeName"] and "<FlushAsync>" in e["TypeName"]]
        print(mode, "ticks", len(events), "store on stack", len(store), "store flush boxes", len(flush))
        if flush:
            print(flush[0]["TypeName"], flush[0]["ObjectSize"])
            print("\n".join(c.split("(")[0] for c in flush[0]["calls"][:8]))


def report(root, stage):
    repo = root.parents[3]
    check = repo / "benchmarks/System.Text.Xml.IntegrationBenchmarks/verify_zstd.py"
    table = root.parents[1] / f"p10-{stage}.csv"
    receipts = root / f"{stage}-wire.txt"
    subprocess.run([sys.executable, "-I", "-B", str(check), "--log", str(receipts), "--csv", str(table)],
                   check=True)
    with table.open(newline="") as file:
        rows = list(csv.DictReader(file))
    print(rows[0]["revision"], sum(int(r["requests"]) for r in rows), "measured requests")
    print("entries mode ratio req/s CPU-ms/req logical-MiB/s wire-MiB/s B/req RSS-KiB gen0/1/2-total")
    for size in ("500", "5000", "50000"):
        for mode in ("live", "stream", "frames", "dcz", "trained", "identity"):
            group = [r for r in rows if r["entries"] == size and r["mode"] == mode]
            values = [median(float(r[k]) for r in group) for k in
                      ("ratio", "req_s", "ms_cpu_req", "logical_mib_s", "wire_mib_s", "allocated_B_req", "peak_rss_kib")]
            gc = "/".join(str(sum(int(r[k]) for r in group)) for k in ("gen0", "gen1", "gen2"))
            print(size, mode, *(f"{v:.3f}" for v in values), gc)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--stacks", type=Path, help="Summarize a separate gc-verbose trace directory instead")
    args = parser.parse_args()
    if args.stacks:
        show_stacks(args.stacks)
    else:
        for name in ("initial", "large-hints", "directory", "length"):
            report(Path(__file__).resolve().parent, name)
