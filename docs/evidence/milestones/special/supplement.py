"""Capture and verify focused results. Keep every driver's allocation scope separate."""
import argparse
import csv
from datetime import datetime
from hashlib import sha256
import io
import json
from pathlib import Path
import re
import runpy
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent
DEST = HERE / "results"
# The prefix columns uniquely identify a case in the corresponding original driver.
KEYS = {
    "frames": (24, 4, "p10/FrameCost/results"),
    "pipes": (60, 6, "p10/pipes/pairs"),
    "stream": (36, 4, "p13/streaming/data/matrix"),
    "interop": (64, 5, "p15/interop/summary"),
    "mvc": (72, 7, "p15/mvc/summary"),
    "core": (80, 5, "p15/segments/core"),
    "read": (252, 5, "p15/segments/read"),
    "write": (224, 5, "p15/encoding/data/write-merged/summary"),
    "pressure": (32, 4, "p15/segments/pressure-f"),
    "mhd": (24, 4, "p14/mhd/net10.0"),
    "documents": (144, 6, "p13/mtom/observations"),
    "bridge-10": (24, 6, "p11/fhir/directory/updated/1"),
    "bridge-11": (24, 6, "p11/fhir/directory/updated/1"),
    "zstd": (54, 5, None),
}
BASES = {
    "mvc": "6886f6183e07a16044ca901ca066e39a55807505",
    "core": "f11b2b47c57c547773fb96b993651ffe81dc36b8",
    "read": "2700259e03b7e5249808c1904925bc8e0b1df56d",
    "write": "b070f45b3cf88cceec92ad87d080202a980e2ce5",
    "pressure": "00b42f18577075bbb9bc726929b36f092f219f25",
}


def digest(blob):
    return sha256(blob).hexdigest()


def read_table(blob):
    header, *data = csv.reader(io.StringIO(blob.decode("utf-8-sig")))
    assert len(header) == len(set(header))
    assert all(len(row) == len(header) for row in data)
    return header, data


def times(rows):
    assert rows and len(rows) % 2 == 0
    previous = None
    for i, row in enumerate(rows):
        timestamp, event, name = row.split()
        assert event == ("PASS" if i % 2 else "START")
        current = datetime.fromisoformat(timestamp)
        assert current.tzinfo and (not previous or current >= previous)
        if i % 2:
            assert rows[i-1].split()[-1] == name
        previous = current
    return datetime.fromisoformat(rows[0].split()[0]), previous


def document_logs(files):
    # Reproduce time-doc.sh's ordered awk concatenation from unedited stdout.
    result = []
    for trial in (1, 2, 3):
        for n, version in (("10", "10.0.8"), ("11", "11.0.1")):
            key = f"trial-{trial}-net{n}.0.txt"
            header, data = read_table(files[key])
            assert len(header) == 16 and len(data) == 24
            assert {tuple(r[:2]) for r in data} == {(str(trial), version)}
            lines = files[key].splitlines()
            assert len(lines) == 25 and (not result or lines[0] == result[0])
            result.extend(lines if not result else lines[1:])
    return b"\n".join(result) + b"\n"


def verify(files, repo, product):
    history = repo / "docs/evidence"
    report = json.loads(files["receipts.json"])
    assert report["product"] == product and set(report["suites"]) == set(KEYS)
    expected = {"receipts.json", "write-base.csv", "write-candidate.csv", "zstd.txt", "zstd.csv.sha256"} | {k + ".csv" for k in KEYS}
    expected.update(f"trial-{t}-net{n}.0.txt" for t in (1, 2, 3) for n in (10, 11))
    assert set(files) == expected
    assert document_logs(files) == files["documents.csv"]
    periods = {}
    total = 0
    for key, (count, width, reference) in KEYS.items():
        meta = report["suites"][key]
        blob = files[key + ".csv"]
        assert meta["csv"] == digest(blob)
        assert meta["rows"] == count and meta["base"] == BASES.get(key)
        assert re.fullmatch("[a-f0-9]{64}", meta["artifacts"])
        group = "integration" if key in ("bridge-10", "bridge-11", "zstd") else key
        interval = times(meta["status"])
        assert periods.setdefault(group, interval) == interval
        header, data = read_table(blob)
        cases = {tuple(row[:width]) for row in data}
        assert len(data) == len(cases) == count, key
        total += count
        if key == "zstd":
            assert {(r[0], r[1]) for r in data} == {(product[0], "11.0.1")}
            continue
        ref_header, original = read_table((history / (reference + ".csv")).read_bytes())
        assert header == ref_header, key
        if key == "write":
            # Preserve the size of the pre-expansion FHIR Directory fixture.
            expected_sizes = {tuple(row[:5]): row[5] for row in original}
            assert {tuple(r[:5]): r[5] for r in data} == expected_sizes
            assert files["write-base.csv"] == files["write-candidate.csv"]
            for name in ("write-base.csv", "write-candidate.csv"):
                assert meta[name] == digest(files[name])
                columns, wires = read_table(files[name])
                assert columns == header[:6] + ["sha256"] and len(wires) == count
                assert {tuple(r[:5]): r[5] for r in wires} == expected_sizes
                assert all(re.fullmatch(r"[0-9A-F]{64}", r[6]) for r in wires)
                # All four ways to write a given input must yield identical bytes on both runtimes.
                by_input = {}
                for _, _, _, size, charset, _, checksum in wires:
                    assert by_input.setdefault((size, charset), checksum) == checksum
                assert len(by_input) == 28
        if key == "mhd":
            other, more = read_table((history / "p14/mhd/net11.0.csv").read_bytes())
            assert other == header
            original.extend(more)
        if key.startswith("bridge-"):
            runtime = ".NET 10.0.8" if key == "bridge-10" else ".NET 11.0.1"
            for row in original:
                row[:2] = [product[0], runtime]
        assert cases == {tuple(row[:width]) for row in original}, key
    windows = sorted(periods.values())
    assert all(left[1] <= right[0] for left, right in zip(windows, windows[1:]))
    checker = runpy.run_path(str(repo / "benchmarks/System.Text.Xml.IntegrationBenchmarks/verify_zstd.py"))
    wire = checker["check_receipts"](files["zstd.txt"].decode())
    # The project's checker also verifies the sidecar file digest.
    with tempfile.TemporaryDirectory() as scratch:
        for name in ("zstd.csv", "zstd.csv.sha256"):
            (Path(scratch) / name).write_bytes(files[name])
        checker["check_table"](Path(scratch) / "zstd.csv", wire)
    print("PASS", len(KEYS), "tables with", total, "rows and", len(wire), "Zstd wire checks")


