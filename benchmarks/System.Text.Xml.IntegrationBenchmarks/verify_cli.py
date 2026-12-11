"""Exercise the Release benchmark executable, including CSV output when requested."""
import argparse
import csv
import math
from pathlib import Path
import re
import subprocess
import tempfile

DLL = Path(__file__).resolve().parent / "bin/Release/net10.0/System.Text.Xml.IntegrationBenchmarks.dll"


def run(*args, expected=0):
    result = subprocess.run(["dotnet", str(DLL), *args], capture_output=True, text=True, check=False)
    if result.returncode != expected:
        raise RuntimeError(f"{args} exited {result.returncode}\n{result.stdout}\n{result.stderr}")
    return result


def check_selection(path):
    for action in ("--e2e-verify", "--run-all"):
        for existing in (False, True):
            if existing:
                path.write_bytes(b"previous results")
            result = run(action, "--suite", "aspnetcor", "--csv", str(path), expected=2)
            if "aspnetcor" not in result.stderr or "ALL PASSED" in result.stdout or "[PASS]" in result.stdout:
                raise RuntimeError(f"Invalid suite produced misleading output for {action}")
            if existing:
                if path.read_bytes() != b"previous results":
                    raise RuntimeError("Existing CSV was overwritten")
                path.unlink()
            elif path.exists():
                raise RuntimeError("Invalid suite created a CSV")

    groups = {
        "aspnetcore": {"aspnetcore"},
        "corewcf": {"corewcf"},
        "tefca": {"tefca-aspnetcore", "tefca-corewcf-soap12"},
        "carequality": {"cq-aspnetcore", "cq-corewcf-xua"},
        "fhir": {"fhir-directory"},
    }
    groups["healthcare"] = groups["tefca"] | groups["carequality"] | groups["fhir"]
    groups["all"] = groups["aspnetcore"] | groups["corewcf"] | groups["healthcare"]
    for name, expected in groups.items():
        output = run("--e2e-verify", "--suite", name).stdout
        actual = set(re.findall(r"\[PASS\] ([^/\s]+)/", output))
        if actual != expected or "ALL PASSED" not in output:
            raise RuntimeError(f"Unexpected suite selection for {name}\n{output}")
        print(f"Verified {name}", flush=True)


def check_report(path):
    output = run("--run-all", "--suite", "fhir", "--csv", str(path)).stdout
    with path.open(encoding="utf-8", newline="") as file:
        rows = list(csv.DictReader(file))
    clients = [r for r in rows if r["suite"] == "fhir-httpclient"]
    gets = [r for r in rows if r["workload"] == "bundle-50" and r["operation"] == "GET"]
    modes = {"native", "stx-reflection", "stx-sourcegen"}
    for group in (clients, gets):
        if len(group) != len(modes) or {r["mode"] for r in group} != modes:
            raise RuntimeError(f"Missing or duplicate modes in {group}")
    sizes = {row["mode"]: int(row["response_bytes"]) for row in gets}
    preflight = {
        mode: int(re.sub(r"\D", "", count))
        for mode, count in re.findall(r"\[PASS\] fhir-directory/([^:]+): get-50 \(([^)]+) B\)", output)
    }
    if sizes != preflight:
        raise RuntimeError(f"GET sizes {sizes} differ from the verified responses {preflight}")
    if sizes["native"] == sizes["stx-sourcegen"] or min(sizes.values()) <= 0:
        raise RuntimeError(f"Expected different native and generated transport sizes, got {sizes}")
    fields = ("response_bytes", "mib_per_second", "ttfb_p50_ms")
    if any(r[name] != "" for r in clients for name in fields):
        raise RuntimeError("Client reported an unobserved transport metric")
    measurements = (float(r[name]) for r in gets for name in fields)
    if not all(math.isfinite(value) and value > 0 for value in measurements):
        raise RuntimeError("Invalid GET transport measurement")
    summaries = [line for line in output.splitlines() if line.startswith("| fhir-httpclient |")]
    if len(summaries) != len(modes) or any(line.split("|")[8].strip() != "-" for line in summaries):
        raise RuntimeError("Client summary should show missing throughput as a dash")
    print(f"Verified FHIR report with GET sizes {sizes}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check-fhir-csv", action="store_true", help="also run timed FHIR workloads")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory() as directory:
        path = Path(directory) / "result.csv"
        check_selection(path)
        if args.check_fhir_csv:
            check_report(path)
