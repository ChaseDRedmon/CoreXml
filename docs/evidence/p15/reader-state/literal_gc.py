"""Isolate background GC on identical binaries in the 1 MiB known-length UTF-8 study."""
import csv
import json
import math
import os
from pathlib import Path
import runpy
from statistics import median
import subprocess
import sys

KNOWN = runpy.run_path(str(Path(__file__).with_name("known.py")))


def jobs():
    for n, mode, size, trial, stage in KNOWN["schedule"](True):
        if size == "1048576" and trial <= 6:
            for concurrent in (("on", "off") if trial % 2 else ("off", "on")):
                yield n, mode, trial, stage, concurrent


def config(original, n, gc):
    data = json.loads(original)
    assert data["runtimeOptions"]["tfm"] == f"net{n}.0"
    settings = data["runtimeOptions"]["configProperties"]
    assert not settings.get("System.GC.Server") and "System.GC.Concurrent" not in settings
    settings["System.GC.Server"] = False
    settings["System.GC.Concurrent"] = gc == "on"
    return json.dumps(data, indent=2) + "\n"


def collect(prior, parent, out):
    out.mkdir()
    env = dict(os.environ, DOTNET_PROCESSOR_COUNT="1", DOTNET_gcServer="0", DOTNET_TieredCompilation="1",
               DOTNET_TieredPGO="1", DOTNET_TC_QuickJit="1", DOTNET_TC_QuickJitForLoops="0", DOTNET_ReadyToRun="1")
    assert prior["assemblies"] == KNOWN["binaries"](parent, KNOWN["ALL"])
    raw = dict(originals={}, configs={}, processes=[])
    for n in KNOWN["VERSIONS"]:
        original, = {(KNOWN["bin_dir"](parent, side, n) / "EncodingProbe.runtimeconfig.json").read_text()
                     for side in KNOWN["ALL"]}
        raw["originals"][n] = original
        for gc in ("on", "off"):
            key = f"{n}-{gc}.json"
            raw["configs"][key] = config(original, n, gc)
            (out / key).write_text(raw["configs"][key])
    for n, mode, trial, side, gc in jobs():
        key = f"{n}-{gc}.json"
        tag = f"{n}-{mode}-{trial}-{side}-{gc}"
        dll = KNOWN["bin_dir"](parent, side, n) / "EncodingProbe.dll"
        assert (out / key).read_text() == raw["configs"][key]
        with (out / (tag + ".log")).open("x") as f:
            subprocess.run(["taskset", "-c", prior["cpu"], "dotnet", "exec", "--runtimeconfig", out / key, dll,
                            "read-known", "utf-8", mode, "1048576"], env=env, check=True,
                           stdout=f, stderr=subprocess.STDOUT, timeout=90)
        raw["processes"].append(dict(tag=tag, log=(out / (tag + ".log")).read_text()))
    assert prior["assemblies"] == KNOWN["binaries"](parent, KNOWN["ALL"])
    with (out / "literal_gc.json").open("x") as f:
        json.dump(raw, f, indent=2)
        f.write("\n")
    return raw


def report(prior, raw):
    assert prior["cpu"] == "2" and prior["sdk"] == "11.0.101"
    assert len(raw["processes"]) == 144 and len(raw["configs"]) == 4
    groups = {}
    for process, (n, mode, trial, side, gc) in zip(raw["processes"], jobs(), strict=True):
        assert raw["configs"][f"{n}-{gc}.json"] == config(raw["originals"][n], n, gc)
        assert process["tag"] == f"{n}-{mode}-{trial}-{side}-{gc}"
        lines = process["log"].splitlines()
        runtime = KNOWN["VERSIONS"][n]
        assert len(lines) == 10 and lines[0] == f"{runtime} 1 read-known utf-8 {mode} 1048576"
        for lib in KNOWN["MODULES"]:
            assert lib + " " + prior["assemblies"][f"{side}-{n}-{lib}"].upper() in lines[1:5]
        rows = list(csv.reader(lines[5:]))
        for i, row in enumerate(rows):
            assert len(row) == 16 and row[:8] == [runtime, "read-known", mode, "1048576", "utf-8", "1048576", str(i), "256"]
            assert all(math.isfinite(float(x)) and float(x) > 0 for x in row[8:10])
            assert all(int(v) >= 0 for v in row[12:])
        groups.setdefault((runtime, mode, gc, side), []).append(rows)
    assert len(groups) == 24
    csv_out = csv.writer(sys.stdout, lineterminator="\n")
    csv_out.writerow(["runtime", "mode", "concurrent", "stage", "ops", "min_B_op", "median_B_op",
                      "max_B_op", "median_us_op", "gen0", "gen1", "gen2"])
    for (runtime, mode, gc, side), processes in sorted(groups.items()):
        assert len(processes) == 6
        all_rows = [r for rows in processes for r in rows]
        amounts = [float(row[8]) for row in all_rows]
        sizes = [median(float(row[8]) for row in rows) for rows in processes]
        times = [median(float(row[9]) for row in rows) for rows in processes]
        totals = [sum(int(row[i]) for row in all_rows) for i in (12, 13, 14)]
        stage = dict(base="bulk", candidate="quota", literal="literal")[side]
        csv_out.writerow([runtime, mode, gc, stage, 7680, min(amounts), round(median(sizes), 4), max(amounts),
                          round(median(times), 4), *totals])


if __name__ == "__main__":
    if not __debug__ or len(sys.argv) != 3:
        raise SystemExit("Supply literal.json and the archived literal_gc.json or a new output directory")
    primary, results = (Path(arg).resolve() for arg in sys.argv[1:])
    study = json.loads(primary.read_text())
    controls = json.loads(results.read_text()) if results.is_file() else collect(study, primary.parent, results)
    report(study, controls)