def capture(folders, repo, product):
    assert not DEST.exists()
    files = {}
    suites = {}
    for key, (count, _, _) in KEYS.items():
        if key == "documents":
            path = folders["documents"]
            assert (path / "revision").read_text().splitlines() == product
            table, proof = "observations.csv", "hashes"
            subprocess.run(["sha256sum", "-c", "--quiet", path / proof], cwd=repo, check=True)
            for n in (10, 11):
                assert any((path / f"wire-net{n}.0").iterdir())
                for trial in (1, 2, 3):
                    stem = f"trial-{trial}-net{n}.0"
                    files[stem + ".txt"] = (path / (stem + ".log")).read_bytes()
        elif key in ("bridge-10", "bridge-11", "zstd"):
            path = folders["integration"]
            table, proof = key + ".csv", "final.sha256"
            if key == "zstd":
                subprocess.run(["sha256sum", "-c", "--quiet", proof], cwd=path, check=True)
                files["zstd.csv.sha256"] = (path / "zstd.csv.sha256").read_bytes()
                receipts = [r for r in (path / "zstd.log").read_text().splitlines() if r.startswith("[PASS] zstd/")]
                files["zstd.txt"] = ("\n".join(receipts) + "\n").encode()
        else:
            path = folders[key]
            table, proof = "summary.csv", "receipt.sha256"
            subprocess.run(["sha256sum", "-c", "--quiet", proof], cwd=path, check=True)
            assert (path / "identity").read_text().splitlines() == product
            assert (path / "scope").read_text().strip() == key
            if key in BASES:
                assert (path / "prior").read_text().splitlines()[0] == BASES[key]
        blob = (path / table).read_bytes()
        assert all(s not in blob for s in (b"/home/", b"/var/tmp/"))
        files[key + ".csv"] = blob
        suites[key] = dict(csv=digest(blob), rows=count, base=BASES.get(key),
                           artifacts=digest((path / proof).read_bytes()), status=(path / "status").read_text().splitlines())
        if key == "write":
            for phase in ("base", "candidate"):
                name = "write-" + phase + ".csv"
                files[name] = (path / "study" / phase / "wires.csv").read_bytes()
                suites[key][name] = digest(files[name])
    files["receipts.json"] = (json.dumps(dict(product=product, suites=suites), indent=2) + "\n").encode()
    verify(files, repo, product)
    DEST.mkdir()
    for name, content in files.items():
        with (DEST / name).open("xb") as f:
            f.write(content)


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Assertions required")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--project", type=Path, default=HERE.parents[3])
    parser.add_argument("--capture", nargs="+", help="suite=run_directory pairs for fresh measurements")
    args = parser.parse_args()
    identity = (HERE.parent / "micro/product.txt").read_text().splitlines()
    assert len(identity) == 2 and all(re.fullmatch("[0-9a-f]{40}", item) for item in identity)
    project = args.project.resolve()
    if args.capture:
        run_dirs = {name: Path(path).resolve() for name, path in (pair.split("=", 1) for pair in args.capture)}
        capture(run_dirs, project, identity)
    verify({f.name: f.read_bytes() for f in DEST.iterdir()}, project, identity)
