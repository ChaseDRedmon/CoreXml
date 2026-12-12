"""Aggregate four fresh pairs, with equal weight for each independent process."""
from collections import defaultdict
import csv
from pathlib import Path
import runpy
from statistics import median
import sys

here = Path(__file__).resolve().parent
util = runpy.run_path(str(here / "summary.py"))
verify = util["require"]
root = Path(sys.argv[1])
groups = defaultdict(list)
for phase in ("base", "candidate"):
    revisions = set()
    for trial in range(1, 5):
        directory = root / str(trial) / phase
        revisions.add((directory / "identity.txt").read_text())
        for row in util["load_samples"](directory):
            groups[phase, *row[:6]].append(row)
    verify(len(revisions) == 1, revisions)

output = csv.writer(sys.stdout, lineterminator="\n")
output.writerow(["phase", "runtime", *util["FIELDS"], "ops", "us_op", "managed_B_op",
                 "min_process_B", "max_process_B", "gen0", "gen1", "gen2"])
for case, trials in sorted(groups.items()):
    verify(len(trials) == 4, case)
    if case[0] == "base":
        controls = groups[("candidate", *case[1:])]
        verify(len(controls) == 4 and all(a[6:9] == b[6:9] for a, b in zip(trials, controls)), case)
    ops = sum(r[8] for r in trials)
    micros = median(r[9] for r in trials)
    alloc = [r[12] for r in trials]
    output.writerow([*case, ops, round(micros, 4), round(median(alloc), 3), min(alloc), max(alloc),
                     *(sum(r[i] for r in trials) for i in (15, 16, 17))])
