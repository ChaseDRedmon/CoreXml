"""Replay the direct 1 MiB pressure probe, rotating the three readers and alternating GC configuration."""
import csv
from itertools import product
import json
from math import isfinite
import os
import re
from pathlib import Path
from statistics import median
import subprocess
import sys

VERSIONS = {"10": "10.0.8", "11": "11.0.1"}
ORDERS = ["ABC", "CBA", "BCA", "ACB", "CAB", "BAC"]
ROLES = {"A": "tail", "B": "reuse", "C": "quota"}
MODULES = {"Control", "WebProbe", "System.Text.Xml", "System.Text.Xml.AspNetCore"}


def directory(n):
    return Path("build/bin/Control") / f"release_net{n}.0"


def schedule():
    for n, shape, binder in product(VERSIONS, ("plain", "partial"), ("reflection", "generated")):
        for trial, order in enumerate(ORDERS, 1):
            for index, code in enumerate(order):
                for gc in ("on", "off") if (trial + index) % 2 else ("off", "on"):
                    yield n, shape, binder, trial, ROLES[code], gc


def options(text, n, setting):
    runtime = json.loads(text)
    assert runtime["runtimeOptions"]["tfm"] == f"net{n}.0"
    settings = runtime["runtimeOptions"]["configProperties"]
    assert settings["System.GC.Server"] is False and "System.GC.Concurrent" not in settings
    settings["System.GC.Concurrent"] = setting == "on"
    return json.dumps(runtime, indent=2) + "\n"


def verify(path, manifest):
    subprocess.run(["sha256sum", "--check", "--quiet", manifest], cwd=path, check=True)


def identities(data):
    ids = {key: value.splitlines() for key, value in data["identities"].items()}
    assert ids["tail"] == ["69831fa4d89858d38921e52ac1b9b2a01139c6e0", "b4b55f9c174143b8051d62e49776272d8200d8ae"]
    assert ids["reuse"] == ["5ea739bf6797405f8a79d830f73c1d3ca0bb84a5", "25f62ae12caac6604ae6b6e1c86702ee2a4e6066"]
    assert set(ids) == set(data["assemblies"]) == set(ROLES.values())
    assert all(len(pair) == 2 and all(re.fullmatch("[0-9a-f]{40}", key) for key in pair) for pair in ids.values())
    assert all(len({row[i] for row in ids.values()}) == 3 for i in (0, 1))
    expected = {}
    for role in ROLES.values():
        hashes = {file:digest for digest, file in (line.split() for line in data["assemblies"][role].splitlines())}
        assert len(hashes) == 8
        for n in VERSIONS:
            expected[role, n] = {name:hashes[str(directory(n) / (name + ".dll"))] for name in MODULES}
    for n in VERSIONS:
        assert len({expected[role, n]["System.Text.Xml"] for role in ROLES.values()}) == 3
    return expected


def collect(segments, previous, latest, out):
    verify(segments, "pressure.sha256")
    for root in [previous, latest]:
        verify(root, "roots.sha256")
        subprocess.run([sys.executable, "-I", "-B", segments / "pressure.py", root], check=True, stdout=subprocess.DEVNULL)
    out.mkdir()
    assert (previous / "version.txt").read_bytes() == (latest / "version.txt").read_bytes()
    assert (previous / "base/identity.txt").read_bytes() == (latest / "base/identity.txt").read_bytes()
    sdk, cpu = (previous / "version.txt").read_text().splitlines()
    assert subprocess.check_output(["dotnet", "--version"], text=True).strip() == sdk
    folders = {"tail": previous / "base", "reuse": previous / "candidate", "quota": latest / "candidate"}
    receipts = dict(sdk=sdk, cpu=cpu, identities={}, assemblies={}, configs={}, originals={}, runs=[])
    for role, path in folders.items():
        verify(path, "assemblies.sha256")
        verify(path, "inputs.sha256")
        for name in ("Program.cs", "Control.csproj"):
            assert (path / "Control" / name).read_bytes() == (segments / "Control" / name).read_bytes()
        assert (path / "inputs.sha256").read_bytes() == (folders["tail"] / "inputs.sha256").read_bytes()
        receipts["identities"][role] = (path / "identity.txt").read_text()
        receipts["assemblies"][role] = (path / "assemblies.sha256").read_text()
    identities(receipts)
    for n in VERSIONS:
        original, = {(path / directory(n) / "Control.runtimeconfig.json").read_text() for path in folders.values()}
        receipts["originals"][n] = original
        for gc in ("on", "off"):
            key = f"{n}-{gc}.runtimeconfig.json"
            receipts["configs"][key] = options(original, n, gc)
            (out / key).write_text(receipts["configs"][key])
    env = dict(os.environ, DOTNET_PROCESSOR_COUNT="1", DOTNET_GCHeapHardLimit="4000000", DOTNET_gcServer="0",
               DOTNET_TieredPGO="1", DOTNET_TieredCompilation="1", DOTNET_TC_QuickJit="1",
               DOTNET_TC_QuickJitForLoops="0", DOTNET_ReadyToRun="1")
    for pos, (n, shape, mode, trial, role, gc) in enumerate(schedule()):
        tag = f"{pos:03}-{n}-{shape}-{mode}-{trial}-{role}-{gc}"
        config = out / f"{n}-{gc}.runtimeconfig.json"
        dll = folders[role] / directory(n) / "Control.dll"
        with (out / (tag + ".csv")).open("x") as data, (out / (tag + ".log")).open("x") as log:
            subprocess.run(["taskset", "-c", cpu, "dotnet", "exec", "--runtimeconfig", config, dll, mode, shape],
                           env=env, timeout=90, stdout=data, stderr=log, check=True)
        receipts["runs"].append(dict(tag=tag, csv=(out / (tag + ".csv")).read_text(),
                                     log=(out / (tag + ".log")).read_text()))
        if (pos + 1) % 36 == 0:
            print("Completed", pos + 1, "processes", file=sys.stderr, flush=True)
    for key, text in receipts["configs"].items():
        assert (out / key).read_text() == text
    for path in folders.values():
        verify(path, "assemblies.sha256")
    with (out / "quotas.json").open("x") as file:
        json.dump(receipts, file, indent=2)
        file.write("\n")


