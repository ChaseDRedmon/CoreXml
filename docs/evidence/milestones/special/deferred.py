"""Verify the independent deferred client and server comparisons."""
import argparse
from collections import Counter
import csv
from datetime import datetime
import io
import json
import math
from pathlib import Path
import re
import runpy
from statistics import median
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
DATA = HERE / "deferred"
PROBE = runpy.run_path(str(HERE.parent / "runner/deferred-control.py"))
MODES, RUNTIMES = PROBE["MODES"], PROBE["RUNTIMES"]
HEADER = ("runtime,mode,client,warm_pairs,pairs,discoveries,http_exchanges,B_per_discovery,"
          "discoveries_per_s,p95_pair_ms,gen0,gen1,gen2")
COSTS = "write read read_staging write_array write_copy tree_load request_bytes reply_bytes".split()


def verify_inputs(repo):
    index = json.loads((DATA / "files.json").read_text())
    assert index["head"] == PROBE["HEAD"] and index["tree"] == PROBE["TREE"]
    stages = index["phases"]
    assert set(stages) == {"ordinary", "components"}
    with TemporaryDirectory() as root:
        for name, phase in stages.items():
            folder = Path(root) / name
            PROBE["prepare"](repo, folder, name == "components")
            assert PROBE["hashes"](folder, "*") == phase["inputs"]
            assert set(phase["assemblies"]) == set(phase["built"]) == set(RUNTIMES)
            for runtime, files in phase["assemblies"].items():
                built = phase["built"][runtime]
                assert files["Sequence.dll"] == built["Sequence.dll"]
                assert set(files) == set(built) | {"Sequence.deps.json", "Sequence.runtimeconfig.json"}
                if name == "ordinary":
                    assert all(files[k] == v for k, v in built.items())
                assert all(re.fullmatch("[0-9a-f]{64}", v) for v in built.values())
                assert {"System.Text.Xml.dll", "System.Text.Xml.CoreWCF.dll", "Sequence.dll",
                        "CoreWCF.Primitives.dll", "System.Text.Xml.Healthcare.Contracts.dll"} <= files.keys()
                assert all(re.fullmatch("[0-9a-f]{64}", v) for v in files.values())
    for version in RUNTIMES:
        a, b = (dict(stages[s]["assemblies"][version]) for s in ("ordinary", "components"))
        assert a.pop("Sequence.dll") != b.pop("Sequence.dll") and a == b


def parse():
    logs = (DATA / "observations.jsonl").read_text().splitlines()
    assert len(logs) == 72
    previous = None
    numbers = {}
    components = {}
    orders = Counter()
    for i, (line, expected) in enumerate(zip(logs, PROBE["plan"](), strict=True)):
        source = json.loads(line)
        assert tuple(source[k] for k in ("stage", "trial", "runtime", "endpoint", "client")) == expected
        stage, trial, runtime, endpoint, client = expected
        start, end = (datetime.fromisoformat(source[k]) for k in ("start", "finish"))
        assert start.tzinfo and end.tzinfo and start < end and (previous is None or previous <= start)
        previous = end
        header, data, *costs = source["stdout"].splitlines()
        assert header == HEADER
        fields = data.split(",")
        assert len(fields) == 13 and fields[:7] == [runtime, endpoint, client, "256", "512", "1024", "2048"]
        measures = tuple(float(s) for s in fields[7:10])
        gc = tuple(int(s) for s in fields[10:])
        assert all(math.isfinite(x) and x > 0 for x in measures)
        assert gc[0] >= gc[1] >= gc[2] >= 0
        key = runtime, endpoint, client
        if stage == "ordinary":
            assert not costs
            assert len(numbers.setdefault(key, [])) == trial - 1
            numbers[key].append(measures + gc)
            orders[key, (i % 18) // 6] += 1
        else:
            assert len(costs) == 8 and key not in components
            result = []
            for j, raw in enumerate(costs):
                mark, index, calls, total = raw.split(",")
                assert mark == "cost" and int(index) == j
                active = client != "stock" or j not in (2, 3, 4)
                assert int(calls) == (2048 if active else 0)
                assert (int(total) > 0 if active else int(total) == 0)
                result.append(int(total) / 1024)
            write, read, staging, array, copy, tree, request, reply = result
            assert 0 <= staging <= read and 0 < array + copy + tree <= write
            assert request > 0 and reply > 0 and read + write < measures[0]
            components[key] = result
    assert len(numbers) == len(components) == 18 and numbers.keys() == components.keys()
    assert len(orders) == 54 and set(orders.values()) == {1}
    return numbers, components


def write_csv(fields, rows):
    f = io.StringIO()
    out = csv.writer(f, lineterminator="\n")
    out.writerow(fields)
    out.writerows(rows)
    return f.getvalue().encode()


def summarize(numbers, components):
    keys = [(version, endpoint, client) for version in RUNTIMES for endpoint in MODES for client in MODES]
    rows, costs = [], []
    for key in keys:
        assert len(numbers[key]) == 3
        size, rate, p95, g0, g1, g2 = zip(*numbers[key])
        rows.append([*key, median(size), min(size), max(size), median(rate), median(p95), sum(g0), sum(g1), sum(g2)])
        costs.append([*key, *components[key]])
    fields = ["runtime", "endpoint", "client"]
    return {"summary.csv": write_csv(fields + ["B_per_discovery", "min_B", "max_B", "discoveries_per_s",
                                                         "p95_pair_ms", "gen0", "gen1", "gen2"], rows),
            "components.csv": write_csv(fields + COSTS, costs)}


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Assertions required")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--project", type=Path, default=HERE.parents[3])
    parser.add_argument("--create", action="store_true")
    args = parser.parse_args()
    verify_inputs(args.project.resolve())
    for filename, content in summarize(*parse()).items():
        if args.create:
            with (DATA / filename).open("xb") as dest:
                dest.write(content)
        assert (DATA / filename).read_bytes() == content
    print("PASS 54 deferred jobs, 18 independent component observations")
