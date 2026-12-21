"""Exercise the Release benchmark executable, including CSV output when requested."""
import argparse
import csv
import math
from pathlib import Path
import re
import subprocess
import tempfile

BIN = Path(__file__).resolve().parent / "bin/Release"


def run(*args, expected=0, cwd=None):
    result = subprocess.run(["dotnet", str(DLL), *args], capture_output=True, text=True, check=False, cwd=cwd)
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
        "atna": {"atna"},
    }
    groups["healthcare"] = groups["tefca"] | groups["carequality"] | groups["fhir"] | groups["atna"]
    groups["all"] = groups["aspnetcore"] | groups["corewcf"] | groups["healthcare"]
    if DLL.parent.name == "net11.0":
        groups["all"].add("zstd")
    for name, expected in groups.items():
        output = run("--e2e-verify", "--suite", name).stdout
        actual = set(re.findall(r"\[PASS\] ([^/\s]+)/", output))
        if actual != expected or "ALL PASSED" not in output:
            raise RuntimeError(f"Unexpected suite selection for {name}\n{output}")
        print(f"Verified {name}", flush=True)


def check_warmup_selection(path):
    option = "--min-warmup-ms"
    cases = [
        ["--run-all", option],
        ["--run-all", "--suite", "corewcf", "--commit", option],
        ["--run-all", "--suite", option],
        ["--run-all", option, "1", option, "2"],
        ["--e2e-verify", option, "1"],
        ["--run-all", "--e2e-verify", option, "1"],
        [option, "1"],
        ["--run-all", "--suite", "zstd", option, "1"],
    ]
    cases.extend(["--run-all", option, text] for text in
                 ("0", "-1", "+1", "1.5", "1,000", " 2", "100ms", "2147483648", ""))
    for args in cases:
        for existing in (False, True):
            if existing:
                path.write_bytes(b"previous results")
            result = run("--csv", str(path), *args, expected=2)
            if "[PASS]" in result.stdout or "ALL PASSED" in result.stdout:
                raise RuntimeError(f"Unexpected verification with {args}")
            if existing:
                if path.read_bytes() != b"previous results":
                    raise RuntimeError(f"Overwrote results with {args}")
                path.unlink()
            elif path.exists():
                raise RuntimeError(f"Created a file with {args}")
    # A flag in a value slot must never become a commit label or a filename.
    for args in (("--run-all", "--suite", "corewcf", "--csv", option),
                 ("--fhir-transcode", "--csv", option, "--commit", "1" * 40)):
        run(*args, expected=2, cwd=path.parent)
        if (path.parent / option).exists():
            raise RuntimeError("A flag was consumed as an output path")
    run("--fhir-transcode", "--verify", option, "1", expected=2)
    run("--rss-child", "corewcf", "native", "1mb", option, expected=2)
    run("--zstd-child", option, expected=2)
    run("--rss-child", "corewcf", "native", "1mb", "SOAP", option, "1", expected=2)
    print("Verified warmup argument errors and CSV preservation", flush=True)


def check_warmup_report(path):
    base = ("commit,os,runtime,suite,workload,operation,mode,concurrency,request_bytes,response_bytes,"
            "requests,elapsed_s,requests_per_second,mib_per_second,mean_ms,p50_ms,p95_ms,p99_ms,ttfb_p50_ms,"
            "managed_b_per_req,gen0_per_1k,gen1_per_1k,gen2_per_1k,peak_rss_kib,rps_ratio_vs_native,alloc_ratio_vs_native")
    extra = ",min_warmup_ms,warmup_requests,warmup_elapsed_ms"
    expected = {("flat", 1): (250, 1500), ("flat", 4): (300, 3000), ("order-10", 1): (150, 1000),
                ("order-256", 1): (80, 400), ("order-1mb", 1): (3, 20)}
    modes = {"native", "stx-reflection", "stx-sourcegen"}
    for ms in (0, 1, 250):
        args = ["--min-warmup-ms", str(ms)] if ms else []
        output = run("--run-all", "--suite", "corewcf", "--csv", str(path), *args).stdout
        if ("[warmup]" in output) != bool(ms):
            raise RuntimeError(f"Incorrect timing policy reported for {ms}")
        with path.open(encoding="utf-8", newline="") as file:
            reader = csv.DictReader(file)
            if reader.fieldnames != (base + (extra if ms else "")).split(","):
                raise RuntimeError(f"Unexpected CSV columns {reader.fieldnames}")
            remaining = {(workload, concurrency, mode) for workload, concurrency in expected for mode in modes}
            for row in reader:
                key = row["workload"], int(row["concurrency"])
                remaining.remove((*key, row["mode"]))
                warmups, requests = expected[key]
                if None in row or int(row["requests"]) != requests or row["suite"] != "corewcf":
                    raise RuntimeError(f"Invalid measured request count or row {row}")
                if ms:
                    elapsed = float(row["warmup_elapsed_ms"])
                    if (int(row["min_warmup_ms"]) != ms or int(row["warmup_requests"]) < warmups or
                            not math.isfinite(elapsed) or elapsed < ms):
                        raise RuntimeError(f"Warmup below minimum {row}")
            if remaining:
                raise RuntimeError(f"Missing rows {remaining}")
        path.unlink()
        print(f"Verified SOAP CSV and request counts at {ms} ms", flush=True)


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
    parser.add_argument("--framework", choices=("net10.0", "net11.0"), default="net10.0")
    parser.add_argument("--check-warmup", action="store_true", help="also check default and extended SOAP runs")
    args = parser.parse_args()
    DLL = BIN / args.framework / "System.Text.Xml.IntegrationBenchmarks.dll"
    with tempfile.TemporaryDirectory() as directory:
        path = Path(directory) / "result.csv"
        check_warmup_selection(path)
        check_selection(path)
        if args.check_warmup:
            check_warmup_report(path)
        if args.check_fhir_csv:
            check_report(path)
