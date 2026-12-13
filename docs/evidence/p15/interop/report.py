"""Check captured WSDL, namespace-qualified wire forms and Kestrel timing records."""
import csv
from hashlib import sha256
from itertools import product
import json
from math import isfinite
from pathlib import Path
import re
from statistics import median
import sys

from lxml import etree as xml


def require(ok, context):
    if not ok:
        raise ValueError(context)


APP = "{urn:example:boundary}"
ENV = {11: "{http://schemas.xmlsoap.org/soap/envelope/}", 12: "{http://www.w3.org/2003/05/soap-envelope}"}
MODES = ("stock", "adapter")
CASES = ("reference", "nullable", "header", "reordered", "unknown", "valid", "omit", "data", "xml")
MEASURED = CASES[-4:]
ASSEMBLIES = ("System.Text.Xml.CoreWCF.Tests", "System.Text.Xml", "System.Text.Xml.CoreWCF",
              "CoreWCF.Primitives", "CoreWCF.Http")
NIL = "{http://www.w3.org/2001/XMLSchema-instance}nil"
PARSER = xml.XMLParser(no_network=True, resolve_entities=False, load_dtd=False)


def verify(root):
    names = {"identity.txt", "assemblies.sha256", "fixture.sha256"}
    names.update(f"net{n}.{ext}" for n, ext in product((10, 11), ("jsonl", "csv", "log")))
    names.update(f"net{n}-{s}-{m}.wsdl" for n, s, m in product((10, 11), ENV, MODES))
    for line in (root / "samples.sha256").read_text().splitlines():
        digest, name = line.split()
        names.remove(name)
        require(sha256((root / name).read_bytes()).hexdigest() == digest, name)
    require(not names, names)
    head, tree, sdk, affinity = (root / "identity.txt").read_text().splitlines()
    require(len(head) == len(tree) == 40 and sdk and affinity.split()[1] == root.name, root)
    hashes = {}
    for line in (root / "assemblies.sha256").read_text().splitlines():
        digest, path = line.split()
        hashes[path] = digest
    for n in (10, 11):
        loaded = {name: d.lower() for name, d in
                  (line.split() for line in (root / f"net{n}.log").read_text().splitlines())}
        built = {a: hashes.pop(f"build/bin/Boundary/release_net{n}.0/{a}.dll") for a in ASSEMBLIES}
        require(loaded == built, n)
    require(not hashes, hashes)
    return head, tree, sdk, affinity.split()[0], (root / "fixture.sha256").read_bytes()


def schemas(root, n):
    result = {}
    for soap in ENV:
        wsdl = []
        for mode in MODES:
            raw = (root / f"net{n}-{soap}-{mode}.wsdl").read_bytes()
            wsdl.append(re.sub(rb"http://127\.0\.0\.1:\d+/", b"http://127.0.0.1/", raw))
            contract = xml.fromstring(raw, PARSER)
            require(b"AdapterCode" not in raw and b"DataCode" in raw and b"XmlCode" in raw, mode)
            declaration, = contract.findall('.//{http://www.w3.org/2001/XMLSchema}schema'
                                             '[@targetNamespace="urn:example:boundary"]')
            result[soap, mode] = xml.XMLSchema(xml.fromstring(xml.tostring(declaration), PARSER))
        require(wsdl[0] == wsdl[1], f"different {soap} metadata")
    return result


