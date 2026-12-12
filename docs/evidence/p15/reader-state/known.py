"""Repeat short known-length UTF-8 controls with balanced order and longer intervals."""
import csv
import hashlib
import itertools
import json
import math
import os
from pathlib import Path
import re
import shutil
from statistics import median
import subprocess
import sys

HERE = Path(__file__).resolve().parent
BASE = "2700259e03b7e5249808c1904925bc8e0b1df56d"
BASE_TREE = "ff9c641ba9387dce73ae5c1cdb8df4e5612e208c"
LEASE = "5ea739bf6797405f8a79d830f73c1d3ca0bb84a5"
PATCH = "502b1c5a3d919f5d282c1b13a3ffe8e20602708ebdcf861c7670ce3832927973"
INPUTS = {"EncodingProbe.csproj": "b8fbe32270dfe5bfb9e0f1c9a36607aa0e8311b6e0d65b82e8e9fa9aebc54240",
          "Program.cs": "bb11f783c874f669cd87acac197fb8d79fb83f6f2ecee369e583877407ae9788"}
VERSIONS = {"10": "10.0.8", "11": "11.0.1"}
MODULES = ("EncodingProbe", "System.Net.Http.Xml", "System.Text.Xml", "System.Text.Xml.Healthcare.Contracts")
SAMPLES = {"4096": 32768, "1048576": 256}
SIDES = ("base", "candidate")


ALL = (*SIDES, "literal")
ORDERS = ["ABC", "CBA", "BCA", "ACB", "CAB", "BAC"] * 2


def schedule(extended=False):
    for n, mode, size in itertools.product(VERSIONS, ("generated", "reflection"), SAMPLES):
        for trial in range(1, 13):
            order = SIDES if trial % 2 else SIDES[::-1]
            if extended:
                order = tuple(ALL[ord(ch) - ord("A")] for ch in ORDERS[trial - 1])
            for phase in order:
                yield n, mode, size, trial, phase


def source_id(folder):
    assert not subprocess.check_output(["git", "status", "--porcelain"], cwd=folder)
    return subprocess.check_output(["git", "rev-parse", "HEAD", "HEAD^{tree}"], cwd=folder, text=True).splitlines()


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def build_inputs(folder, root):
    subprocess.run(["sha256sum", "-c", "--quiet", "probe.sha256"], cwd=folder, check=True)
    shutil.copytree(folder / "Probe", root / "Probe")
    patch = (HERE / "intervals.patch").read_text()
    assert patch.count("const int iterations = 8192;") == 1
    patch = patch.replace("const int iterations = 8192;", "int iterations = size == 4096 ? 32768 : 256;")
    subprocess.run(["patch", "-s", "--batch", "--fuzz=0", "-p0"], cwd=root, input=patch, text=True, check=True)
    return {f.name: sha(f) for f in sorted((root / "Probe").iterdir())}


def bin_dir(root, name, n):
    return root / name / "bin" / "EncodingProbe" / f"release_net{n}.0"


def binaries(root, sides):
    hashes = {}
    for phase in sides:
        for n in VERSIONS:
            path = bin_dir(root, phase, n)
            for lib in MODULES:
                digest = sha(path / (lib + ".dll"))
                if lib in ("System.Text.Xml", "System.Net.Http.Xml"):
                    assert digest == sha(path.parents[1] / lib / path.name / (lib + ".dll"))
                hashes[f"{phase}-{n}-{lib}"] = digest
    return hashes


def collect(probe, base, current, root, cpu, quota, literal=None, final=None):
    root.mkdir()
    inputs = build_inputs(probe, root)
    sdk = subprocess.check_output(["dotnet", "--version"], text=True).strip()
    assert sdk == "11.0.101" and cpu.isdecimal()
    sources = {k: source_id(path) for k, path in zip(SIDES, [base, current])}
    assert sources == {"base": [BASE, BASE_TREE], "candidate": quota} and inputs == INPUTS
    assert subprocess.check_output(["git", "rev-parse", "HEAD^"], cwd=current, text=True).strip() == LEASE
    patch = subprocess.check_output(["git", "diff", "--no-ext-diff", "--no-textconv", "--binary", LEASE, "HEAD"], cwd=current)
    assert hashlib.sha256(patch).hexdigest() == PATCH
    work = {"base": base, "candidate": current}
    if literal:
        assert source_id(literal) == final
        assert subprocess.check_output(["git", "rev-parse", "HEAD^"], cwd=literal, text=True).strip() == quota[0]
        sources["literal"] = final
        work["literal"] = literal
    for name, path in work.items():
        with (root / (name + ".build")).open("x") as log:
            subprocess.run(["dotnet", "build", "Probe", "-m:3", "-c", "Release", "--artifacts-path", root / name,
                            "-p:Source=" + str(path)], cwd=root, stdout=log, stderr=subprocess.STDOUT, check=True)
    hashes = binaries(root, work)
    env = dict(os.environ, DOTNET_PROCESSOR_COUNT="1", DOTNET_gcServer="0", DOTNET_TieredCompilation="1",
               DOTNET_TieredPGO="1", DOTNET_TC_QuickJit="1", DOTNET_TC_QuickJitForLoops="0", DOTNET_ReadyToRun="1")
    runs = []
    for n, mode, size, trial, phase in schedule(bool(literal)):
        tag = f"{n}-{mode}-{size}-{trial}-{phase}"
        path = root / (tag + ".log")
        dll = bin_dir(root, phase, n) / "EncodingProbe.dll"
        with path.open("x") as f:
            subprocess.run(["taskset", "-c", cpu, "dotnet", dll, "read-known", "utf-8", mode, size], cwd=root,
                           env=env, check=True, stdout=f, stderr=subprocess.STDOUT, timeout=90)
        runs.append(dict(tag=tag, log=path.read_text()))
        if len(runs) % 24 == 0:
            print(len(runs), "processes completed", file=sys.stderr, flush=True)
    assert sources == {name: source_id(path) for name, path in work.items()}
    assert hashes == binaries(root, work)
    result = dict(inputs=inputs, sources=sources, cpu=cpu, sdk=sdk, assemblies=hashes, runs=runs)
    with (root / ("literal.json" if literal else "known.json")).open("x") as f:
        json.dump(result, f, indent=2)
        f.write("\n")
    return result


