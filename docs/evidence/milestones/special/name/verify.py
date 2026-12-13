"""Verify the callback issue evidence including the four cross-mode failures and regression delta."""
from collections import Counter
import csv
import json
from datetime import datetime
from hashlib import sha256
from pathlib import Path
import re
import runpy
import subprocess
from xml.etree import ElementTree

HERE = Path(__file__).resolve().parent
review_patch = runpy.run_path(str(HERE.parents[1] / "verification/patch.py"))["review_patch"]
ROOT = HERE.parents[1]
REPO = HERE.parents[4]
BASE = "265c075087c2a3818509a5fd5ec43dbf5c27bfdc"
COMMIT = "13b60908790f805892ec8c17535f8789a0ae1038"
PATCH = "0cd39421c54b81aa185644a3ed5afd7775a6be3f0bae4819bd487f53008b92cf"
EARLIER = "42e0f4ae15cdff92b66fd3214c0cf559b7fe0a82"
GATES = HERE / "gates"
NAMES = ("Stock_query_with_an_unknown_name_can_be_echoed_by_the_callback_writer",
         "Absent_parts_preserve_name_attributes_but_unknown_components_are_rejected")
VERSIONS = {"10": "10.0.8", "11": "11.0.1"}


def rows(file):
    with file.open(newline="") as stream:
        return list(csv.DictReader(stream))


def git(*args):
    return subprocess.check_output(["git", "--no-replace-objects", *args], cwd=REPO)


def receipt(folder, name):
    lines = (folder / name).read_text().splitlines()
    items = {file: digest for digest, file in (line.split() for line in lines)}
    assert len(items) == len(lines)
    assert all(re.fullmatch("[0-9a-f]{64}", s) for s in items.values())
    return items


def before_after():
    source = sha256((HERE / "CheckName.cs").read_bytes()).hexdigest()
    failures = receipt(HERE / "errors", "proof")
    assert sha256((HERE / "errors/proof").read_bytes()).hexdigest() == (
        "22e6bc683774bc390071ce78ee7c8b73e1a857b6e8322c6055fc54c9ba0f1101")
    assert sha256((HERE / "before/receipt").read_bytes()).hexdigest() == (
        "4b07d73d42f5035a10a56647f492ed73974256dfc5d77bd8009c4d6aacd15a0c")
    assert set(failures) == {n + "-" + mode + ".txt" for n in VERSIONS for mode in ("generated", "reflection")}
    for name, checksum in failures.items():
        trace = (HERE / "errors" / name).read_bytes()
        assert checksum == sha256(trace).hexdigest()
        for marker in (b"System.NullReferenceException", b"XcpdNameConverter.Write", b"XcpdWire.Write",
                       b"DeferredDiscoveryTests.Pair.Deliver"):
            assert marker in trace
    earlier = (HERE / "before/assemblies.json").read_bytes()
    assert sha256(earlier).hexdigest() == "6355525b8460cf640466f33b92cdbc7f6bd7d53e90819f2d44afe1752c9b68bd"
    for label, raw in (("before", earlier), ("after", (HERE.parent / "deferred/files.json").read_bytes())):
        manifest = json.loads(raw)
        assert manifest["head"] == (EARLIER if label == "before" else COMMIT)
        assert manifest["tree"] == git("rev-parse", manifest["head"] + "^{tree}").decode().strip()
        binaries = manifest["phases"]["ordinary"]["assemblies"]
        files = receipt(HERE / label, "receipt")
        assert files["CheckName.cs"] == source
        for n, runtime in VERSIONS.items():
            for name in ("System.Text.Xml.dll", "System.Text.Xml.Healthcare.Contracts.dll"):
                assert files[n + "/" + name] == binaries[runtime][name]
            assert files[n + "/CheckName.runtimeconfig.json"] == binaries[runtime]["Sequence.runtimeconfig.json"]
            file = n + "/output.txt"
            data = (HERE / label / file).read_bytes()
            assert files[file] == sha256(data).hexdigest()
            first, *logs = data.decode().splitlines()
            parts = "null" if label == "before" else "0"
            assert first == f"{runtime} nullFlavor=UNK parts={parts}"
            for line, mode in zip(logs, ["reflection", "generated"], strict=True):
                if label == "before":
                    assert line.startswith(mode + " NullReferenceException") and "XcpdNameConverter.Write" in line
                else:
                    assert line.startswith(mode + " PASS ")
                    value = ElementTree.fromstring(line.split(" PASS ")[1])
                    assert value.tag == "{urn:hl7-org:v3}value" and value.attrib == {"nullFlavor": "UNK"}
                    assert not len(value) and value.text is None