def check_wire(r, schema):
    mode, label, soap = r["mode"], r["label"], r["soap"]
    env = ENV[soap]
    adapter = mode == "adapter"
    reject = adapter and label in ("unknown", "reordered")
    fault = reject or label in ("data", "xml")
    require(r["code"] == (500 if fault else 200) and r["dispatched"] == int(not reject), r)
    failures = []
    for key in ("sent", "received"):
        sending = key == "sent"
        root = xml.fromstring(r[key].encode(), PARSER)
        require(root.tag == env + "Envelope", label)
        part, = root.find(env + "Body")
        if not sending and fault:
            require(part.tag == env + "Fault", label)
            if reject:
                code = part.find("faultcode" if soap == 11 else env + "Code/" + env + "Value")
                prefix, _, local = code.text.rpartition(":")
                require("{" + code.nsmap[prefix or None] + "}" == env and
                        local == ("Client" if soap == 11 else "Sender"), label)
                continue
            part, = part.find("detail" if soap == 11 else env + "Detail")
            detail, field, value = (("DataIssue", "DataCode", "41") if label == "data"
                                    else ("XmlIssue", "XmlCode", "42"))
            require(part.tag == APP + detail and part.findtext(APP + field) == value, label)
        elif label == "header":
            require(part.tag == APP + "Packet" and part.findtext(APP + "Id") == "7", label)
            tickets = root.findall(env + "Header/" + APP + "Ticket")
            require(len(tickets) == int(adapter), label)
            if adapter:
                ticket, = tickets
                require(ticket.get(NIL) == "true" and not schema.validate(ticket), label)
                failures.append((key, "Ticket", schema.error_log.last_error.type_name))
        elif label == "nullable":
            field = part.find(APP + ("value" if sending else "NumberResult"))
            require(field.get(NIL) == "true", label)
        elif label in ("reference", "omit"):
            text = part.find(APP + ("text" if sending else "EchoResult"))
            present = adapter and (not sending or label == "reference")
            require(text is not None and text.get(NIL) == "true" if present else text is None, label)
            if sending:
                require(part.find(APP + "count").get(NIL) == "true", label)
        elif not sending:
            require(part.findtext(APP + "EchoResult") == "A|7", label)
        if not schema.validate(part):
            failures.append((key, xml.QName(part).localname, schema.error_log.last_error.type_name))
    nil_error = "SCHEMAV_CVC_ELT_3_1"
    expected = []
    if label in ("reordered", "unknown"):
        expected = [("sent", "Echo", "SCHEMAV_ELEMENT_CONTENT")]
    elif adapter:
        if label == "reference":
            expected.append(("sent", "Echo", nil_error))
        if label in ("reference", "omit"):
            expected.append(("received", "EchoResponse", nil_error))
        if label == "header":
            expected = [(side, "Ticket", nil_error) for side in ("sent", "received")]
    require(failures == expected, (r, failures))


def samples(root, n):
    checks = schemas(root, n)
    cases = set(product(ENV, MODES, CASES))
    captures = {}
    for row in map(json.loads, (root / f"net{n}.jsonl").read_text().splitlines()):
        key = row["soap"], row["mode"], row["label"]
        cases.remove(key)
        require(row["runtime"].startswith(str(n) + "."), key)
        check_wire(row, checks[key[:2]])
        captures[key] = row
    require(not cases, cases)
    for soap, label in product(ENV, CASES[3:]):
        left, right = (captures[soap, mode, label] for mode in MODES)
        require(left["sent"] == right["sent"], label)
        if label in ("data", "xml"):
            require(left["received"] == right["received"], label)
    with (root / f"net{n}.csv").open() as f:
        rows = list(csv.DictReader(f))
    expected = []
    for soap in ENV:
        modes = MODES[::-1] if (soap == 12) ^ (root.name == "reverse") else MODES
        for mode, sample, pos in product(modes, range(8), range(4)):
            expected.append((soap, mode, sample, MEASURED[(sample + pos) % 4]))
    groups = {}
    for row, order in zip(rows, expected, strict=True):
        key = int(row["soap"]), row["mode"], row["case"]
        require((*key[:2], int(row["sample"]), key[2]) == order, order)
        capture = captures[key]
        require(row["runtime"] == capture["runtime"] and row["ops"] == "256", row)
        for field, name in [("request_B", "sent"), ("reply_B", "received")]:
            require(int(row[field]) == len(capture[name].encode()), row)
        groups.setdefault(key, []).append(row)
    for key, group in sorted(groups.items()):
        result = [root.name, group[0]["runtime"], *key, group[0]["request_B"], group[0]["reply_B"], 2048]
        for name in ("managed_B_op", "us_op"):
            values = [float(s[name]) for s in group]
            require(all(isfinite(v) and v > 0 for v in values), key)
            result.extend((round(median(values), 4), min(values), max(values)))
        for gen in range(3):
            counts = [int(s[f"gen{gen}"]) for s in group]
            require(min(counts) >= 0, key)
            result.append(sum(counts))
        yield result


if __name__ == "__main__":
    path = Path(sys.argv[1])
    first, reverse = path / "first", path / "reverse"
    require(verify(first) == verify(reverse), "different checkout or affinity")
    output = csv.writer(sys.stdout, lineterminator="\n")
    output.writerow(["order", "runtime", "soap", "mode", "case", "request_B", "reply_B", "ops",
                     "managed_B_op", "min_B", "max_B", "us_op", "min_us", "max_us", "gen0", "gen1", "gen2"])
    for target in (10, 11):
        for root in (first, reverse):
            output.writerows(samples(root, target))
