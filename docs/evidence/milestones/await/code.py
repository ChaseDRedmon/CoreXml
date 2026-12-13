"""Compare full, untimed JIT listings from the benchmark child directories."""
from argparse import ArgumentParser
from collections import Counter
import csv
from hashlib import sha256
import io
from itertools import product
import json
from pathlib import Path
import re

HERE = Path(__file__).resolve().parent
TARGETS = {"10": "10.0.8", "11": "11.0.1"}
JOBS = list(product(TARGETS, ("bool", "enum"), (1, 2)))
NAMES = ("runtime.txt", "source.txt", "binaries.sha256", "preflight.txt", "methods.asm")
SITES = {"WriteFlatRootAsync": "XmlSerializer", "ReadAsyncScalar": "XmlSerializer",
         "AwaitFlushAsync": "Utf8XmlStreamWriter"}
HEADER = "; Assembly listing for method "


def digest(data):
    return sha256(data).hexdigest()


def manifest(items):
    return "".join(f"{digest(content)}  {name}\n" for name, content in items).encode()


def trial(directory, n, arm, index):
    mode = "off" if n == "10" else "both"
    with (directory / f"{arm}-{n}-async-{mode}-{index}.jsonl").open() as stream:
        record = json.loads(stream.readline())
        data = list(map(json.loads, stream))
    assert record["count"] == len(data) == 20
    assert record["runtime"] == TARGETS[n] and record["stage"] == arm and record["trial"] == index
    return record, {row["common_sha256"].lower() for row in data}


def listings(n, raw):
    pieces = raw.decode("ascii").split(HEADER)
    assert not pieces[0]
    found = Counter()
    for entry in pieces[1:]:
        full, _, body = entry.partition("\n")
        assert full.endswith(" (FullOpts)") and "\n; FullOpts code\n" in body
        size = re.search(r"\n; Total bytes of code (\d+)\n\n\Z", body)
        assert size and int(size[1]) > 0 and body.count("; Total bytes of code") == 1
        assert "G_M000_IG01:" in body
        method, = [k for k in SITES if k in full]
        owner = "System.Text.Xml." + SITES[method]
        if ":MoveNext(" in full:
            assert n == "10"
            assert re.fullmatch(re.escape(owner + "+<" + method + ">") + r"d__\d+:MoveNext\(\):this \(FullOpts\)", full)
            form = "MoveNext"
        else:
            assert full.startswith(owner + ":" + method + "(")
            form = "runtime async" if "\n; async\n" in body else "entry"
        found[method, form] += 1
        yield dict(runtime=TARGETS[n], method=method, form=form, code_bytes=size[1],
                   listing_sha256=digest((HEADER + entry).encode()), signature=full)
    expected = {(k, "MoveNext" if n == "10" else "runtime async") for k in SITES}
    expected.update((k, "entry") for k in SITES if n == "10" or k != "ReadAsyncScalar")
    assert set(found) == expected and set(found.values()) == {1}


def table(rows):
    text = io.StringIO()
    writer = csv.DictWriter(text, fieldnames=list(rows[0]), lineterminator="\n")
    writer.writeheader()
    writer.writerows(rows)
    return text.getvalue().encode()


def collect(raw, data):
    runs, methods, unique, receipts = [], [], {}, {}
    template = None
    for n, arm, index in JOBS:
        source, fixtures = trial(data, n, arm, index)
        key = f"{n}-{arm}-{index}"
        files = raw(key)
        assert files["runtime.txt"] == (TARGETS[n] + "\n").encode()
        assert files["source.txt"] == (source["head"] + "\n" + source["tree"] + "\n").encode()
        assert files["binaries.sha256"] == (f"{source['core_sha256']}  System.Text.Xml.dll\n"
                                           f"{source['host_sha256']}  System.Text.Xml.Benchmarks.dll\n").encode()
        preflight = files["preflight.txt"]
        marker = "coreSha256=" + source["core_sha256"].upper()
        lines = preflight.decode().splitlines()
        assert len(lines) == 64 and all(row.count(marker) == 1 for row in lines[:-1])
        assert lines[-1] == "BDN-VERIFY: 63/63 fixture/carrier preflights passed (no timing measurements)."
        cases = [row for row in lines if row.startswith(("BDN-ASYNC-PREFLIGHT ", "BDN-SUSPENDED-PREFLIGHT "))]
        assert len(cases) == 10
        assert fixtures == {re.search(r"sha256=([A-F0-9]{64})", row)[1].lower() for row in cases}
        normalized = preflight.replace(marker.encode(), b"coreSha256=<CORE>")
        if template is None:
            template = normalized
        assert normalized == template
        assembly = files["methods.asm"]
        summaries = list(listings(n, assembly))
        if n not in unique:
            unique[n] = assembly
            methods.extend(summaries)
        assert assembly == unique[n], f"Different disassembly in {key}. Retain all raw captures for review."
        receipt = manifest((k, files[k]) for k in NAMES)
        assert receipt == files["receipt"]
        receipts[key + "/receipt"] = receipt
        runs.append(dict(job=key, runtime=TARGETS[n], head=source["head"], tree=source["tree"],
                         host_sha256=source["host_sha256"], core_sha256=source["core_sha256"],
                         preflight_sha256=digest(preflight), listing_sha256=digest(assembly),
                         receipt_sha256=digest(receipt), listings=len(summaries)))
    index = manifest(sorted(receipts.items()))
    return {"runs.csv": table(runs), "methods.csv": table(methods), "preflight.txt": template, "receipts": index,
            **{f"net{n}.json": (json.dumps(raw.decode("ascii").splitlines(keepends=True), indent=1) + "\n").encode()
               for n, raw in unique.items()}}


def capture(folder, dest, data):
    def load(key):
        return {name: (folder / key / name).read_bytes() for name in (*NAMES, "receipt")}

    records = collect(load, data)
    assert (folder / "receipts").read_bytes() == records["receipts"]
    dest.mkdir()
    for name, content in records.items():
        with (dest / name).open("xb") as stream:
            stream.write(content)


def verify(dest, data):
    with (dest / "runs.csv").open() as f:
        jobs = list(csv.DictReader(f))
    assert len(jobs) == len(JOBS)
    runs = {r["job"]:r for r in jobs}
    template = (dest / "preflight.txt").read_bytes()

    def replay(key):
        r = runs[key]
        raw = json.loads((dest / ("net" + key[:2] + ".json")).read_bytes())
        result = dict(zip(NAMES, ((r["runtime"] + "\n").encode(), (r["head"] + "\n" + r["tree"] + "\n").encode(),
                                  (f"{r['core_sha256']}  System.Text.Xml.dll\n"
                                   f"{r['host_sha256']}  System.Text.Xml.Benchmarks.dll\n").encode(),
                                  template.replace(b"<CORE>", r["core_sha256"].upper().encode()),
                                  "".join(raw).encode()), strict=True))
        result["receipt"] = manifest(result.items())
        return result

    for key, value in collect(replay, data).items():
        assert value == (dest / key).read_bytes(), key
    print("PASS 8 preflights, 44 FullOpts listings, two distinct listing files.",
          "Receipt SHA-256", digest((dest / "receipts").read_bytes()))


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Assertions required")
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("--capture", type=Path)
    parser.add_argument("--dest", type=Path, default=HERE / "code")
    parser.add_argument("--data", type=Path, default=HERE / "data")
    args = parser.parse_args()
    if args.capture:
        capture(args.capture, args.dest, args.data)
    verify(args.dest, args.data)
