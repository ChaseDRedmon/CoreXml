"""Check trusted synthetic CoreWCF captures against IHE's ITI-55 WSDL and NE2008 XSDs."""
import hashlib
import subprocess
import sys
from pathlib import Path
from xml.dom import minidom as dom
from xml.etree import ElementTree as et

HERE = Path(__file__).resolve().parent
IHE = Path(sys.argv[1]).resolve()
REV = "adeba8ef11df9b59cd1def7aece4538b6b17eadc"
WSDL = IHE / "wsdl/XCPDRespondingGateway.wsdl"
SCHEMAS = IHE / "schema/HL7V3/NE2008/multicacheschemas"
SOAP = "http://www.w3.org/2003/05/soap-envelope"
WSA = "http://www.w3.org/2005/08/addressing"
HL7 = "urn:hl7-org:v3"
ACTION = "{http://www.w3.org/2007/05/addressing/metadata}Action"
NAMES = ("PRPA_IN201305UV02", "PRPA_IN201306UV02")


def require(condition, context):
    if not condition:
        raise ValueError(context)


def pin(file, files):
    file = file.resolve()
    require(file.is_relative_to(IHE), file)
    if file in files:
        return
    files.add(file)
    for entry in et.parse(file).getroot():
        if entry.tag in ("{http://www.w3.org/2001/XMLSchema}include", "{http://www.w3.org/2001/XMLSchema}import"):
            pin(file.parent / entry.attrib["schemaLocation"], files)


def inputs():
    require(subprocess.check_output(["git", "-C", IHE, "rev-parse", "HEAD"], text=True).strip() == REV, "IHE revision")
    files = {WSDL}
    for name in NAMES:
        pin(SCHEMAS / (name + ".xsd"), files)
    return "".join(f"{hashlib.sha256(file.read_bytes()).hexdigest()}  {file.relative_to(IHE)}\n"
                   for file in sorted(files))


def sync():
    wsdl = et.parse(WSDL)
    operation = wsdl.find("./{*}portType/{*}operation[@name='RespondingGateway_PRPA_IN201305UV02']")
    actions = {}
    for role, message, name in zip(("request", "reply"), ("input", "output"), NAMES, strict=True):
        node = operation.find("{*}" + message)
        reference = node.attrib["message"].split(":")[1]
        part = wsdl.find(f"./{{*}}message[@name='{reference}']/{{*}}part[@name='Body']")
        require(part.attrib["element"] == "hl7:" + name, reference)
        actions[role] = name, node.attrib[ACTION]
    return actions


def child(parent, ns, tag):
    result, = [n for n in parent.childNodes if n.nodeType == n.ELEMENT_NODE and (n.namespaceURI, n.localName) == (ns, tag)]
    return result


def body(file, name, action):
    data = file.read_bytes()
    doc = dom.parseString(data)
    envelope = doc.documentElement
    require((envelope.namespaceURI, envelope.localName) == (SOAP, "Envelope"), file)
    header = child(envelope, SOAP, "Header")
    require(child(header, WSA, "Action").firstChild.data == action, file)
    container = child(envelope, SOAP, "Body")
    result, = [n for n in container.childNodes if n.nodeType == n.ELEMENT_NODE]
    require((result.namespaceURI, result.localName) == (HL7, name), file)
    # Preserve prefixes used only in xsi:type. Closest binding wins.
    for source in (container, envelope):
        for key, value in source.attributes.items():
            if (key == "xmlns" or key.startswith("xmlns:")) and not result.hasAttribute(key):
                result.setAttribute(key, value)
    process = subprocess.run(["xmllint", "--nonet", "--schema", SCHEMAS / (name + ".xsd"), "--noout", "-"],
                             input=result.toxml(encoding="utf-8"), capture_output=True)
    if process.returncode:
        raise ValueError(f"{file}: {process.stderr.decode()}")
    print(file.name, name, len(data), hashlib.sha256(data).hexdigest())


if __name__ == "__main__":
    require(inputs() == (HERE / "ihe.sha256").read_text(), "IHE schema or WSDL mismatch")
    actions = sync()
    for folder in map(Path, sys.argv[2:]):
        expected = {f"sync-{mode}-{seed}-{leg}.xml": spec for leg, spec in actions.items()
                    for mode in ("stock", "reflection", "generated") for seed in range(1, 5)}
        require(set(expected) == {p.name for p in folder.glob("sync-*.xml")}, folder)
        for filename, (name, action) in sorted(expected.items()):
            body(folder / filename, name, action)
        print("PASS", folder.name, len(expected), "messages")
    require(len(sys.argv) > 2, "Supply capture directories")