def report(data, quota, final=None):
    sources = {"base": [BASE, BASE_TREE], "candidate": quota}
    if final:
        sources["literal"] = final
    assert data["sources"] == sources
    assert data["inputs"] == INPUTS
    assert data["sdk"] == "11.0.101" and data["cpu"].isdecimal()
    assert len(data["assemblies"]) == 8 * len(sources)
    for n in VERSIONS:
        assert len({data["assemblies"][f"{name}-{n}-System.Text.Xml"] for name in sources}) == len(sources)
    assert all(re.fullmatch("[0-9a-f]{64}", v) for v in data["assemblies"].values())
    groups = {}
    for run, (n, mode, size, trial, phase) in zip(data["runs"], schedule(bool(final)), strict=True):
        assert run["tag"] == f"{n}-{mode}-{size}-{trial}-{phase}"
        lines = run["log"].splitlines()
        assert lines[0] == f"{VERSIONS[n]} 1 read-known utf-8 {mode} {size}" and len(lines) == 10
        for lib in MODULES:
            assert lib + " " + data["assemblies"][f"{phase}-{n}-{lib}"].upper() in lines[1:5]
        rows = list(csv.reader(lines[5:]))
        for i, r in enumerate(rows):
            assert len(r) == 16 and r[:8] == [VERSIONS[n], "read-known", mode, size, "utf-8", size,
                                             str(i), str(SAMPLES[size])]
            assert all(math.isfinite(float(x)) and float(x) > 0 for x in r[8:10])
            assert all(int(x) >= 0 for x in r[12:16])
        groups.setdefault((VERSIONS[n], mode, size), {}).setdefault(phase, []).append(rows)
    assert len(groups) == 8
    out = csv.writer(sys.stdout, lineterminator="\n")
    if final:
        header = ["runtime", "mode", "bytes", "calls_per_side"]
        for unit in ("B_op", "us_op", "gen0", "gen1", "gen2"):
            header.extend(stage + "_" + unit for stage in ("bulk", "quota", "literal"))
        for baseline in ("bulk", "quota"):
            header.extend(baseline + "_" + x for x in ("paired_us_pct", "min_us_pct", "max_us_pct", "faster_of_12"))
        out.writerow(header)
    else:
        out.writerow(["runtime", "mode", "bytes", "calls_per_side", "base_B_op", "candidate_B_op",
                      "base_us_op", "candidate_us_op", "paired_us_pct", "min_us_pct", "max_us_pct", "faster_of_12",
                      "base_gen0", "base_gen1", "base_gen2", "candidate_gen0", "candidate_gen1", "candidate_gen2"])
    for (runtime, mode, size), cases in sorted(groups.items()):
        def stats(phase, index):
            assert len(cases[phase]) == 12
            return [median(float(r[index]) for r in probe) for probe in cases[phase]]

        def change(a, b):
            ratios = [(y / x - 1) * 100 for x, y in zip(stats(a, 9), stats(b, 9), strict=True)]
            return [round(median(ratios), 4), round(min(ratios), 4), round(max(ratios), 4), sum(x < 0 for x in ratios)]

        if final:
            fields = [round(median(stats(k, index)), 4) for index in (8, 9) for k in ALL]
            gc = [sum(int(r[i]) for probe in cases[k] for r in probe) for i in (12, 13, 14) for k in ALL]
            out.writerow([runtime, mode, size, 60 * SAMPLES[size], *fields, *gc,
                          *change("base", "literal"), *change("candidate", "literal")])
            continue
        fields = [round(median(stats(k, index)), 4) for index in (8, 9) for k in SIDES]
        collections = [sum(int(r[i]) for probe in cases[k] for r in probe) for k in SIDES for i in (12, 13, 14)]
        out.writerow([runtime, mode, size, 60 * SAMPLES[size], *fields, *change("base", "candidate"), *collections])


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Assertions required")
    if len(sys.argv) not in (4, 6, 8, 11):
        raise SystemExit("Supply an archive or the collection paths and CPU, then quota and optional literal identities")
    measure = len(sys.argv) in (8, 11)
    expected = sys.argv[6:8] if measure else sys.argv[2:4]
    final = sys.argv[-2:] if len(sys.argv) in (6, 11) else None
    for pair in (expected, final):
        if pair:
            assert all(re.fullmatch("[a-f0-9]{40}", h) for h in pair) and pair[0] not in (BASE, LEASE)
    if final:
        assert final[0] != expected[0] and final[1] != expected[1]
    if measure:
        folder = Path(sys.argv[8]).resolve() if final else None
        data = collect(*(Path(x).resolve() for x in sys.argv[1:5]), sys.argv[5], expected, folder, final)
    else:
        data = json.loads(Path(sys.argv[1]).read_text())
    report(data, expected, final)
