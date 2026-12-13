"""Check the paired direct controls and rebuild all four CSVs from the archived logs."""
from collections import defaultdict
import csv
from hashlib import sha256
import io
import math
from pathlib import Path
import re
from statistics import mean, median, stdev
import sys

HERE = Path(__file__).resolve().parent
FROZEN = ["df6ece1cd9d5a7ffae69a9cf0503b0abcdfe8cdf", "93d1f06bb8628384b75532f3dae9df3101fbf0a0"]
RUNTIMES = {"10": "10.0.8", "11": "11.0.1"}
JOBS = ["post-a", "combined-a", "combined-b", "post-b"]
CORE = "System.Text.Xml"
WCF = CORE + ".CoreWCF"
MVC = CORE + ".AspNetCore"
DRIVER = WCF + ".Tests"
BODY = {"TextBody": 87414, "TextHeader": 87414, "BinaryBody": 65557, "BinaryHeader": 65557}
DIRECT = ("Options Copy Cached FreshScalar Map Name24 Name128 Name129 Name4096 Drawing Point Struct Recursive "
          "Plain DTOStream DTOPipe GeneratedStream GeneratedPipe NestedDUStream NestedDUPipe DefaultStream "
          "DefaultPipe XsiStream XsiPipe MVCInt32 MVCModel MVCMany MVCDictionary`2 MVCBad").split() + list(BODY)
STAGES = ("post", "combined")


def hashes(path, check=False):
    data = {}
    for line in path.read_text().splitlines():
        checksum, name = line.split("  ")
        assert re.fullmatch("[0-9a-f]{64}", checksum) and name not in data
        assert re.fullmatch("[A-Za-z0-9_./+-]+", name) and not name.startswith("/") and ".." not in name
        if check:
            assert sha256((path.parent / name).read_bytes()).hexdigest() == checksum, name
        data[name] = checksum.upper()
    return data


def identities(logs):
    items = hashes(logs / "receipts", True)
    expected = {f"{kind}-{job}-{n}.log" for n in RUNTIMES for job in JOBS for kind in ("direct", "text", "mvc")}
    expected.update(f"soap-{job}.log" for job in JOBS)
    assert set(items) == expected | {"post.identity", "combined.identity", "order", "inputs.sha256", "assemblies.sha256"}
    assert set(items) | {"receipts"} == {p.name for p in logs.iterdir()}
    assert (logs / "post.identity").read_text().splitlines() == FROZEN
    product = (logs / "combined.identity").read_text().splitlines()
    assert len(product) == 2 and all(re.fullmatch("[0-9a-f]{40}", s) and s not in FROZEN for s in product)
    if logs == HERE / "logs":
        assert product == (HERE.parents[1] / "micro/product.txt").read_text().splitlines()
    assert (logs / "order").read_text().splitlines() == (
        [f"{job}-{n}" for n in RUNTIMES for job in JOBS] + [f"soap-{job}" for job in JOBS])
    assert (logs / "inputs.sha256").read_bytes() == (HERE / "inputs.sha256").read_bytes()
    assert len(hashes(HERE / "inputs.sha256", True)) == 13
    files = hashes(logs / "assemblies.sha256")

    def assembly(stage, n, module, kind="direct"):
        project = "Loopback" if kind == "mvc" else "Probe"
        folder = f"{stage}-{kind}/bin/{project}/release_net{n}.0" if kind != "soap" else stage + "-soap"
        return files[f"{folder}/{module}.dll"]

    for stage in STAGES:
        for n in RUNTIMES:
            for module in [CORE, MVC, WCF, DRIVER, "CoreWCF.Primitives"]:
                actual = assembly(stage, n, module)
                if module in (CORE, MVC):
                    assert assembly(stage, n, module, "mvc") == actual
                if module == CORE:
                    assert assembly(stage, n, module, "text") == actual
                if n == "11" and module != DRIVER:
                    assert assembly(stage, n, module, "soap") == actual
            assembly(stage, n, "Loopback", "mvc")
            assembly(stage, n, CORE + ".Tests", "text")
    for n in RUNTIMES:
        for module in (CORE, MVC, WCF):
            assert assembly("post", n, module) != assembly("combined", n, module)
    assert len({assembly(s, "11", DRIVER, kind) for s in STAGES for kind in ("direct", "soap")}) == 4
    return assembly


def direct(rows, core, version):
    assert rows[0] == f"Runtime {version} {core}" and len(rows) == 34
    for key, row in zip(DIRECT, rows[1:], strict=True):
        name, ns, allocated, samples = row.split()
        assert name == (f"{key}_{BODY[key]}" if key in BODY else key)
        values = list(map(float, samples.split(",")))
        assert len(values) == 7 and abs(median(values) - float(ns)) <= 0.056
        yield key, values, [float(allocated)]


