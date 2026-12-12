"""Check operation and assembly identities, then tabulate independent pressure traces."""
from pathlib import Path
import csv
import hashlib
import json
import sys

root = Path(sys.argv[1])
receipts = dict((name, h) for h, name in (line.split() for line in (root / 'receipts.sha256').read_text().splitlines()))
keys = (root / "order.txt").read_text().splitlines()
expected = [f"{n}-{mode}-{i}-{stage}" for n in (10, 11) for mode in ("reflection", "generated")
            for i in (1, 2) for stage in (("base", "candidate") if i == 1 else ("candidate", "base"))]
assert keys == expected

results = []
for key in keys:
    n, mode, trial, stage = key.split("-")
    for suffix in (".log", ".json"):
        name = key + suffix
        assert hashlib.sha256((root / name).read_bytes()).hexdigest() == receipts[name]
    d = json.loads((root / (key + ".json")).read_text())
    lines = (root / (key + ".log")).read_text().splitlines()
    assemblies = {(Path(name).stem, digest.upper()) for digest, name in
                  (line.split() for line in (root / (stage + ".sha256")).read_text().splitlines()) if "net" + n in name}
    assert len(assemblies) == 4 and assemblies == {tuple(line.split()) for line in lines[:4]}
    matched = [line.split(",") for line in lines if line.startswith(n + ".")]
    assert len(matched) == 6 and [int(parts[3]) for parts in matched] == list(range(-1, 5))
    assert [int(parts[4]) for parts in matched] == [1] + [256] * 5
    assert all(parts[1:3] == [mode, "kestrel"] for parts in matched)
    assert d["EventsLost"] == 0
    assert d["Collections"] == sum(x["Count"] for x in d["Reasons"])
    gen2 = [x for x in d["Reasons"] if x["Depth"] == 2]
    ticks = [x for x in d["LargeTicks"] if x["Site"].startswith("System.Text.Xml.XmlSerializer")]
    big_strings = sum(x["Count"] for x in ticks if x["Type"] == "System.String" and x["Bytes"] >= 2_000_000)
    big_arrays = sum(x["Count"] for x in ticks if x["Type"] in ("System.Char[]", "System.Byte[]"))
    assert big_strings > 0 and d["History"]["Budget"]["Count"] and d["History"]["Budget"]["Median"] > 0
    results.append(dict(runtime=matched[0][0], mode=mode, trial=trial, stage=stage,
                        commit=(root / (stage + ".txt")).read_text().splitlines()[0],
                        gc2=sum(x["Count"] for x in gen2),
                        large_trigger=sum(x["Count"] for x in gen2 if x["Reason"] == 4),
                        space_trigger=sum(x["Count"] for x in gen2 if x["Reason"] == 6),
                        **{"median_loh_" + k.lower() + "_B": x["Median"] for k, x in d["History"].items()},
                        serializer_large_string_ticks=big_strings,
                        serializer_large_array_ticks=big_arrays,
                        trace_sha256=receipts[key + ".nettrace"]))
with open(sys.argv[2], "x", newline="") as out:
    w = csv.DictWriter(out, fieldnames=list(results[0]), lineterminator="\n")
    w.writeheader()
    w.writerows(results)
