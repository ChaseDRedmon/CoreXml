"""Compare background GC on/off using the identical per-call probe assemblies."""
import csv
import hashlib
import itertools
import json
import os
from pathlib import Path
import runpy
import shutil
import subprocess
import sys

HERE = Path(__file__).resolve().parent
CALLS = runpy.run_path(str(HERE / "calls.py"))
SIDES = ("base", "candidate")
MODES = ("on", "off")
RUNTIMES = {"10": "10.0.8", "11": "11.0.1"}


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def path(side, n):
    return Path(side) / f"bin/EncodingProbe/release_net{n}.0"


def jobs():
    cases = itertools.product(RUNTIMES, ("generated", "reflection"),
                              ("windows-1252", "us-ascii"), ("read-known", "read-chunked"))
    for case in cases:
        for trial in (1, 2):
            for side in SIDES if trial == 1 else SIDES[::-1]:
                key = f"{side}-{'-'.join(case)}-{trial}"
                for mode in MODES if trial == 1 else MODES[::-1]:
                    yield mode, side, case, key


def config(source, n, mode):
    options = json.loads(source)
    assert options["runtimeOptions"]["tfm"] == "net" + n + ".0"
    properties = options["runtimeOptions"]["configProperties"]
    assert "System.GC.Concurrent" not in properties
    properties["System.GC.Concurrent"] = mode == "on"
    return json.dumps(options, indent=2) + "\n"


def collect(collector, original, out):
    out.mkdir()
    subprocess.run(["sha256sum", "--check", "--quiet", "diagnostics.sha256"], cwd=collector, check=True)
    subprocess.run(["sha256sum", "--check", "--quiet", "large-receipts.sha256",
                    "assemblies.sha256", "inputs.sha256"], cwd=original, check=True)
    shutil.copytree(collector / "Reader", out / "Reader")
    # This fixture returns a shorter final string than the one-value pressure probe.
    reader = out / "Reader/Program.cs"
    expected = 'k.Bytes >= 2_000_000 && k.Site.StartsWith("System.Text.Xml.XmlSerializer", StringComparison.Ordinal)'
    text = reader.read_text()
    assert text.count(expected) == 1
    reader.write_text(text.replace(expected, "k.Bytes >= 1_000_000"))
    subprocess.run(["dotnet", "build", "Reader", "-c", "Release"], cwd=out, check=True, stdout=sys.stderr)
    tool = out / "Reader/bin/Release/net11.0/Reader.dll"

    sdk, cpu = (original / "host").read_text().splitlines()
    assert sdk == subprocess.check_output(["dotnet", "--version"], text=True).strip()
    for mode in MODES:
        dest = out / mode
        dest.mkdir()
        for name in ("host", "inputs.sha256", "assemblies.sha256", "base.identity", "candidate.identity"):
            shutil.copy(original / name, dest)
        for n in RUNTIMES:
            files = {(original / path(side, n) / "EncodingProbe.runtimeconfig.json").read_text() for side in SIDES}
            assert len(files) == 1
            baseline = files.pop()
            (dest / (n + ".original")).write_text(baseline)
            (dest / (n + ".runtimeconfig.json")).write_text(config(baseline, n, mode))
    env = dict(os.environ, DOTNET_PROCESSOR_COUNT="1", DOTNET_gcServer="0", DOTNET_TieredCompilation="1",
               DOTNET_TieredPGO="1", DOTNET_TC_QuickJit="1", DOTNET_TC_QuickJitForLoops="0", DOTNET_ReadyToRun="1")

    def command(mode, side, case):
        n, binder, charset, operation = case
        return ["taskset", "-c", cpu, "dotnet", "exec", "--runtimeconfig", out / mode / (n + ".runtimeconfig.json"),
                original / path(side, n) / "EncodingProbe.dll", operation, charset, binder, "1048576"]

    for mode, side, case, key in jobs():
        dest = out / mode
        with (out / "order").open("a") as stream:
            print(mode, key, file=stream)
        with (dest / "order").open("a") as stream:
            print(key, file=stream)
        with (dest / (key + ".log")).open("x") as stream:
            subprocess.run(command(mode, side, case), stdout=stream, stderr=subprocess.STDOUT,
                           env=env, check=True, timeout=90)
    for mode in MODES:
        dest = out / mode
        files = ["host", "order", "inputs.sha256", "assemblies.sha256", "base.identity", "candidate.identity"]
        files.extend(sorted(f.name for f in dest.glob("*.log")))
        with (dest / "large-receipts.sha256").open("x") as stream:
            for file in files:
                print(sha(dest / file), file, sep="  ", file=stream)
        with (out / (mode + ".csv")).open("x") as stream:
            subprocess.run([sys.executable, "-I", "-B", HERE / "calls.py", dest], stdout=stream, check=True)

    # Separate EventPipe controls. No timings are taken from these processes.
    for n, side, mode in itertools.product(RUNTIMES, SIDES, MODES):
        key = n + "-" + side + "-" + mode
        trace = out / (key + ".nettrace")
        with (out / (key + ".log")).open("x") as stream:
            subprocess.run(["dotnet-trace", "collect", "--profile", "gc-verbose", "--show-child-io",
                            "--output", trace, "--", *command(mode, side, (n, "generated", "us-ascii", "read-known"))],
                           stdout=stream, stderr=subprocess.STDOUT, check=True, timeout=180, env=env)
        with (out / (key + ".json")).open("x") as stream:
            subprocess.run(["dotnet", tool, trace], stdout=stream, check=True)
    subprocess.run(["sha256sum", "--check", "--quiet", "assemblies.sha256", "inputs.sha256"], cwd=original, check=True)
    with (out / "traces.sha256").open("x") as stream:
        for file in sorted(out.iterdir()):
            if file.suffix in {".log", ".json", ".nettrace"}:
                print(sha(file), file.name, sep="  ", file=stream)


