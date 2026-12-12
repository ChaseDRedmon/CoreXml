"""Check per-call allocation histograms alongside changes in the GC counters."""
import csv
import hashlib
import itertools
from pathlib import Path
import runpy
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
DIGESTS = runpy.run_path(str(HERE / "large.py"))["digests"]


def run(probe, base, candidate, output, cpu):
    subprocess.run(["sha256sum", "--check", "--quiet", "calls.sha256"], cwd=HERE, check=True)
    with tempfile.TemporaryDirectory() as temp:
        folder = Path(temp)
        script = (HERE / "large.sh").read_text().replace("for trial in 1 2 3 4", "for trial in 1 2")
        script = script.replace('-eq 10', '-ge 6')
        script = script[:script.index('python3 -I -B "$here/large.py"')]
        script = script.replace('sed \'s/iterations = 8192/iterations = 128/\' "$here/intervals.patch"',
                                'cat "$here/calls.patch"')
        script = script.replace("large.sha256", "calls.sha256")
        for file in [*DIGESTS(HERE / "calls.sha256"), "calls.sha256"]:
            (folder / file).write_bytes((HERE / file).read_bytes())
        (folder / "collect.sh").write_text(script)
        subprocess.run(["bash", folder / "collect.sh", probe, base, candidate, output, cpu], check=True, stdout=sys.stderr)


def report(root):
    cases = list(itertools.product(("10", "11"), ("generated", "reflection"),
                                   ("windows-1252", "us-ascii"), ("read-known", "read-chunked")))
    runs = [(case, side, trial, f"{side}-{'-'.join(case)}-{trial}") for case in cases for trial in (1, 2)
            for side in (("base", "candidate") if trial == 1 else ("candidate", "base"))]
    assert (root / "order").read_text().splitlines() == [name for _, _, _, name in runs]
    receipts = DIGESTS(root / "large-receipts.sha256")
    assert set(receipts) == {"host", "order", "inputs.sha256", "assemblies.sha256",
                             "base.identity", "candidate.identity"} | {name + ".log" for _, _, _, name in runs}
    for name, expected in receipts.items():
        assert hashlib.sha256((root / name).read_bytes()).hexdigest() == expected, name
    files = DIGESTS(root / "assemblies.sha256")
    output = csv.writer(sys.stdout, lineterminator="\n")
    output.writerow(["runtime", "mode", "charset", "operation", "phase", "trial", "min_B", "mean_B",
                     "no_gc", "no_gc_min_B", "no_gc_max_B", "no_gc_mean_B", "with_gc", "with_gc_mean_B",
                     "with_gen2", "excess_B_per_call"])
    for case, side, trial, name in runs:
        n, mode, charset, operation = case
        runtime = {"10": "10.0.8", "11": "11.0.1"}[n]
        header = (root / (name + ".log")).read_text().splitlines()
        assert header[0] == f"{runtime} 1 {operation} {charset} {mode} 1048576"
        for assembly in ("EncodingProbe", "System.Net.Http.Xml", "System.Text.Xml", "System.Text.Xml.Healthcare.Contracts"):
            path = f"{side}/bin/EncodingProbe/release_net{n}.0/{assembly}.dll"
            assert f"{assembly} {files[path].upper()}" in header[1:5]
        quiet, busy, gen2 = [], [], 0
        for row in csv.reader(header[5:]):
            size, g0, g1, g2, count = map(int, row)
            assert 0 < count <= 640 and size > 0 and min(g0, g1, g2) >= 0
            (busy if g0 or g1 or g2 else quiet).extend([size] * count)
            if g2:
                gen2 += count
        total = quiet + busy
        assert len(total) == 640 and quiet and busy
        mean = sum(total) / len(total)
        output.writerow([runtime, *case[1:], side, trial, min(total), round(mean, 3), len(quiet), min(quiet), max(quiet),
                         round(sum(quiet) / len(quiet), 3), len(busy), round(sum(busy) / len(busy), 3),
                         gen2, round(mean - min(total), 3)])


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Assertions required")
    if len(sys.argv) == 6:
        run(*sys.argv[1:])
        report(Path(sys.argv[4]))
    else:
        report(Path(sys.argv[1]))
