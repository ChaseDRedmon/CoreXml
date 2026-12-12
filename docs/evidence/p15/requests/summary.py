"""Verify the captured inputs and summarize all six intervals per case."""
import csv
import json
import xml.etree.ElementTree as ET
from io import StringIO
from hashlib import sha256
from itertools import product
from math import isfinite
from pathlib import Path
from statistics import median
import sys


def require(ok, context):
    if not ok:
        raise ValueError(context)


def verify_files(path):
    expected = {"net10.jsonl", "net11.jsonl", "fixture.sha256", "identity.txt", "assemblies.sha256", "net10.csv", "net11.csv", "net10.log", "net11.log"}
    for line in (path / "samples.sha256").read_text().splitlines():
        digest, name = line.split()
        expected.remove(name)
        require(sha256((path / name).read_bytes()).hexdigest() == digest, name)
    require(not expected, expected)


def load_samples(path):
    verify_files(path)
    head, tree, sdk, run, fixture, phase = (path / "identity.txt").read_text().splitlines()
    require(phase == path.name and len(head) == len(tree) == len(fixture) == 40 and sdk and run, "source")
    assemblies = {}
    for line in (path / "assemblies.sha256").read_text().splitlines():
        digest, name = line.split()
        assemblies[name] = digest
    for target in ("10", "11"):
        label = "net" + target
        pending = set(PROJECTS)
        for line in (path / (label + ".log")).read_text().splitlines():
            name, digest = line.split()
            pending.remove(name)
            key = f"build/bin/WebProbe/release_{label}.0/{name}.dll"
            require(assemblies.pop(key) == digest.lower(), key)
        require(not pending, pending)
        with (path / (label + ".csv")).open() as f:
            groups = {}
            for row in csv.DictReader(f):
                require(row["runtime"].split(".")[0] == target, row)
                key = tuple(row[k] for k in FIELDS)
                groups.setdefault(key, []).append(row)
        require(groups.keys() == set(product(("11", "12"), ("Read", "Generated"))), "incomplete matrix")
        for key, samples in sorted(groups.items()):
            require(sorted(s["sample"] for s in samples) == list("012345"), key)
            first = samples[0]
            for name in ("runtime", "request_B", "reply_B", "ops"):
                require(len({s[name] for s in samples}) == 1, key)
            require(first["ops"] == "512" and int(first["request_B"]) > 0, first)
            require(int(first["reply_B"]) > 0, key)
            result = [first["runtime"], *key, first["request_B"], first["reply_B"], 6 * int(first["ops"])]
            for metric in ("us_op", "managed_B_op"):
                values = [float(s[metric]) for s in samples]
                require(all(isfinite(v) and v > 0 for v in values), key)
                result.extend((round(median(values), 4), min(values), max(values)))
            for n in range(3):
                counts = [int(s["gen" + str(n)]) for s in samples]
                require(min(counts) >= 0, key)
                result.append(sum(counts))
            yield result
    require(not assemblies, assemblies)


FIELDS = ("soap", "operation")
PROJECTS = ("WebProbe", "System.Text.Xml", "System.Text.Xml.CoreWCF", "CoreWCF.Primitives")
LABELS = ("ok", "overflow", "nil", "enum", "nested-enum", "version", "nested-overflow", "format",
          "unknown", "quota", "service")
ENV = {11: "http://schemas.xmlsoap.org/soap/envelope/", 12: "http://www.w3.org/2003/05/soap-envelope"}
DISPATCH = "{http://schemas.microsoft.com/net/2005/12/windowscommunicationfoundation/dispatcher}"
NS = "{urn:example:soap-quotas}"


def codes(xml, soap):
    namespaces = {}
    result = []
    for event, item in ET.iterparse(StringIO(xml), events=("start-ns", "end")):
        if event == "start-ns":
            prefix, uri = item
            namespaces[prefix] = uri
        elif item.tag == ("faultcode" if soap == 11 else "{" + ENV[soap] + "}Value"):
            prefix, _, local = item.text.strip().rpartition(":")
            result.append("{" + namespaces[prefix] + "}" + local)
    return result


def body(xml, soap):
    env = "{" + ENV[soap] + "}"
    node = ET.fromstring(xml)
    require(node.tag == env + "Envelope", node.tag)
    part, = node.find(env + "Body")
    return part


def wire(path, rows):
    sent = {}
    for target in ("10", "11"):
        pending = set(product((11, 12), ("Read", "Generated"), LABELS))
        for r in map(json.loads, (path / f"net{target}.jsonl").read_text().splitlines()):
            soap, op, label = key = r["soap"], r["op"], r["label"]
            pending.remove(key)
            timing, = (s for s in rows if s[:3] == [r["runtime"], str(soap), op])
            require(timing[0].split(".")[0] == target, key)
            sent[target, key] = r["sent"]
            require(body(r["sent"], soap).tag == NS + op, key)
            part = body(r["received"], soap)
            env = "{" + ENV[soap] + "}"
            legacy = path.name == "base"
            ok = label == "ok" or (legacy and label == "quota")
            server = label == "service" or (legacy and label not in ("ok", "format", "quota"))
            require(r["calls"] == int(ok or label == "service"), key)
            require(r["status"] == (200 if ok else 500), key)
            if ok:
                require(part.tag == NS + op + "Response" and not r["code"], key)
                if label == "ok":
                    require(part.findtext(NS + op + "Result") == "9", key)
                    require(timing[3:5] == [str(len(r[k].encode())) for k in ("sent", "received")], key)
            else:
                detail = DISPATCH + ("InternalServiceFault" if server else "DeserializationFailed")
                if soap == 11:
                    expected = [detail if legacy or server else env + "Client"]
                else:
                    expected = [env + ("Receiver" if server else "Sender"), detail]
                require(part.tag == env + "Fault" and r["code"] == expected[0], key)
                require(codes(r["received"], soap) == expected, key)
                require(("private-input" in r["received"]) == (legacy and label == "format"), key)
        require(not pending, pending)
    return sent


if __name__ == "__main__":
    base, candidate = (Path(sys.argv[1]) / phase for phase in ("base", "candidate"))
    for name in ("fixture.sha256", "identity.txt"):
        files = [(p / name).read_text().splitlines() for p in (base, candidate)]
        if name == "identity.txt":
            require(files[0][2:5] == files[1][2:5] and files[1][0] == files[1][4], name)
        else:
            require(files[0] == files[1], name)
    before, after = (list(load_samples(p)) for p in (base, candidate))
    require(wire(base, before) == wire(candidate, after), "different input")
    output = csv.writer(sys.stdout, lineterminator="\n")
    output.writerow(["phase", "runtime", *FIELDS, "request_B", "reply_B", "ops", "us_op", "min_us", "max_us",
                     "managed_B_op", "min_B", "max_B", "gen0", "gen1", "gen2"])
    for a, b in zip(before, after, strict=True):
        require(a[:6] == b[:6], "different scenario")
        output.writerow(["base", *a])
        output.writerow(["candidate", *b])
