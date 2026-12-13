"""Export to a fresh directory, with all WSDL and schema imports kept local."""
import argparse
import contextlib
import hashlib
import json
from pathlib import Path
import re
import selectors
import subprocess
from urllib.parse import urljoin, urlsplit
from urllib.request import build_opener, ProxyHandler, HTTPRedirectHandler

from lxml import etree as xml


HERE = Path(__file__).resolve().parent
WSDL = "{http://schemas.xmlsoap.org/wsdl/}"
SOAP = "{http://schemas.xmlsoap.org/wsdl/soap/}"
XSD = "{http://www.w3.org/2001/XMLSchema}"
SERVICE = "urn:example:dispatch"
DATA = "urn:example:records"
ERROR = "urn:example:problem"
MODES = ("stock", "reflection", "generated")
ADDRESS = "http://127.0.0.1:1/delivery"


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, *args):
        raise ValueError("Unexpected metadata redirect")


def parse(data):
    require(b"<!DOCTYPE" not in data and b"\0" not in data, "Expected UTF-8 with no DTD")
    return xml.fromstring(data, parser=xml.XMLParser(no_network=True, resolve_entities=False))


@contextlib.contextmanager
def start(host, mode, directory):
    directory.mkdir()
    with (directory / "stderr.log").open("x") as log:
        with subprocess.Popen(["dotnet", str(host.resolve()), mode, str((directory / "wire").resolve())],
                              stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=log, text=True) as child:
            try:
                with selectors.DefaultSelector() as ready:
                    ready.register(child.stdout, selectors.EVENT_READ)
                    require(ready.select(30), "Host startup timeout")
                url = child.stdout.readline().strip()
                require(re.fullmatch(r"http://127\.0\.0\.1:\d+/delivery", url), f"Host startup failed, see {log.name}")
                yield url
            finally:
                if child.poll() is None:
                    try:
                        child.communicate("\n", timeout=20)
                    except subprocess.TimeoutExpired:
                        child.kill()
                        child.wait()
                        raise
        require(child.returncode == 0, f"Host exited with {child.returncode}")


def name(query):
    if query == "wsdl":
        return "delivery.wsdl"
    m = re.fullmatch(r"(xsd|wsdl)=([a-zA-Z0-9_.-]+)", query)
    require(m and m[2][0].isalnum(), f"Unexpected metadata query {query!r}")
    return m[2] + "." + m[1]


def export(url, directory):
    raw = directory / "raw"
    raw.mkdir()
    saved = directory / "saved"
    saved.mkdir()
    client = build_opener(ProxyHandler({}), NoRedirect())
    pending = ["wsdl"]
    done = set()
    while pending:
        query = pending.pop()
        if query in done:
            continue
        done.add(query)
        require(len(done) <= 32, "Excessive import graph")
        filename = name(query)
        require(not (raw / filename).exists(), "Import name collision")
        source = url + "?" + query
        with client.open(source, timeout=15) as response:
            data = response.read(2_000_000)
        (raw / filename).write_bytes(data)
        tree = parse(data)
        for element in tree.iter():
            if element.tag in (XSD + "include", XSD + "import", XSD + "redefine"):
                field = "schemaLocation"
            elif element.tag == WSDL + "import":
                field = "location"
            elif element.tag == SOAP + "address":
                require(element.get("location") == url, "Unexpected SOAP address")
                element.set("location", ADDRESS)
                continue
            else:
                continue
            if field in element.attrib:
                target = urljoin(source, element.get(field))
                q = urlsplit(target).query
                require(target == url + "?" + q, f"Off-endpoint reference {target}")
                pending.append(q)
                element.set(field, name(q))
        (saved / filename).write_bytes(xml.tostring(tree, encoding="utf-8", xml_declaration=True))
    return saved


def qname(node, value):
    prefix, separator, local = value.rpartition(":")
    uri = node.nsmap[prefix] if separator else node.nsmap.get(None, "")
    return ("{" + uri + "}" if uri else "") + local


def compare(actual, expected):
    left = {p.name: p.read_bytes() for p in actual.iterdir()}
    right = {p.name: p.read_bytes() for p in expected.iterdir()}
    require(left.keys() == right.keys(), "Different metadata files")
    for key, value in left.items():
        require(value == right[key], f"Export differs after address normalization in {key}")


def describe(saved):
    documents = {file.name: parse(file.read_bytes()) for file in sorted(saved.iterdir())}
    facts = []
    for key, root in documents.items():
        for node in root.iter():
            if not isinstance(node.tag, str):
                continue
            attrs = {k: qname(node, v) if k in ("type", "element", "base", "message", "binding", "ref")
                     and node.tag.startswith((XSD, WSDL)) else v for k, v in node.attrib.items()}
            if node.tag in (WSDL + "operation", SOAP + "operation", WSDL + "input", WSDL + "output",
                            WSDL + "fault", WSDL + "part", XSD + "schema", XSD + "extension",
                            XSD + "element", XSD + "complexType", XSD + "import", WSDL + "import"):
                facts.append([key, node.tag, attrs])
            if node.tag in (SOAP + "body", SOAP + "fault"):
                require(node.get("use") == "literal", "Expected a literal contract")
            if node.tag == SOAP + "binding":
                require(node.get("style", "document") == "document", "Expected document style")
    actions = [a["soapAction"] for _, tag, a in facts if tag == SOAP + "operation"]
    require(sorted(actions) == [SERVICE + "/Review", SERVICE + "/Submit"], actions)
    schemas = {root.get("targetNamespace") for root in documents.values() if root.tag == XSD + "schema"}
    require({SERVICE, DATA, ERROR} <= schemas, f"Missing namespace in {schemas}")
    return facts


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("host", type=Path)
    parser.add_argument("out", type=Path)
    parser.add_argument("--record", action="store_true", help="Collect candidate inputs instead of checking the pinned set")
    args = parser.parse_args()
    args.out.mkdir()
    for mode in MODES:
        directory = args.out / mode
        with start(args.host, mode, directory) as url:
            saved = export(url, directory)
        facts = describe(saved)
        (directory / "contract.json").write_text(json.dumps(facts, indent=2, sort_keys=True) + "\n")
        compare(saved, args.out / "stock" / "saved")
        if not args.record:
            compare(saved, HERE / "metadata")
        for file in sorted(saved.iterdir()):
            print(mode, file.name, hashlib.sha256(file.read_bytes()).hexdigest())


if __name__ == "__main__":
    main()
