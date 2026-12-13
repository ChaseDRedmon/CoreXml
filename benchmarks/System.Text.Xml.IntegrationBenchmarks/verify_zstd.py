"""Check .NET 11 zstd correctness receipts and optional three-run CSV."""
import argparse
import csv
from hashlib import sha256
from itertools import product
import math
from pathlib import Path
import re
import subprocess
import tempfile

DLL = Path(__file__).resolve().parent / "bin/Release/net11.0/System.Text.Xml.IntegrationBenchmarks.dll"
MODES = ("live", "stream", "frames", "dcz", "trained", "identity")
SIZES = (500, 5000, 50000)
DIGEST = r"[0-9A-F]{64}"


def require(ok, message):
    if not ok:
        raise ValueError(message)


def check_receipts(output):
    pattern = rf"^\[PASS\] zstd/(\w+)/(\d+) xml=(\d+) wire=(\d+) xml_sha256=({DIGEST}) wire_sha256=({DIGEST})\s*$"
    receipts = {}
    for match in re.finditer(pattern, output, re.MULTILINE):
        mode, size, logical, wire, xml_sha, wire_sha = match.groups()
        key = (int(size), mode)
        require(key not in receipts, f"Duplicate {key}")
        receipts[key] = int(logical), int(wire), xml_sha, wire_sha
    require(set(receipts) == set(product(SIZES, MODES)), "Missing correctness receipts")
    for size in SIZES:
        expected = receipts[size, "live"]
        require(expected == receipts[size, "identity"], f"Different fallback bytes at {size}")
        for mode in MODES:
            logical, wire, xml_sha, wire_sha = receipts[size, mode]
            require((logical, xml_sha) == (expected[0], expected[2]), f"Wrong XML at {size}/{mode}")
            require(0 < wire <= logical, f"Unexpected wire length at {size}/{mode}")
            require((mode in ("live", "identity")) == (xml_sha == wire_sha), f"Unexpected encoding at {size}/{mode}")
    return receipts


def check_table(path, receipts):
    digest = sha256(path.read_bytes()).hexdigest()
    require(Path(str(path) + ".sha256").read_text().strip() == f"{digest}  {path.name}", "CSV hash mismatch")
    seen = set()
    sources = set()
    dictionaries = set()
    with path.open(encoding="utf-8", newline="") as table:
        for row in csv.DictReader(table):
            trial, size, mode = int(row["trial"]), int(row["entries"]), row["mode"]
            key = (trial, size, mode)
            require(key not in seen and None not in row, f"Invalid or duplicate {key}")
            seen.add(key)
            sources.add((row["revision"], row["runtime"]))
            logical, wire, xml_sha, wire_sha = receipts[size, mode]
            require((int(row["xml_bytes"]), int(row["wire_bytes"]), row["xml_sha256"], row["wire_sha256"]) ==
                    (logical, wire, xml_sha, wire_sha), f"Wire identity mismatch in {key}")
            require((int(row["slab_bytes"]) > 0) == (mode not in ("live", "stream")), f"Wrong slab count {key}")
            if mode in ("dcz", "trained"):
                require(re.fullmatch(DIGEST, row["dictionary_sha256"]) and int(row["dictionary_bytes"]) > 0,
                        f"Missing dictionary {key}")
                dictionaries.add((mode, row["dictionary_sha256"]))
            else:
                require(not row["dictionary_sha256"] and int(row["dictionary_bytes"]) == 0, f"Unexpected dictionary {key}")
            for field in ("gen0", "gen1", "gen2"):
                require(int(row[field]) >= 0, f"Invalid {field} {key}")
            for field in ("warmup_requests", "requests", "allocated_bytes", "peak_rss_kib", "live_heap_bytes"):
                require(int(row[field]) > 0, f"Invalid {field} {key}")
            requests = int(row["requests"])
            ms = float(row["elapsed_ms"])
            cpu = float(row["process_cpu_ms"])
            require(math.isfinite(ms) and ms >= 2000 and math.isfinite(cpu) and cpu > 0, f"Invalid timing {key}")
            rate = 1000 * requests / ms
            expected = {
                "req_s": rate, "ratio": logical / wire, "ms_cpu_req": cpu / requests,
                "logical_mib_s": logical * rate / 1048576, "wire_mib_s": wire * rate / 1048576,
                "allocated_B_req": int(row["allocated_bytes"]) / requests,
            }
            for field, value in expected.items():
                require(math.isclose(float(row[field]), value, rel_tol=0.000002,
                                     abs_tol=0.0051 if field == "allocated_B_req" else 0.00051),
                        f"Wrong derived {field} {key}")
    require(seen == set(product((1, 2, 3), SIZES, MODES)), "Incomplete sample matrix")
    require(len(sources) == 1 and next(iter(sources))[1].startswith("11."), "Different sources or runtime")
    require(re.fullmatch(r"[0-9a-f]{40}", next(iter(sources))[0]), "Use the complete tested Git revision")
    require(len(dictionaries) == 2, "Inconsistent dictionaries")
    print(f"Verified all {len(seen)} timed rows and SHA-256 {digest}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--csv", type=Path)
    parser.add_argument("--log", type=Path, help="Use the verification lines in an existing run log")
    args = parser.parse_args()
    if args.log:
        output = args.log.read_text()
    else:
        with tempfile.TemporaryDirectory() as folder:
            sentinel = Path(folder) / "preserve.csv"
            sentinel.write_bytes(b"unchanged")
            for suite in ("zst", "zstd"):
                result = subprocess.run(["dotnet", str(DLL), "--run-all", "--suite", suite, "--csv", str(sentinel),
                                         "--commit", "a" * 40],
                                        capture_output=True, text=True, timeout=30, check=False)
                require(result.returncode == 2 and sentinel.read_bytes() == b"unchanged" and "[PASS]" not in result.stdout,
                        "Invalid invocation touched an existing file or began measurement")
            candidate = Path(folder) / "new.csv"
            receipt = Path(str(candidate) + ".sha256")
            for revision in [None, "unknown", "abcdef0", "A" * 40, "a" * 41, "g" * 40]:
                command = ["dotnet", str(DLL), "--run-all", "--suite", "zstd", "--csv", str(candidate)]
                if revision is not None:
                    command.extend(["--commit", revision])
                result = subprocess.run(command, capture_output=True, text=True, timeout=30, check=False)
                require(result.returncode == 2 and not candidate.exists() and not receipt.exists()
                        and "[PASS]" not in result.stdout, f"Accepted invalid revision {revision}")
        output = subprocess.run(["dotnet", str(DLL), "--e2e-verify", "--suite", "zstd"],
                                check=True, stdout=subprocess.PIPE, text=True, timeout=900).stdout
    receipts = check_receipts(output)
    print(f"Verified all {len(receipts)} correctness receipts")
    if args.csv:
        check_table(args.csv, receipts)


if __name__ == "__main__":
    main()
