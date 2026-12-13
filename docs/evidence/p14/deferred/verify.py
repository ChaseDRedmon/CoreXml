"""Validate trusted deferred XCPD loopback captures with the pinned IHE message schemas."""
import hashlib
import re
import runpy
import sys
from pathlib import Path
from xml.etree import ElementTree as et

HERE = Path(__file__).resolve().parent
BASE = HERE.parents[1] / "p15/xcpd"
SYNC = runpy.run_path(str(BASE / "verify.py"))
IHE = SYNC["IHE"]
VERIFY = SYNC["require"]
INIT = IHE / "wsdl/XCPDInitiatingGateway.wsdl"
ACK = "MCCI_IN000002UV01"
SUBMIT, RECEIVE = SYNC["NAMES"]
NS = {"s": SYNC["SOAP"], "a": SYNC["WSA"], "v": SYNC["HL7"]}
STEPS = ("query-a", "query-b", "wrong-parent", "unknown-parent", "result-b", "duplicate-b",
         "wrong-root", "wrong-query", "wrong-echo", "wrong-target", "result-a", "expire", "late", "unsupported")


def inputs():
    VERIFY(SYNC["inputs"]() == (BASE / "ihe.sha256").read_text(), "Synchronous WSDL and schema pin")
    files = {INIT}
    SYNC["pin"](SYNC["SCHEMAS"] / (ACK + ".xsd"), files)
    return "".join(f"{hashlib.sha256(p.read_bytes()).hexdigest()}  {p.relative_to(IHE)}\n" for p in sorted(files))


def actions(gateway, name, file):
    # IHE publishes the optional responding operation and ACK as commented XML.
    source = file.read_text()
    for tag, title in (("operation", "Define the Deferred Response Message"),
                       ("message", "Define the Accept Acknowledgment Message")):
        pattern = rf"<!-- {title}[^<]*(<wsdl:{tag} .*?</wsdl:{tag}>)\s*-->"
        source = re.sub(pattern, r"\1", source, flags=re.S)
    tree = et.fromstring(source)
    operation = tree.find(f"./{{*}}portType/{{*}}operation[@name='{gateway}Gateway_Deferred_{name}']")
    result = []
    for leg, expected in (("input", name), ("output", ACK)):
        node = operation.find("{*}" + leg)
        message = node.attrib["message"].split(":")[1]
        part = tree.find(f"./{{*}}message[@name='{message}']/{{*}}part[@name='Body']")
        VERIFY(part.attrib["element"] == "hl7:" + expected, message)
        result.append((expected, node.attrib[SYNC["ACTION"]]))
    return result


def identifier(e):
    return e.attrib["root"], e.attrib["extension"]


def exchange(path, roles):
    wires = []
    for leg, (name, action) in zip(("request", "reply"), roles, strict=True):
        file = path.with_name(f"{path.name}-{leg}.xml")
        SYNC["body"](file, name, action)
        tree = et.parse(file)
        wires.append((tree.find("s:Header", NS), tree.find("s:Body/v:" + name, NS)))
    (sent, message), (received, ack) = wires
    mid = sent.findtext("a:MessageID", namespaces=NS)
    VERIFY(mid and mid == received.findtext("a:RelatesTo", namespaces=NS), path)
    target = ack.find("v:acknowledgement/v:targetMessage/v:id", NS)
    VERIFY(identifier(target) == identifier(message.find("v:id", NS)), path)
    return mid, sent, message, ack.find("v:acknowledgement", NS)


def check(folder, mode, submit, receive):
    owners, ids = {}, set()
    for number, step in enumerate(STEPS, 1):
        path = folder / f"deferred-{mode}-{number:02}-{step}"
        initial = number in (1, 2, 12, 14)
        mid, headers, body, ack = exchange(path, submit if initial else receive)
        VERIFY(mid not in ids and mid.startswith("urn:uuid:"), path)
        ids.add(mid)
        expected = "CA" if number in (1, 2, 12) else "AA" if number in (5, 11) else "AE"
        VERIFY(ack.find("v:typeCode", NS).attrib["code"] == expected, path)
        act = body.find("v:controlActProcess", NS)
        echo = identifier(act.find("v:queryByParameter/v:queryId", NS))
        destination = headers.findtext("a:To", namespaces=NS)
        if initial:
            callback = body.find("v:respondTo/v:telecom", NS).attrib["value"]
            VERIFY(destination.endswith("/discover") and callback.endswith("/receive"), path)
            VERIFY(destination.rsplit("/", 1)[0] != callback.rsplit("/", 1)[0], path)
            VERIFY(act.find("v:queryByParameter/v:responsePriorityCode", NS).attrib["code"] == "D", path)
            VERIFY(echo[1] == ("QRY-0002" if number == 2 else "QRY-0001"), path)
            owners[number] = (mid, echo, identifier(body.find("v:id", NS)), callback)
            if number == 14:
                VERIFY(ack.find("v:acknowledgementDetail/v:code", NS).attrib["code"] == "NS250", path)
        else:
            owner = 2 if number in (3, 4, 5, 6) else 12 if number == 13 else 1
            previous, query, target, callback = owners[owner]
            reply_to = headers.findtext("a:RelatesTo", namespaces=NS)
            VERIFY(destination == callback, path)
            if number == 4:
                VERIFY(reply_to and reply_to not in ids, path)
            else:
                VERIFY(reply_to == (owners[1][0] if number == 3 else previous), path)
            actual = identifier(act.find("v:queryAck/v:queryId", NS))
            VERIFY((actual[0] != query[0]) == (number == 7), path)
            VERIFY(actual[1] == (owners[2][1][1] if number == 8 else query[1]), path)
            VERIFY(echo == (owners[2][1] if number == 9 else query), path)
            acked = identifier(body.find("v:acknowledgement/v:targetMessage/v:id", NS))
            VERIFY(acked == (owners[2][2] if number == 10 else target), path)
            patient = act.find("v:subject/v:registrationEvent/v:subject1/v:patient/v:id", NS)
            VERIFY(patient.attrib["extension"] == "MPI-" + query[1][-4:], path)
    print("PASS", folder.name, mode, len(ids), "exchanges")


if __name__ == "__main__":
    VERIFY(inputs() == (HERE / "ihe.sha256").read_text(), "Deferred WSDL and schema pin")
    submit = actions("Responding", SUBMIT, SYNC["WSDL"])
    receive = actions("Initiating", RECEIVE, INIT)
    VERIFY(len(sys.argv) > 2, "Supply capture directories")
    for folder in map(Path, sys.argv[2:]):
        VERIFY(len(list(folder.glob("deferred-*.xml"))) == len(STEPS) * 6, folder)
        for mode in ("stock", "reflection", "generated"):
            check(folder, mode, submit, receive)
