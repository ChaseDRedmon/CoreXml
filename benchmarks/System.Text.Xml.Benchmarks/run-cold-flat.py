#!/usr/bin/env python3
"""Launch each process-fresh flat route exactly once per sample; preserve raw receipts."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys

routes = [f"{backend}-{op}" for op in ("write", "read")
          for backend in ("native", "reflection", "default", "metadata")]
wire = "<Flat><Id>42</Id><Name>Ω &amp; Co</Name><Active>true</Active></Flat>".encode()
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
    parser.add_argument("--launches", type=int, default=5, help="fresh processes per route")
    parser.add_argument("--framework", choices=("net10.0", "net11.0"), default="net10.0")
    args = parser.parse_args()
    exe = bench / "bin/Release" / args.framework / "System.Text.Xml.Benchmarks.dll"
    if os.environ.get("STX_BENCHMARK_PACKAGE_VERSION"):
        parser.error("This cold runner requires a source-mode Release build.")
    if args.launches <= 0:
        parser.error("launches must be positive")
    output = args.output.resolve()
    if output.is_relative_to(repo):
        parser.error("output must be outside the checkout")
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
    metadata = {"profile": "process-fresh-flat-first-operation-v1", "head": head,
                "targetFramework": args.framework, "tree": git("rev-parse", "HEAD^{tree}"), "clean": True, "cwd": str(repo),
                "launchesPerRoute": args.launches, "buildPins": pins, "generatedSourcePins": source_pins,
                "sdk": subprocess.check_output(["dotnet", "--version"], cwd=repo, text=True).strip(),
                "affinity": sorted(os.sched_getaffinity(0)) if hasattr(os, "sched_getaffinity") else None,
                "python": sys.version, "wireBytes": len(wire), "wireSha256": hashlib.sha256(wire).hexdigest()}
    (output / "run.json").write_text(json.dumps(metadata, indent=2) + "\n")
    # Rotate route order between rounds. No work is repeated inside a child process.
    for round_index in range(args.launches):
        start = round_index % len(routes)
        for route in routes[start:] + routes[:start]:
            sample = output / f"{round_index + 1:03d}-{route}"
            sample.mkdir()
            command = ["dotnet", str(exe), "--cold-flat", route]
            (sample / "command.json").write_text(json.dumps(command) + "\n")
            with (sample / "stdout.json").open("xb") as stdout, (sample / "stderr.log").open("xb") as stderr:
                try:
                    rc = subprocess.run(command, cwd=repo, stdout=stdout, stderr=stderr, timeout=90).returncode
                except subprocess.TimeoutExpired:
                    (sample / "exit").write_text("timeout\n")
                    raise
            (sample / "exit").write_text(f"{rc}\n")
            if rc != 0:
                raise SystemExit(f"Failed: {sample} ({rc})")
            row = json.loads((sample / "stdout.json").read_bytes())
            if not row["Framework"].startswith(f".NET {args.framework[3:]}."):
                raise SystemExit(f"Unexpected child runtime for {args.framework} in {sample}")
            if (row["Profile"] != metadata["profile"] or row["Route"] != route or row["Valid"] is not True or
                    row["WireBytes"] != len(wire) or row["WireSha256"].lower() != metadata["wireSha256"] or
                    row["ElapsedTicks"] <= 0 or row["StopwatchFrequency"] <= 0 or row["CallingThreadAllocatedBytes"] < 0):
                raise SystemExit(f"Invalid receipt: {sample}")
            loaded = {a["Name"]: a for a in row["AssembliesAfterOperation"]}
            if (loaded["System.Text.Xml.Benchmarks"]["Sha256"].lower() != pins[str(exe)] or
                    (not route.startswith("native-") and loaded["System.Text.Xml"]["Sha256"].lower() != pins[str(files[1])])):
                raise SystemExit(f"Unexpected loaded assembly: {sample}")
            for assembly in loaded.values():
                if not assembly["Mvid"] or sha(Path(assembly["Path"])) != assembly["Sha256"].lower():
                    raise SystemExit(f"Assembly identity mismatch: {sample}")
            if route.startswith("native-") and "System.Private.Xml" not in loaded:
                raise SystemExit(f"Missing genuine native XML assembly: {sample}")
    if (git("rev-parse", "HEAD") != head or git("status", "--porcelain=v1") or
            pins != {str(p): sha(p) for p in files} or source_pins != {str(p): sha(p) for p in generated.rglob("*.cs")}):
        raise SystemExit("Source or binary identity changed during run.")
    (output / "complete.json").write_text(json.dumps({"samples": args.launches * len(routes), "head": head}) + "\n")
    print(f"Recorded {args.launches * len(routes)} validated first-operation samples in {output}")


if __name__ == "__main__":
    main()