def report(data):
    assert data["sdk"] == "11.0.101" and data["cpu"].isdigit()
    assert len(data["runs"]) == 288 and set(data["identities"]) == set(ROLES.values())
    expected = identities(data)
    grouped = {}
    for pos, (n, shape, mode, trial, role, gc) in enumerate(schedule()):
        record = data["runs"][pos]
        assert record["tag"] == f"{pos:03}-{n}-{shape}-{mode}-{trial}-{role}-{gc}"
        config = data["configs"][f"{n}-{gc}.runtimeconfig.json"]
        assert config == options(data["originals"][n], n, gc)
        loaded = [line.split() for line in record["log"].splitlines()]
        assert len(loaded) == 4 and {k:v.lower() for k, v in loaded} == expected[role, n]
        rows = list(csv.DictReader(record["csv"].splitlines()))
        assert len(rows) == 6
        for i, row in enumerate(rows, -1):
            assert (row["runtime"], row["workload"], row["mode"]) == (VERSIONS[n], shape, mode)
            assert int(row["interval"]) == i and int(row["ops"]) == (1 if i == -1 else 256)
            assert all(isfinite(float(row[k])) and float(row[k]) >= 0 for k in
                       ("managed_B_op", "us_op", "gen0", "gen1", "gen2", "pause_ms", "heap_B", "fragmented_B", "committed_B"))
            assert 0 < float(row["managed_B_op"]) and float(row["us_op"]) > 0
            assert int(row["fragmented_B"]) <= int(row["heap_B"])
        grouped.setdefault((n, shape, mode, gc, role), []).append(rows)
    assert len(grouped) == 48
    table = csv.writer(sys.stdout, lineterminator="\n")
    table.writerow(["runtime", "workload", "binder", "concurrent", "stage", "calls", "first_large_B",
                    "median_B_op", "median_us_op", "min_process_us_op", "max_process_us_op", "gen0", "gen1", "gen2",
                    "pause_us_op", "mean_us_op", "faster_pairs_vs_reuse", "faster_pairs_vs_tail"])
    for (n, shape, mode, gc, role), processes in sorted(grouped.items()):
        assert len(processes) == 6

        def estimates(label, key):
            return [median(float(row[key]) for row in proc[1:]) for proc in grouped[n, shape, mode, gc, label]]

        first = median(float(p[0]["managed_B_op"]) for p in processes)
        time = estimates(role, "us_op")
        values = [row for p in processes for row in p[1:]]
        collections = [sum(int(row[g]) for row in values) for g in ("gen0", "gen1", "gen2")]
        pause = sum(float(row["pause_ms"]) for row in values) * 1000 / 7680
        faster = [sum(x < y for x, y in zip(time, estimates(label, "us_op"))) if label != role else ""
                  for label in ("reuse", "tail")]
        table.writerow([VERSIONS[n], shape, mode, gc, role, 7680, first, round(median(estimates(role, "managed_B_op")), 4),
                        round(median(time), 4), min(time), max(time), *collections, round(pause, 3),
                        round(sum(float(r["us_op"]) for r in values) / 30, 3), *faster])


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Assertions required")
    if len(sys.argv) == 5:
        collect(*(Path(p).resolve() for p in sys.argv[1:]))
        source = Path(sys.argv[4]) / "quotas.json"
    else:
        source = Path(sys.argv[1])
    report(json.loads(source.read_text()))
