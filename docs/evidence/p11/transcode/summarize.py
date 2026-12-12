"""Extract timing samples and MemoryDiagnoser observations from BenchmarkDotNet JSON."""
import csv
import json
from pathlib import Path
import statistics
import sys


def extract(out, sources):
    out.mkdir()
    with (out / "iterations.csv").open("x") as times, (out / "summary.csv").open("x") as results:
        timing = csv.writer(times, lineterminator="\n")
        summary = csv.writer(results, lineterminator="\n")
        timing.writerow(["revision", "records", "method", "iteration", "operations", "result_ns"])
        summary.writerow(["revision", "records", "method", "mean_ns", "median_ns", "stdev_ns", "allocated_B_op",
                          "gc_operations", "gen0", "gen1", "gen2"])
        for source in sources:
            revision, filename = source.split("=", 1)
            report = json.loads(Path(filename).read_bytes())
            seen = set()
            for bench in report["Benchmarks"]:
                count = int(bench["Parameters"].split("=")[1])
                name = bench["Method"]
                assert count in (1, 50, 500, 5000) and name in ("HopToJson", "ToJson", "HopToXml", "ToXml")
                assert (name, count) not in seen
                seen.add((name, count))
                prefix = [revision, count, name]
                values = []
                for row in bench["Measurements"]:
                    if row["IterationMode"] == "Workload" and row["IterationStage"] == "Result":
                        values.append(row["Nanoseconds"] / row["Operations"])
                        timing.writerow(prefix + [row["IterationIndex"], row["Operations"], row["Nanoseconds"]])
                assert len(values) == 20 and abs(statistics.mean(values) - bench["Statistics"]["Mean"]) < 0.01
                gc = bench["Memory"]
                summary.writerow(prefix + [round(aggregate(values), 3) for aggregate in
                                           (statistics.mean, statistics.median, statistics.stdev)] +
                                 [gc[k] for k in ("BytesAllocatedPerOperation", "TotalOperations",
                                                  "Gen0Collections", "Gen1Collections", "Gen2Collections")])
            assert len(seen) == 16


if __name__ == "__main__":
    extract(Path(sys.argv[1]), sys.argv[2:])
