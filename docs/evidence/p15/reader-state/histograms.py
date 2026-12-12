"""Summarize GetAllocatedBytesForCurrentThread deltas from the individual call histograms."""
from collections import defaultdict
import csv
import json
from pathlib import Path
import sys


def summarize(path):
    logs = json.loads(path.read_text())
    groups = defaultdict(list)
    for name, contents in logs.items():
        if not name.endswith(".log"):
            continue
        lines = contents.splitlines()
        runtime, _, operation, label, _, _ = lines[0].split()
        side = name.split("-")[0]
        group = groups[(runtime, label, side)]
        for row in csv.reader(lines[5:]):
            size, gen0, gen1, gen2, count = map(int, row)
            group.append((operation, size, gen0 + gen1 + gen2, count))
    if len(groups) != 8:
        raise ValueError(path.name)
    for key, values in sorted(groups.items()):
        minimum = {op: min(size for which, size, _, _ in values if which == op)
                   for op in ("read-known", "read-chunked")}
        total = sum(count for _, _, _, count in values)
        if total != 5120:
            raise ValueError(key)
        extra = [(size - minimum[op], change, count) for op, size, change, count in values]
        above = sum(count for diff, _, count in extra if diff > 0)
        unchanged = sum(count for diff, change, count in extra if diff > 0 and change == 0)
        mean = sum(diff * count for diff, _, count in extra) / total
        yield [path.stem, *key, total, *minimum.values(), above, unchanged, max(diff for diff, _, _ in extra),
               round(mean, 3)]


if __name__ == "__main__":
    table = csv.writer(sys.stdout, lineterminator="\n")
    table.writerow(["config", "runtime", "charset", "phase", "calls", "min_known_B", "min_chunked_B",
                    "above_min", "above_min_counters_unchanged", "largest_excess_B", "mean_excess_B"])
    for name in ["calls", "on", "off"]:
        table.writerows(summarize(Path(__file__).with_name(name + ".json")))
