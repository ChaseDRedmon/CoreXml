#!/usr/bin/env python3
"""Launch independent process-fresh nested first-operation samples; preserve raw receipts."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys

fixtures = {
    10: (908, "d60da6847725b6662aae78d9cbfc350b617f339eeba3496794603ca0a07efeca"),
    256: (19814, "38f678680739add52851c2bcb43b319e0a95bacdf7fb558e9bba6f448e2337eb"),
}
routes = [(items, f"{backend}-{op}") for items in fixtures for op in ("write", "read")
          for backend in ("native", "reflection", "default", "metadata")]
bench = Path(__file__).resolve().parent
repo = bench.parent.parent


def git(*args):
    return subprocess.check_output(["git", "-C", str(repo), *args], text=True).strip()


def sha(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", required=True, type=Path, help="new evidence directory outside the checkout")
    parser.add_argument("--launches", type=int, default=3, help="fresh processes per size/route")
    parser.add_argument("--framework", choices=("net10.0", "net11.0"), default="net10.0")
    args = parser.parse_args()
    exe = bench / "bin/Release" / args.framework / "System.Text.Xml.Benchmarks.dll"
    if args.launches <= 0:
        parser.error("launches must be positive")
    output = args.output.resolve()
    if output.is_relative_to(repo):
        parser.error("output must be outside the checkout")
    if os.environ.get("STX_BENCHMARK_PACKAGE_VERSION"):
        parser.error("This cold runner requires a source-mode Release build.")
    dotnet = Path(shutil.which("dotnet") or "").resolve()
    if not dotnet.is_file():
        raise SystemExit("dotnet executable not found.")
    dotnet_pin = sha(dotnet)
    head = git("rev-parse", "HEAD")
    if git("status", "--porcelain=v1"):
        raise SystemExit("Measure a committed, clean source tree.")
    files = [exe, exe.parent / "System.Text.Xml.dll",
             repo / "src/System.Text.Xml.SourceGeneration/bin/Release/net10.0/System.Text.Xml.SourceGeneration.dll"]
    pins = {str(p): sha(p) for p in files}
    generated = bench / "obj" / ("generated" if args.framework == "net10.0" else "generated-net11.0") / "Release"
    sources = sorted(generated.rglob("*.cs"))
    if not sources:
        raise SystemExit("Build the Release benchmark with generated sources before measuring.")
    source_pins = {str(p): sha(p) for p in sources}
    output.mkdir(parents=True)
    archive = output / "build"
    archive.mkdir()
    for path in files + sources:
        destination = archive / (path.name if path in files else Path("generated") / path.relative_to(generated))
        destination.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(path, destination)
        if sha(destination) != (pins | source_pins)[str(path)]:
            raise SystemExit(f"Archive identity mismatch: {path}")
    metadata = {"profile": "process-fresh-nested-first-operation-v1", "head": head,
                "targetFramework": args.framework, "tree": git("rev-parse", "HEAD^{tree}"), "clean": True, "cwd": str(repo),
                "launchesPerRoute": args.launches, "buildPins": pins, "generatedSourcePins": source_pins,
                "sdk": subprocess.check_output([str(dotnet), "--version"], cwd=repo, text=True).strip(),
                "dotnet": {"path": str(dotnet), "sha256": dotnet_pin},
                "affinity": sorted(os.sched_getaffinity(0)) if hasattr(os, "sched_getaffinity") else None,
                "python": sys.version, "fixtures": fixtures}
    (output / "run.json").write_text(json.dumps(metadata, indent=2) + "\n")
    process_ids = set()
    # Rotate route order between rounds. Each fresh child invokes one first operation.
    for round_index in range(args.launches):
        start = round_index % len(routes)
        for items, route in routes[start:] + routes[:start]:
            wire_bytes, wire_sha256 = fixtures[items]
            sample = output / f"{round_index + 1:03d}-{items}-{route}"
            sample.mkdir()
            command = [str(dotnet), str(exe), "--cold-nested", route, str(items)]
            (sample / "command.json").write_text(json.dumps(command) + "\n")
            with (sample / "stdout.json").open("xb") as stdout, (sample / "stderr.log").open("xb") as stderr:
                with subprocess.Popen(command, cwd=repo, stdout=stdout, stderr=stderr) as child:
                    child_pid = child.pid
                    try:
                        rc = child.wait(timeout=180)
                    except subprocess.TimeoutExpired:
                        child.kill()
                        child.wait()
                        (sample / "exit").write_text("timeout\n")
                        raise
            (sample / "pid").write_text(f"{child_pid}\n")
            (sample / "exit").write_text(f"{rc}\n")
            if rc != 0:
                raise SystemExit(f"Failed: {sample} ({rc})")
            row = json.loads((sample / "stdout.json").read_bytes())
            if not row["Framework"].startswith(f".NET {args.framework[3:]}."):
                raise SystemExit(f"Unexpected child runtime for {args.framework} in {sample}")
            if (row["Profile"] != metadata["profile"] or row["Route"] != route or row["Valid"] is not True or
                    row["WireBytes"] != wire_bytes or row["WireSha256"].lower() != wire_sha256 or row["Items"] != items or
                    row["ProcessId"] != child_pid or row["ProcessId"] in process_ids or
                    row["ElapsedTicks"] <= 0 or row["StopwatchFrequency"] <= 0 or row["CallingThreadAllocatedBytes"] < 0):
                raise SystemExit(f"Invalid receipt: {sample}")
            process_ids.add(row["ProcessId"])
            loaded = {a["Name"]: a for a in row["AssembliesAfterOperation"]}
            if ("System.Private.CoreLib" not in loaded or loaded["System.Text.Xml.Benchmarks"]["Sha256"].lower() != pins[str(exe)] or
                    (not route.startswith("native-") and loaded["System.Text.Xml"]["Sha256"].lower() != pins[str(files[1])])):
                raise SystemExit(f"Unexpected loaded assembly: {sample}")
            for assembly in loaded.values():
                if not assembly["Mvid"] or sha(Path(assembly["Path"])) != assembly["Sha256"].lower():
                    raise SystemExit(f"Assembly identity mismatch: {sample}")
            if route.startswith("native-") and "System.Private.Xml" not in loaded:
                raise SystemExit(f"Missing genuine native XML assembly: {sample}")
    if (sha(dotnet) != dotnet_pin or git("rev-parse", "HEAD") != head or git("status", "--porcelain=v1") or
            pins != {str(p): sha(p) for p in files} or source_pins != {str(p): sha(p) for p in generated.rglob("*.cs")}):
        raise SystemExit("Source or binary identity changed during run.")
    (output / "complete.json").write_text(json.dumps({"samples": args.launches * len(routes), "uniqueProcessIds": len(process_ids), "head": head}) + "\n")
    print(f"Recorded {args.launches * len(routes)} validated first-operation samples in {output}")


if __name__ == "__main__":
    main()