def trace_report(root, original):
    assert (root / "order").read_text().splitlines() == [mode + " " + key for mode, _, _, key in jobs()]
    for mode in MODES:
        dest = root / mode
        for name in ("host", "inputs.sha256", "assemblies.sha256", "base.identity", "candidate.identity", "order"):
            assert (dest / name).read_bytes() == (original / name).read_bytes()
        for n in RUNTIMES:
            text = (dest / (n + ".original")).read_text()
            assert text == (root / "on" / (n + ".original")).read_text()
            assert (dest / (n + ".runtimeconfig.json")).read_text() == config(text, n, mode)
    hashes = CALLS["DIGESTS"](original / "assemblies.sha256")
    traces = CALLS["DIGESTS"](root / "traces.sha256")
    assert len(traces) == 24
    table = csv.writer(sys.stdout, lineterminator="\n")
    table.writerow(["runtime", "phase", "concurrent", "gen2", "background", "large_string_ticks", "trace_sha256"])
    for n, side, mode in itertools.product(RUNTIMES, SIDES, MODES):
        key = n + "-" + side + "-" + mode
        for suffix in (".json", ".log"):
            assert sha(root / (key + suffix)) == traces[key + suffix]
        log = (root / (key + ".log")).read_text().splitlines()
        assert log[0] == RUNTIMES[n] + " 1 read-known us-ascii generated 1048576"
        for assembly in ("EncodingProbe", "System.Net.Http.Xml", "System.Text.Xml", "System.Text.Xml.Healthcare.Contracts"):
            dll = path(side, n) / (assembly + ".dll")
            assert assembly + " " + hashes[dll.as_posix()].upper() in log[1:5]
        assert sum(int(row[4]) for row in csv.reader(log[5:])) == 640
        data = json.loads((root / (key + ".json")).read_text())
        assert data["EventsLost"] == 0 and sum(row["Count"] for row in data["Reasons"]) == data["Collections"]
        full = [row for row in data["Reasons"] if row["Depth"] == 2]
        background = sum(row["Count"] for row in full if row["Kind"] == "BackgroundGC")
        assert full and (background > 0) == (mode == "on")
        strings = sum(row["Count"] for row in data["LargeTicks"]
                      if row["Type"] == "System.String" and row["Bytes"] >= 1_000_000)
        assert strings > 0
        table.writerow([RUNTIMES[n], side, mode, sum(row["Count"] for row in full), background,
                        strings, traces[key + ".nettrace"]])


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Assertions required")
    if len(sys.argv) == 4:
        collect(*map(Path, sys.argv[1:]))
    trace_report(Path(sys.argv[-1]), Path(sys.argv[-2]))
