"""Verify assembly attribution and interval evidence and export the allocation summary."""
import csv
import hashlib
import itertools
from pathlib import Path
from statistics import median
import sys


def check(condition, label):
    if not condition:
        raise ValueError(label)


def verify(root):
    expected = {"identity.txt", "assemblies.sha256", "captures.sha256"}
    expected.update(f"{t}-{m}.{e}" for t, m, e in itertools.product(
        ("formatter", "kestrel"), ("reflection", "generated"), ("log", "traced", "tsv", "counts")))
    for line in (root / "samples.sha256").read_text().splitlines():
        digest, name = line.split()
        expected.remove(name)
        data = (root / name).read_bytes()
        if name.endswith(".tsv"):
            # Git copies omit the last tab for an empty stack. Restore the original field.
            data = b"".join(row + (b"\t" if row.count(b"\t") == 4 else b"") + b"\n"
                            for row in data.splitlines())
        check(hashlib.sha256(data).hexdigest() == digest, name)
    check(not expected, expected)
    return {Path(name).stem: digest for line in (root / "assemblies.sha256").read_text().splitlines()
            for digest, name in [line.split()]}


def analyze(root):
    assemblies = verify(root)
    check(assemblies.keys() == {"WebProbe", "Diagnostic", "System.Text.Xml", "System.Text.Xml.AspNetCore"}, root)
    for route, mode in itertools.product(("formatter", "kestrel"), ("reflection", "generated")):
        tag = route + "-" + mode
        check((root / (tag + ".counts")).read_text().split()[-2:] == ["lost", "0"], tag)
        for suffix in (".traced", ".log"):
            lines = (root / (tag + suffix)).read_text().splitlines()
            check(len(lines) == 9, tag)
            check({name: digest.lower() for name, digest in [line.split() for line in lines[:4]]} == assemblies, tag)
            intervals = []
            gen2 = 0
            for n, row in enumerate(csv.reader(lines[4:])):
                check(row[:6] == ["sample", "11.0.1", mode, route, str(n), "96"], row)
                intervals.append(int(row[6]) / int(row[5]))
                gen2 += int(row[7])
        # Only the .log (untraced) intervals contribute to B/request and collection counts.
        strings = pages = joined = largest = 0
        with (root / (tag + ".tsv")).open() as f:
            for row in csv.DictReader(f, delimiter="\t"):
                if row["kind"] != "sample":
                    continue
                check(0 <= int(row["interval"]) < 5, row)
                count = int(row["count"])
                if row["type"] == "System.String" and "FrameTextBuffer.Extract" in row["stack"]:
                    strings += count
                if row["type"] == "System.Char[]" and "FrameTextBuffer.Tail" in row["stack"]:
                    pages += count
                if row["type"] == "System.Byte[]" and "FrameTextBuffer.Append" in row["stack"]:
                    joined += count
                    largest = max(largest, int(row["size"]))
        yield [root.name, route, mode, 480, round(median(intervals), 2), round(min(intervals), 2),
               round(max(intervals), 2), gen2, strings, pages, joined, largest]


if __name__ == "__main__":
    report = csv.writer(sys.stdout, lineterminator="\n")
    report.writerow(["phase", "route", "mode", "ops", "B_op", "min_B", "max_B", "gen2", "string_ticks",
                     "page_ticks", "join_ticks", "largest_join_B"])
    for phase in ("base", "candidate"):
        report.writerows(analyze(Path(sys.argv[1]) / phase))
