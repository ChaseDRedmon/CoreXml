"""Rebuild the healthcare SOAP tables with each workload's original verification code."""
import argparse
import csv
from datetime import datetime
from hashlib import sha256
import io
import json
from pathlib import Path
import re
import subprocess
import sys
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
DRIVERS = {"deferred": ("p14/deferred", 1), "xcpd": ("p15/xcpd", 4),
           "xua": ("p15/xua", 3), "metadata": ("p15/metadata", 8)}
MODES = ("stock", "reflection", "generated")


def digest(blob):
    return sha256(blob).hexdigest()


def inputs(name):
    files = {f"net{n}.0-{mode}-{i}.csv" for n in (10, 11) for mode in MODES for i in (1, 2, 3)}
    if name == "metadata":
        files.update({file.replace(".csv", ".log") for file in files})
        files.update({"order.txt", "sources.sha256"})
    return files | {"samples.sha256", "assemblies.sha256", "identity.txt"}


def verify_receipt(record, product):
    files = record["files"]
    expected = {"product": product, "interval": record["interval"], "data/samples.sha256": files["samples.sha256"],
                "summary.txt": record["summary"]}
    assert record["receipt"] == "".join(f"{digest(blob.encode())}  {target}\n" for target, blob in expected.items())
    start, stop = map(datetime.fromisoformat, record["interval"].splitlines())
    assert start.tzinfo and start < stop
    return start, stop


def summarize(source, product, records):
    assert set(records) == DRIVERS.keys()
    previous = None
    outputs = {}
    for name, (path, count) in DRIVERS.items():
        record = records[name]
        files = record["files"]
        assert set(files) == inputs(name)
        identity = product + "11.0.101\n" + ("4-7\n" if name == "metadata" else "")
        assert files["identity.txt"] == identity
        start, stop = verify_receipt(record, product)
        assert previous is None or previous <= start
        previous = stop
        if name == "metadata":
            sources = [f"tests/System.Text.Xml.CoreWCF.Tests/{f}.cs" for f in ("TefcaSoap12Tests", "XdsWire", "XdsGateway")]
            assert files["sources.sha256"] == "".join(f"{digest((source / s).read_bytes())}  {s}\n" for s in sources)
        with TemporaryDirectory() as raw:
            for key, body in files.items():
                assert "/home/" not in body and "/var/tmp/" not in body
                (Path(raw) / key).write_bytes(body.encode())
            script = source / "docs/evidence" / path / "summary.py"
            verified = subprocess.check_output([sys.executable, "-I", "-B", script, raw], text=True)
            assert verified == record["summary"]
        lines = [line.split() for line in verified.splitlines()]
        assert len(lines) == 1 + count * len(MODES) * 2
        assert len({tuple(line[:-6]) for line in lines[1:]}) == len(lines) - 1
        stream = io.StringIO()
        writer = csv.writer(stream, lineterminator="\n")
        writer.writerows(lines)
        outputs[name + ".csv"] = stream.getvalue()
    return outputs


def collect(root, product):
    result = {}
    for name in DRIVERS:
        folder = root / name
        assert (folder / "product").read_text() == product
        result[name] = dict(interval=(folder / "interval").read_text(), receipt=(folder / "receipt.sha256").read_text(),
                            summary=(folder / "summary.txt").read_text(),
                            files={file: (folder / "data" / file).read_text() for file in sorted(inputs(name))})
    return result


def main():
    if not __debug__:
        raise SystemExit("Assertions required")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--project", type=Path, default=HERE.parents[3])
    parser.add_argument("--capture", type=Path)
    parser.add_argument("--current", action="store_true", help="use the last product in the PR stack")
    args = parser.parse_args()
    product = (HERE.parent / "micro/product.txt").read_text()
    assert re.fullmatch(r"[a-f0-9]{40}\n[a-f0-9]{40}\n", product)
    if args.current:
        product = "42e0f4ae15cdff92b66fd3214c0cf559b7fe0a82\n4f4c54afa4edf9eafae779c52b70f8b9a8229849\n"
    folder = HERE / ("health-current" if args.current else "health")
    bundle = folder / "measurements.json"
    if args.capture:
        records = collect(args.capture, product)
        outputs = summarize(args.project, product, records)
        folder.mkdir()
        bundle.write_text(json.dumps(records, indent=2) + "\n")
        for file, table in outputs.items():
            (folder / file).write_bytes(table.encode())
    outputs = summarize(args.project, product, json.loads(bundle.read_bytes()))
    for file, table in outputs.items():
        assert table.encode() == (folder / file).read_bytes()
        print("PASS", file, len(table.splitlines()) - 1)


if __name__ == "__main__":
    main()
