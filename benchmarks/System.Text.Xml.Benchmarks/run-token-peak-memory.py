#!/usr/bin/env python3
"""Linux process-fresh incremental token read peak RSS observations (not managed heap peaks)."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import platform
import shutil
import signal
import statistics
import subprocess
import sys
import time

bench = Path(__file__).resolve().parent
repo = bench.parent.parent
profile = "process-fresh-incremental-token-read-v1"
fixtures = {
    40000: (4320037, 240003, "a27d68f4e6b79f4dcabea31bae5cae5cba4e165ef719d7d19c16a617c3a6bd33",
            "c7c46b8af2dde452664db293d202119a54a783790b44b41057994ef06b827297"),
    100000: (10800037, 600003, "b21e21218227de6f391ac5916b43714a7ffa11fd428a1cc8791193b83127704a",
             "b769a73c1da87ce6c6ca39745f65005492f4cde131aa94cb58d46f54ea550eea"),
}
settings = {"DOTNET_TieredCompilation": "1", "DOTNET_TieredPGO": "1", "DOTNET_TC_QuickJit": "1",
            "DOTNET_TC_QuickJitForLoops": "0", "DOTNET_ReadyToRun": "1"}


def git(*args):
    return subprocess.check_output(["git", "-C", str(repo), *args], text=True).strip()


def sha(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def write_json(path, value):
    with path.open("x") as f:
        json.dump(value, f, indent=2)
        f.write("\n")


def observe(command, sample, env):
    # Reap this direct .NET child exactly once with wait4. Do not call poll/wait
    # first (that would lose this child's rusage), or use cumulative RUSAGE_CHILDREN.
    write_json(sample / "command.json", command)
    start = time.monotonic()
    timed_out = False
    with (sample / "stdout.json").open("xb") as stdout, (sample / "stderr.log").open("xb") as stderr:
        with subprocess.Popen(command, cwd=repo, env=env, stdout=stdout, stderr=stderr) as child:
            try:
                while True:
                    pid, status, usage = os.wait4(child.pid, os.WNOHANG)
                    if pid:
                        break
                    if time.monotonic() - start >= 120:
                        timed_out = True
                        # Popen.kill() may poll/reap first. This is our unreaped
                        # direct child; keep its wait4 receipt even on timeout.
                        try:
                            os.kill(child.pid, signal.SIGKILL)
                        except ProcessLookupError:
                            pass
                        pid, status, usage = os.wait4(child.pid, 0)
                        break
                    time.sleep(.02)
                child.returncode = os.waitstatus_to_exitcode(status)
            except BaseException:
                if child.returncode is None:
                    child.kill()
                    child.wait()
                raise
            receipt = {"pid": pid, "exit": child.returncode, "timedOut": timed_out,
                       "peakRssKiB": usage.ru_maxrss, "elapsedSeconds": time.monotonic() - start}
    write_json(sample / "process.json", receipt)
    if timed_out or receipt["exit"] != 0 or receipt["peakRssKiB"] <= 0:
        raise SystemExit(f"Failed observation: {sample}")
    return receipt


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, required=True, help="new evidence directory outside checkout")
    parser.add_argument("--framework", choices=("net10.0", "net11.0"), default="net10.0")
    args = parser.parse_args()
    exe = bench / "bin/Release" / args.framework / "System.Text.Xml.Benchmarks.dll"
    if sys.platform != "linux" or not hasattr(os, "wait4"):
        parser.error("Linux wait4 is required.")
    output = args.output.resolve()
    if output.is_relative_to(repo) or os.environ.get("STX_BENCHMARK_PACKAGE_VERSION"):
        parser.error("Use a new directory outside the checkout and a source-mode Release build.")
    head, tree = git("rev-parse", "HEAD"), git("rev-parse", "HEAD^{tree}")
    if git("status", "--porcelain=v1"):
        raise SystemExit("Measure a committed, clean source tree.")
    dotnet = shutil.which("dotnet")
    if not dotnet:
        raise SystemExit("dotnet is required.")
    env = dict(os.environ, **settings)
    for key, value in settings.items():
        if env.get(key.replace("DOTNET_", "COMPlus_", 1), value) != value:
            raise SystemExit("Conflicting runtime setting: " + key)
    files = [exe, exe.parent / "System.Text.Xml.dll", exe.with_suffix(".deps.json"),
             exe.with_suffix(".runtimeconfig.json"),
             repo / "src/System.Text.Xml.SourceGeneration/bin/Release/net10.0/System.Text.Xml.SourceGeneration.dll"]
    generated = bench / "obj" / ("generated" if args.framework == "net10.0" else "generated-net11.0") / "Release"
    sources = sorted(generated.rglob("*.cs"))
    if not sources:
        raise SystemExit("Build Release with generated sources before measuring.")
    pins = {str(p): sha(p) for p in files + sources}
    output.mkdir(parents=True, mode=0o700)
    archive = output / "build"
    archive.mkdir()
    for path in files + sources:
        destination = archive / (path.name if path in files else Path("generated") / path.relative_to(generated))
        destination.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(path, destination)
        if sha(destination) != pins[str(path)]:
            raise SystemExit("Archive identity mismatch: " + str(path))
    write_json(output / "run.json", {"profile": profile, "head": head, "tree": tree, "clean": True, "targetFramework": args.framework,
        "cwd": str(repo), "launchesPerRouteSize": 3, "buildAndSourcePins": pins,
        "sdk": subprocess.check_output([dotnet, "--version"], cwd=repo, text=True).strip(),
        "dotnet": dotnet, "runtimeSettings": settings, "affinity": sorted(os.sched_getaffinity(0)),
        "platform": platform.uname()._asdict(), "python": sys.version,
        "metric": "wait4 ru_maxrss KiB; entire direct child lifetime including startup/JIT/receipt output",
        "fixtures": fixtures})
    wires = {}
    for items, (length, _, digest, _) in fixtures.items():
        wire = output / f"{items}.xml"
        command = [dotnet, str(exe), "--token-peak-prepare", str(items), str(wire)]
        write_json(output / f"prepare-{items}.command.json", command)
        with (output / f"prepare-{items}.log").open("xb") as log:
            subprocess.run(command, cwd=repo, env=env, stdout=log, stderr=subprocess.STDOUT,
                           check=True, timeout=120)
        if wire.stat().st_size != length or sha(wire) != digest:
            raise SystemExit("Fixture identity mismatch: " + str(wire))
        wire.chmod(0o400)
        wires[items] = wire

    cases = [(items, route) for items in fixtures for route in ("native", "public")]
    rows = []
    pids = set()
    for round_index in range(3):
        start = round_index % len(cases)
        for items, route in cases[start:] + cases[:start]:
            length, events, digest, event_digest = fixtures[items]
            wire = wires[items]
            if wire.stat().st_size != length or sha(wire) != digest:
                raise SystemExit("Fixture changed before observation.")
            sample = output / f"{round_index + 1:03d}-{items}-{route}"
            sample.mkdir()
            result = observe([dotnet, str(exe), "--token-peak", str(items), route, str(wire)], sample, env)
            row = json.loads((sample / "stdout.json").read_bytes())
            if not row["Framework"].startswith(f".NET {args.framework[3:]}."):
                raise SystemExit(f"Unexpected child runtime for {args.framework} in {sample}")
            if (row["Profile"] != profile or row["ProcessId"] != result["pid"] or result["pid"] in pids or
                row["Route"] != route or row["Items"] != items or row["WireBytes"] != length or row["Events"] != events or
                row["ExpectedWireSha256"].lower() != digest or row["ExpectedEventSha256"].lower() != event_digest or
                any(row[k] is not True for k in ("Valid", "Eof", "BorrowedReadOnly")) or
                wire.stat().st_size != length or sha(wire) != digest):
                raise SystemExit(f"Invalid child or fixture identity: {sample}")
            pids.add(result["pid"])
            loaded = {a["Name"]: a for a in row["AssembliesAfterOperation"]}
            assembly_pins = {name: sha(Path(a["Path"])) for name, a in loaded.items() if a["Mvid"]}
            if (assembly_pins.get("System.Text.Xml.Benchmarks") != pins[str(exe)] or
                (route == "public" and assembly_pins.get("System.Text.Xml") != pins[str(files[1])]) or
                (route == "native" and "System.Private.Xml" not in assembly_pins)):
                raise SystemExit(f"Unexpected assembly identity: {sample}")
            write_json(sample / "assembly-endpoint-pins.json", assembly_pins)
            rows.append({"round": round_index + 1, "items": items, "route": route, **result})
    if (git("rev-parse", "HEAD") != head or git("status", "--porcelain=v1") or
        pins != {str(p): sha(p) for p in files + sorted(generated.rglob("*.cs"))}):
        raise SystemExit("Source or binary identity changed during measurements.")
    summary = []
    for items, route in cases:
        samples = [r["peakRssKiB"] for r in rows if r["items"] == items and r["route"] == route]
        summary.append({"items": items, "route": route, "samplesKiB": samples,
                        "medianKiB": statistics.median(samples), "minKiB": min(samples), "maxKiB": max(samples)})
    write_json(output / "complete.json", {"head": head, "observations": rows, "summary": summary})
    print(f"Recorded {len(rows)} validated process peak RSS observations in {output}")


if __name__ == "__main__":
    main()
