"""Reduce independent GC allocation tick captures into a method and object size histogram."""
from collections import Counter
import json
from pathlib import Path
import re
import sys


def read(directory, path):
    data = {}
    for mode in ("span", "stream"):
        counts = (directory / f"{mode}.counts").read_text()
        events, lost, samples = map(int, re.fullmatch(
            r"Total (\d+) lost (\d+)\s+Allocation ticks (\d+)\s*", counts).groups())
        ticks = Counter()
        with (directory / f"{mode}.ndjson").open() as stream:
            for row in map(json.loads, stream):
                frame = next((c.split("(")[0] for c in row["calls"] if "System.Text.Xml." in c), "other")
                ticks[row["TypeName"], row["ObjectSize"], frame] += 1
        if lost or not samples or ticks.total() != samples:
            raise ValueError(f"Incomplete trace for {mode}")
        data[mode] = dict(events=events, lost=lost, samples=samples,
                          counts=[dict(type=kind, size=size, method=method, hits=hits)
                                  for (kind, size, method), hits in ticks.most_common()])
    with path.open("x") as output:
        json.dump(data, output, indent=2)
        output.write("\n")


if __name__ == "__main__":
    read(Path(sys.argv[1]), Path(sys.argv[2]))