def text(rows, core, version):
    assert rows[:4] == ["RequiredAttribute: 1:64", "ElementValid: 1:53", "DeterministicContentModel: 1:29",
                        f"Core System.Text.Xml.dll {core} {version}"]
    assert rows[4] == "round,workload,ops,ns,b" and len(rows) == 305
    trials = list(csv.DictReader(rows[4:]))
    keys = [(r["workload"], int(r["ops"])) for r in trials[:30]]
    assert len({k for k, count in keys if count > 0}) == 30
    for index, row in enumerate(trials):
        round_number, position = divmod(index, 30)
        assert int(row["round"]) == round_number
        assert (row["workload"], int(row["ops"])) == keys[(position + round_number) % 30]
    for key, count in keys:
        values = [r for r in trials[60:] if r["workload"] == key]
        assert len(values) == 8
        yield key, [float(r["ns"]) for r in values], [float(r["b"]) for r in values], count


def loopback(rows, version):
    assert len(rows) == 11 and rows[0] == version and rows[3] == "type.retained=False"
    assert all(re.fullmatch(f"name {j} [0-9]+", rows[j + 1]) for j in range(2))
    data = [r.split() for r in rows[4:]]
    assert [r[:2] for r in data] == [["http", str(i)] for i in range(7)]
    return "MVC loopback", [1000 * float(r[2]) for r in data], [float(r[3]) for r in data]


def soap(rows, stage, job, assembly):
    for index, module in enumerate((WCF, CORE)):
        assert rows[index].split() == [module, assembly(stage, "11", module)]
    assert len(rows) == 3 and rows[2].startswith("11.0.1 N=10000 ")
    fields = dict(token.split("=") for token in rows[2].split()[1:])
    assert list(fields) == ["N", "bytes", "B/op", "G0", "G1", "G2", "paused_ms"]
    assert all(math.isfinite(float(x)) and float(x) >= 0 for x in fields.values())
    assert abs(int(fields["bytes"]) / 10000 - float(fields["B/op"])) < 0.00051
    assert int(fields["G0"]) >= int(fields["G1"]) >= int(fields["G2"])
    return dict(runtime="11.0.1", job=job, **fields)


def tables(logs):
    assembly = identities(logs)
    output = defaultdict(list)
    for n, version in RUNTIMES.items():
        samples = defaultdict(list)
        counts = {}
        for job in JOBS:
            stage = job.split("-")[0]
            core = assembly(stage, n, CORE)

            def read(kind):
                return (logs / f"{kind}-{job}-{n}.log").read_text().splitlines()

            for result in direct(read("direct"), core, version):
                samples["direct", result[0], stage].append(result[1:])
            for key, elapsed, size, count in text(read("text"), core, version):
                samples["text", key, stage].append((elapsed, size))
                assert counts.setdefault(key, count) == count
            op, elapsed, size = loopback(read("mvc"), version)
            samples["mvc", op, stage].append((elapsed, size))
            if n == "11":
                output["soap"].append(soap((logs / f"soap-{job}.log").read_text().splitlines(), stage, job, assembly))
        assert len(samples) == 128
        for kind, case in sorted({(k, c) for k, c, _ in samples}):
            report = dict(runtime=version, case=case)
            if kind == "text":
                report["ops_per_interval"] = counts[case]
            for stage in STAGES:
                first, last = samples[kind, case, stage]
                ns, size = first[0] + last[0], first[1] + last[1]
                assert all(x > 0 and math.isfinite(x) for x in ns)
                assert all(x >= 0 and math.isfinite(x) for x in size)
                report[stage + "_median_ns"] = round(median(ns), 2)
                report[stage + "_cv_pct"] = round(100 * stdev(ns) / mean(ns), 3)
                report[stage + "_B_op"] = round(median(size), 3)
            report["B_change"] = round(report["combined_B_op"] - report["post_B_op"], 3)
            output[kind].append(report)
    assert {k: len(v) for k, v in output.items()} == {"direct": 66, "text": 60, "mvc": 2, "soap": 4}
    return output


def main():
    if not __debug__ or len(sys.argv) not in (1, 3):
        raise SystemExit("Use verify.py alone or supply the new logs and table directory")
    create = len(sys.argv) == 3
    logs, dest = map(Path, sys.argv[1:]) if create else (HERE / "logs", HERE / "tables")
    data = tables(logs)
    if create:
        dest.mkdir()
    for kind, rows in data.items():
        stream = io.StringIO()
        writer = csv.DictWriter(stream, fieldnames=rows[0], lineterminator="\n")
        writer.writeheader()
        writer.writerows(rows)
        target = dest / (kind + ".csv")
        content = stream.getvalue().encode()
        if create:
            with target.open("xb") as file:
                file.write(content)
        assert content == target.read_bytes()
        print("PASS", kind, len(rows))


if __name__ == "__main__":
    main()
