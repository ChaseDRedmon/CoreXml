"""Verify and reconstruct the loopback metadata, optionally summarizing fresh timing runs."""
import argparse
import csv
from hashlib import sha256
from itertools import product
import json
from pathlib import Path
from statistics import median
from urllib.parse import urlsplit

HERE = Path(__file__).resolve().parent
PROOF = HERE.parent.parent / "docs/evidence/p14/mhd"
MODES = ("reflection", "generated")


def check(condition):
    if not condition:
        raise ValueError("Inconsistent MHD evidence")


def replay(out):
    out.mkdir()
    for line in (PROOF / "sha256.txt").read_text().splitlines():
        digest, name = line.split("  ")
        check(sha256((PROOF / name).read_bytes()).hexdigest() == digest)
    pins = json.loads((PROOF / "inputs.json").read_bytes())
    docs = {doc["Identifier"]: doc for doc in json.loads((HERE / "manifest.json").read_bytes())}
    for index, (config, runtime) in enumerate(product(("Release", "Debug"), ("net10.0", "net11.0"))):
        name = f"{config}-{runtime}"
        folder = out / name
        folder.mkdir()
        cases = (PROOF / f"{name}.ndjson").read_bytes()
        (folder / "results.ndjson").write_bytes(cases)
        expected = {f"{m}-{s}-{d}-{c}.xml" for m, s, d, c in product(
            MODES, ("literal", "emitted"), ("ccd", "pdf"), ("length", "chunked", "cancel"))}
        expected.update(f"{m}-emitted-ccd-{c}.xml" for m, c in product(
            MODES, ("empty", "unknown", "gone", "unacceptable")))
        for row in map(json.loads, cases.splitlines()):
            doc, scenario, file = docs[row["Identifier"]], row["scenario"], row["file"]
            check(file == f"{row['mode']}-{row['source']}-{doc['Id']}-{scenario}.xml")
            expected.remove(file)
            uri = urlsplit(row["search"])
            check(uri.scheme == "http" and uri.hostname == "127.0.0.1" and uri.port)
            origin = f"http://127.0.0.1:{uri.port}"
            check(row["search"] == origin + "/fhir/DocumentReference?patient=Patient/example&status=current")
            check(row["status"] == 200 and row["accept"] == "application/fhir+xml" and
                  row["contentType"] == "application/fhir+xml; charset=utf-8")
            template = HERE / "metadata.xml" if row["source"] == "literal" else (
                PROOF / ("empty.xml" if scenario == "empty" else "length.xml"))
            data = template.read_bytes().replace(b"https://mhd.example.invalid", origin.encode())
            check(len(data) == row["bytes"] and sha256(data).hexdigest() == pins[f"{index}-{file}"])
            (folder / file).write_bytes(data)
            r = row["retrieval"]
            if scenario == "empty":
                check(row["Retrievals"] == 0 and r is None)
                continue
            check(row["Retrievals"] == 1 and r["status"] ==
                  {"unknown": 404, "gone": 410, "unacceptable": 406}.get(scenario, 200))
            check(r["address"] == origin + ("/unknown" if scenario == "unknown" else doc["Path"]))
            check(r["accept"] == ("image/jpeg" if scenario == "unacceptable" else doc["MediaType"]))
            if r["status"] != 200:
                check(r["received"] == 0 and "digest" not in r)
                continue
            check(r["type"] == doc["MediaType"] and r["chunked"] == (scenario != "length"))
            check(r["declared"] == (doc["Size"] if scenario == "length" else None))
            if scenario == "cancel":
                check(r["canceled"] and r["received"] == 41 and "digest" not in r)
            else:
                check(r["received"] == doc["Size"] and r["digest"] == doc["Sha256"] and r["reads"] > 1)
        check(not expected)


def summarize(timings):
    for target in ("net10.0", "net11.0"):
        with (timings / (target + ".csv")).open() as file:
            rows = list(csv.DictReader(file))
        check(len(rows) == 12)
        for mode, document in product(MODES, ("ccd", "pdf")):
            group = [r for r in rows if r["mode"] == mode and r["document"] == document]
            check(sorted(r["trial"] for r in group) == ["1", "2", "3"])
            check(all(r["warmups"] == "512" and r["operations"] == "4096" for r in group))
            b = median(int(r["allocated_bytes"]) / 4096 for r in group)
            rate = median(4096000 / float(r["elapsed_ms"]) for r in group)
            print(target, mode, document, round(b), "B/op", round(rate), "op/s",
                  "/".join(str(sum(int(r[g]) for r in group)) for g in ("gen0", "gen1", "gen2")))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, help="New directory for replayed exchanges")
    parser.add_argument("--timings", type=Path, help="Summarize local net10.0.csv and net11.0.csv files")
    args = parser.parse_args()
    replay(args.output)
    if args.timings is not None:
        summarize(args.timings)