def check_storage():
    setter, ctor = "XcpdPersonName::set_Parts", "XcpdPersonName::.ctor"
    empty = "call !!0[] [System.Runtime]System.Array::Empty<object>()"
    field = "stfld object[] System.Text.Xml.Healthcare.Contracts.Tefca.XcpdPersonName::'<Parts>k__BackingField'"
    constructor = ["ldarg.0", empty, field, "ldarg.0", "call instance void [System.Runtime]System.Object::.ctor()", "ret"]
    for label in ("before", "after"):
        hashes = receipt(HERE / label, "receipt")
        module = "System.Text.Xml.Healthcare.Contracts.dll"
        head, start, *lines = (HERE / label / "storage.txt").read_text().splitlines()
        assert hashes["10/" + module] == hashes["11/" + module]
        assert head == hashes["10/" + module] + "  " + module and start == setter
        split = lines.index(ctor)
        assert [r.split(": ")[1] for r in lines[split + 1:]] == constructor
        body = [r.split(": ")[1] for r in lines[:split]]
        if label == "before":
            assert body == ["ldarg.0", "ldarg.1", field, "ret"]
        else:
            dest = lines[split - 2].split(": ")[0]
            assert body == ["ldarg.0", "ldarg.1", "dup", "brtrue.s " + dest, "pop", empty, field, "ret"]


def regression():
    baseline = rows(ROOT / "warmup/verification/tests.csv")
    updated = rows(GATES / "tests.csv")
    assert len(updated) == len(baseline) == 34
    assert sum(int(r["passed"]) for r in baseline) == 40986
    for original, current in zip(baseline, updated, strict=True):
        for key in ("assembly", "target", "configuration", "suite"):
            assert current[key] == original[key]
        assert current["failed"] == current["skipped"] == "0"
        difference = int(current["passed"]) - int(original["passed"])
        assert difference == (4 if current["suite"] == "CoreWCF" else 0)
        assert re.fullmatch("[0-9a-f]{64}", current["trx_sha256"])
    tests = rows(GATES / "added.csv")
    assert len(tests) == 16
    assert {(r["configuration"], r["target"], r["test"]) for r in tests} == {
        (cfg, f"net{n}.0", f'System.Text.Xml.CoreWCF.Tests.XcpdContractTests.{test}(mode: "{mode}")')
        for test in NAMES for mode in ("reflection", "generated") for n in VERSIONS for cfg in ("Release", "Debug")
    }
    assert sum(int(r["passed"]) for r in updated) == 41002
    commands = rows(GATES / "checks.csv")
    assert Counter(r["group"] for r in commands) == {"solutions": 27, "wire": 9, "http": 6}
    assert len(set((r["group"], r["command"]) for r in commands)) == len(commands)
    clock = None
    for entry in commands:
        assert entry["status"] == "PASS" and re.fullmatch("[0-9a-f]{64}", entry["log_sha256"])
        start, stop = (datetime.fromisoformat(entry[x]) for x in ("started", "finished"))
        assert start.tzinfo and stop.tzinfo and (clock is None or clock <= start) and start <= stop
        clock = stop
    receipts = rows(GATES / "manifests.csv")
    assert len(receipts) == 12 and {row["label"] for row in receipts} == {
        "interrupted", "resume", "solutions", "schema", "http", "wire", "review",
        "staging", "failed_run", "original", "corrected", "run"
    }
    indices = {r["label"]:r["sha256"] for r in receipts}
    assert all(re.fullmatch("[a-f0-9]{64}", h) for h in indices.values())
    assert indices["interrupted"] == "6e47b852e1ad88d2f164a387c13b1ae9d5ba3f0631cbbe3649e56b7b55d47b9b"
    assert indices["corrected"] == "9f97ce91bbc41fc5e9d2ebe5ae2441ffee671f356984ee36080dea60297e8b78"
    run = "".join(sha256((HERE.parent / "deferred" / f).read_bytes()).hexdigest() + f"  {f}\n"
                  for f in ("files.json", "observations.jsonl"))
    assert sha256(run.encode()).hexdigest() == indices["run"]
    copies = rows(GATES / "copies.csv")
    assert len(copies) == 56
    assert all(re.fullmatch("[0-9a-f]{64}", copy["sha256"]) for copy in copies)
    lookup = {}
    for r in copies:
        assert lookup.setdefault((r["configuration"], r["target"], r["origin"]), r["sha256"]) == r["sha256"]
    return sum(int(r["passed"]) for r in updated)


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Assertions required")
    assert git("rev-parse", COMMIT + "^").decode().strip() == BASE
    assert git("rev-parse", COMMIT + ":src") == git("rev-parse", EARLIER + ":src")
    change = review_patch(REPO, BASE, COMMIT)
    assert sha256(change).hexdigest() == PATCH
    before_after()
    check_storage()
    print("PASS name recovery, diagnostics and", regression(), "test executions")
