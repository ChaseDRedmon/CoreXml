"""Validate the raw logs and write one CSV row per complete measured case."""
import csv
import hashlib
import math
from pathlib import Path
import statistics
import sys

KEY = "runtime operation mode size charset".split()
RUNTIMES = ("10.0.8", "11.0.1")
CHARSETS = ("utf-8", "utf-16le", "utf-16be", "iso-8859-1", "windows-1252", "us-ascii", "utf-16")
MODES = ("reflection", "generated")
ASSEMBLIES = {"System.Text.Xml", "System.Net.Http.Xml", "System.Text.Xml.Healthcare.Contracts", "EncodingProbe"}


def expected(kind, phase):
    for runtime in RUNTIMES:
        for charset in CHARSETS:
            if kind == "core" and charset not in CHARSETS[:3 if phase == "base" else 5]:
                continue
            for size in ("4096", "1048576"):
                if kind == "core":
                    operations = ["core-stream", "core-pipe"]
                elif kind == "read":
                    operations = ["read-known", "read-chunked", "bounded-chunked"]
                    for operation in ("enumerate-known", "enumerate-chunked"):
                        yield runtime, operation, "scalar", size, charset
                    if phase == "candidate":
                        yield runtime, "decoder", "raw", size, charset
                else:
                    operations = ["write-sync", "write-async"]
                for operation in operations:
                    for mode in MODES:
                        yield runtime, operation, mode, size, charset
            if kind == "write":
                for size in ("50", "500"):
                    for mode in MODES:
                        for operation in ("write-sync", "write-async"):
                            yield runtime, operation, "directory-" + mode, size, charset


def hashes(path):
    rows = [line.split() for line in path.read_text().splitlines()]
    result = {name: digest for digest, name in rows}
    assert len(rows) == len(result)
    return result


def summarize(folder, kind, phase):
    path = folder / phase
    sums = hashes(path / "samples.sha256")
    assert set(sums) == {"runs.csv", "runs.log", "identity.txt", "assemblies.sha256"}
    for name, digest in sums.items():
        assert hashlib.sha256((path / name).read_bytes()).hexdigest() == digest, (path, name)
    binaries = hashes(path / "assemblies.sha256")
    head, tree, sdk, args = (path / "identity.txt").read_text().splitlines()
    assert len(head) == len(tree) == 40 and args.split()[0] == kind
    with (path / "runs.csv").open() as fp:
        rows = list(csv.DictReader(fp))
    logs = (path / "runs.log").read_text().splitlines()
    matrix = set(expected(kind, phase))
    assert len(rows) == len(logs) == 5 * len(matrix)
    measured = {}
    for i in range(0, len(rows), 5):
        group = rows[i:i+5]
        first = group[0]
        key = tuple(first[k] for k in KEY)
        assert key not in measured and key in matrix, key
        runtime, operation, mode, size, charset = key
        assert [row["sample"] for row in group] == list("01234")
        assert logs[i].split() == [runtime, "1", operation, charset, mode, size]
        assert {line.split()[0] for line in logs[i+1:i+5]} == ASSEMBLIES
        for line in logs[i+1:i+5]:
            name, digest = line.split()
            file = f"build/bin/EncodingProbe/release_net{runtime[:2]}.0/{name}.dll"
            assert binaries[file] == digest.lower(), (key, file)
        ops = {"50": 32, "500": 4, "4096": 32, "1048576": 3}[size]
        wire = int(first["wire_bytes"])
        assert wire > 0
        if not mode.startswith("directory-"):
            bom = charset == "utf-16" or (kind == "core" and charset.startswith("utf-16"))
            assert wire == int(size) + 2 * bom, key
        for row in group:
            assert all(row[k] == first[k] for k in KEY + ["wire_bytes", "ops"])
            assert int(row["ops"]) == ops
            assert all(math.isfinite(float(x)) for k, x in row.items() if k not in KEY)
            assert float(row["us_op"]) > 0 and float(row["managed_B_op"]) >= 0 and int(row["peak_kib"]) > 0
            assert (float(row["first_us"]) > 0) == operation.startswith("enumerate-")
            assert all(int(row[g]) >= 0 for g in ("gen0", "gen1", "gen2"))
            at_first = int(row["bytes_at_first"])
            if operation == "enumerate-chunked":
                assert 0 < at_first <= wire
            else:
                assert at_first == -1
        result = dict(zip(KEY, key), wire_bytes=wire, total_ops=5 * ops)
        for field in ("managed_B_op", "us_op", "first_us", "bytes_at_first"):
            value = statistics.median(float(row[field]) for row in group)
            result[field] = "" if field in ("first_us", "bytes_at_first") and value <= 0 else value
        for field in ("gen0", "gen1", "gen2"):
            result[field] = sum(int(row[field]) for row in group)
        result["peak_kib"] = max(int(row["peak_kib"]) for row in group)
        measured[key] = result
    assert set(measured) == matrix
    print(kind, phase, head, tree, sdk, args, len(matrix), "cases", sum(row["total_ops"] for row in measured.values()), "ops")
    return measured, (sdk, args)


def main(kind, source, destination):
    assert kind in ("core", "read", "write")
    before, config = summarize(source, kind, "base")
    after, other = summarize(source, kind, "candidate")
    assert config == other and before.keys() <= after.keys()
    results = []
    for k, a in sorted(after.items()):
        b = before.get(k)
        fixed = KEY + ["wire_bytes", "total_ops"]
        assert b is None or all(a[field] == b[field] for field in fixed), k
        fields = {field: a[field] for field in fixed}
        for field in a:
            if field not in fixed:
                fields["before_" + field] = b[field] if b else ""
                fields["after_" + field] = a[field]
        fields["saved_B_op"] = round(b["managed_B_op"] - a["managed_B_op"], 2) if b else ""
        results.append(fields)
    with destination.open("x", newline="") as fp:
        writer = csv.DictWriter(fp, fieldnames=list(results[0]), lineterminator="\n")
        writer.writeheader()
        writer.writerows(results)


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Assertions required")
    main(sys.argv[1], Path(sys.argv[2]), Path(sys.argv[3]))
