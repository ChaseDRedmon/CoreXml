"""Validate trace artifacts. Summarize sampled ticks by the innermost library frame."""
import collections
import csv
import hashlib
import json
from pathlib import Path
import re
import sys


def hashes(path):
    entries = [line.split() for line in path.read_text().splitlines()]
    records = {name: digest for digest, name in entries}
    assert len(records) == len(entries)
    return records


def summary(source, phase, path):
    folder = path / phase
    samples = source / phase
    for name in ("samples.sha256", "identity.txt", "assemblies.sha256"):
        assert (folder / name).read_bytes() == (samples / name).read_bytes()
    for name, digest in hashes(samples / "samples.sha256").items():
        assert hashlib.sha256((samples / name).read_bytes()).hexdigest() == digest
    inputs = hashes(folder / "assemblies.sha256")
    counted = hashes(folder / "trace-hashes")
    cases = {}
    with (samples / "runs.csv").open() as fp:
        for row in csv.DictReader(fp):
            if row["sample"] != "0":
                continue
            runtime, op, mode, size, charset = [row[k] for k in ("runtime", "operation", "mode", "size", "charset")]
            if op.startswith("write-"):
                keep = size == "500" or (size == "1048576" and charset == "iso-8859-1")
            else:
                keep = size == "1048576" and mode != "reflection" and op in (
                    "read-chunked", "bounded-chunked", "enumerate-chunked", "decoder")
            if keep:
                tag = "-".join((runtime, op, mode, size, charset))
                cases[tag] = (runtime, op, mode, size, charset)
    assert set(counted) == {tag + "." + ext for tag in cases for ext in ("log", "ndjson", "counts", "nettrace")}
    totals = []
    breakdown = []
    for tag, case in sorted(cases.items()):
        runtime, op, mode, size, charset = case
        for ext in ("log", "ndjson", "counts", "nettrace"):
            name = f"{tag}.{ext}"
            with (folder / name).open("rb") as fp:
                assert hashlib.file_digest(fp, "sha256").hexdigest() == counted[name], name
        lines = (folder / (tag + ".log")).read_text().splitlines()
        assert f"{runtime} 1 {op} {charset} {mode} {size}" in lines
        for assembly in ("System.Text.Xml", "System.Net.Http.Xml", "System.Text.Xml.Healthcare.Contracts", "EncodingProbe"):
            digest = inputs[f"build/bin/EncodingProbe/release_net{runtime[:2]}.0/{assembly}.dll"]
            assert f"{assembly} {digest.upper()}" in lines, (assembly, tag)
        data = [line for line in lines if line.startswith(",".join(case) + ",")]
        assert [line.split(",")[6] for line in data] == list("01234"), tag
        counts = (folder / (tag + ".counts")).read_text().strip()
        info = re.fullmatch(r"Total (\d+) lost 0\s+Allocation ticks (\d+)", counts)
        assert info and int(info[2]) > 0
        events = [json.loads(line) for line in (folder / (tag + ".ndjson")).read_text().splitlines()]
        assert len(events) == int(info[2])
        groups = collections.defaultdict(list)
        for event in events:
            calls = [call.split("(")[0] for call in event["calls"]]
            frames = [call for call in calls if call.startswith(("System.Text.Xml.", "System.Net.Http.Xml."))]
            if op == "decoder":
                included = any("XmlTranscodingReadStream" in f for f in frames)
            elif op.startswith("write-"):
                included = any(f.startswith("System.Net.Http.Xml.XmlContent") for f in frames)
            else:
                included = any(f.startswith(("System.Net.Http.Xml.HttpContentXmlExtensions",
                                             "System.Net.Http.Xml.DecodedXml",
                                             "System.Text.Xml.Internal.Reader.XmlTranscodingReadStream",
                                             "System.Text.Xml.XmlSerializer+StreamingDeserializer")) for f in frames)
            if included:
                groups[(frames[0], event["TypeName"])].append(event["ObjectSize"])
        metadata = dict(phase=phase, runtime=runtime, operation=op, mode=mode, size=size, charset=charset)
        for (frame, typename), sizes in sorted(groups.items()):
            breakdown.append(dict(**metadata, first_library_frame=frame, type=typename,
                ticks=len(sizes), large_ticks=sum(x >= 85000 for x in sizes), max_bytes=max(sizes)))
        sizes = [obj for group in groups.values() for obj in group]
        totals.append(dict(**metadata, events=int(info[1]), lost=0, ticks=len(events), matched_ticks=len(sizes),
                           large_matched_ticks=sum(x >= 85000 for x in sizes), max_matched_bytes=max(sizes, default=0)))
    print(phase, len(cases), "processes", sum(x["ticks"] for x in totals), "allocation ticks")
    return totals, breakdown


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Assertions required")
    source, path, out = map(Path, sys.argv[1:])
    result = [summary(source, phase, path) for phase in ("base", "candidate")]
    out.mkdir()
    for phase in ("base", "candidate"):
        (out / (phase + ".sha256")).write_bytes((path / phase / "trace-hashes").read_bytes())
    for i, name in enumerate(("counts.csv", "frames.csv")):
        rows = result[0][i] + result[1][i]
        with (out / name).open("x", newline="") as fp:
            w = csv.DictWriter(fp, fieldnames=list(rows[0]), lineterminator="\n")
            w.writeheader()
            w.writerows(rows)
