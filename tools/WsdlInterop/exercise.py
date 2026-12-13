"""Exercise the generated client and validate SOAP bodies against saved, local schemas."""
import argparse
import hashlib
import json
from pathlib import Path
import runpy
import subprocess
from urllib.error import HTTPError
from urllib.request import build_opener, ProxyHandler, Request

from lxml import etree as xml


HERE = Path(__file__).resolve().parent
metadata = runpy.run_path(str(HERE / "metadata.py"))
require, parse, qname = (metadata[key] for key in ("require", "parse", "qname"))
ENV = "{http://schemas.xmlsoap.org/soap/envelope/}"
SERVICE = "{urn:example:dispatch}"
DATA = "{urn:example:records}"
ERROR = "{urn:example:problem}"
XSI = "{http://www.w3.org/2001/XMLSchema-instance}"
ACTION = "urn:example:dispatch/"
PROXY = ("wrapped", "bare", "fault", "derived")
# The last case preserves the allowed local name but changes the namespace.
VARIANTS = {
    "prefix-one": ("r", "urn:example:records", "Counted"),
    "prefix-two": ("alias", "urn:example:records", "Counted"),
    "unknown-name": ("r", "urn:example:records", "Unknown"),
    "unknown-namespace": ("r", "urn:example:other", "Counted"),
}


def schemas():
    root = HERE / "metadata"
    xsd = metadata["XSD"]
    imports = xml.Element(xsd + "schema", nsmap={"xs": xsd[1:-1]})
    for file in sorted(root.glob("*.xsd")):
        ns = parse(file.read_bytes()).get("targetNamespace")
        xml.SubElement(imports, xsd + "import", namespace=ns, schemaLocation=file.as_uri())
    return xml.XMLSchema(imports)


def only(parent, name):
    require(parent is not None and len(parent) == 1 and parent[0].tag == name, f"Expected only {name}")
    return parent[0]


def ticket(part, number, derived, expected_type=DATA + "Counted"):
    names = ["number", "nillable", "empty"] + (["item"] if derived else [])
    require([c.tag for c in part] == [DATA + n for n in names], "Wrong order or presence of optional elements")
    require(part[0].text == str(number), "Incorrect number")
    require(part[1].get(XSI + "nil") == "true" and part[1].text is None, "Expected a nil string")
    require(part[2].get(XSI + "nil") is None and part[2].text is None, "Expected an empty string")
    if derived:
        item = part[3]
        require(qname(item, item.get(XSI + "type")) == expected_type, "Unexpected expanded type name")
        require([(c.tag, c.text) for c in item] == [(DATA + "name", "P & Q"), (DATA + "count", "3")],
                "Unexpected sequence in extension")


def body(data):
    envelope = parse(data)
    require(envelope.tag == ENV + "Envelope", "Wrong envelope")
    return only(envelope, ENV + "Body")


def inspect(wire, index, case, schema, mode):
    incoming = (wire / f"{index:02}.in.xml").read_bytes()
    outgoing = (wire / f"{index:02}.out.xml").read_bytes()
    action, status, calls = (wire / f"{index:02}.txt").read_text().splitlines()
    bare = case == "bare"
    fault = case == "fault"
    invalid = case.startswith("unknown-")
    derived = case == "derived" or case in VARIANTS
    require(action == '"' + ACTION + ("Review" if bare else "Submit") + '"', "HTTP SOAPAction mismatch")
    require(status == ("500" if invalid or fault else "200"), f"{case} HTTP {status}")

    require(calls == ("0" if invalid else "1"), f"{case} unexpected service invocation count {calls}")
    request = only(body(incoming), DATA + "Review" if bare else SERVICE + "Submit")
    item = request if bare else only(request, SERVICE + "ticket")
    if case in VARIANTS:
        prefix, namespace, local = VARIANTS[case]
        require(item[-1].get(XSI + "type") == prefix + ":" + local, "Prefix control changed")
        ticket(item, 17, True, "{" + namespace + "}" + local)
    else:
        ticket(item, -1 if fault else 17, derived)
    if invalid:
        require(not schema.validate(request), "Negative request unexpectedly passed the exported schema")
    else:
        schema.assertValid(request)
    response = body(outgoing)
    if invalid or fault:
        failure = only(response, ENV + "Fault")
        if fault:
            code = failure.find("faultcode")
            require(qname(code, code.text) == ENV + "Client", "Wrong fault code")
            problem = only(failure.find("detail"), ERROR + "Problem")
            schema.assertValid(problem)
            require(only(problem, ERROR + "code").text == "BAD_NUMBER", "Unexpected fault detail")
        elif mode in ("reflection", "generated"):
            require([child.tag for child in failure] == ["faultcode", "faultstring"],
                    "Expected a request fault without detail")
            code, reason = failure
            require(qname(code, code.text) == ENV + "Client", "Wrong request fault code")
            require(reason.text == "Invalid SOAP request content.", "Unexpected request fault reason")
        else:
            require(failure.find("detail/" + ERROR + "Problem") is None, "Unexpected application fault")
    else:
        reply = only(response, DATA + "Reviewed" if bare else SERVICE + "SubmitResponse")
        schema.assertValid(reply)
        ticket(reply if bare else only(reply, SERVICE + "receipt"), 17, derived)
    return {"case": case, "action": action, "status": int(status), "calls": int(calls),
            "input": hashlib.sha256(incoming).hexdigest(), "output": hashlib.sha256(outgoing).hexdigest()}


def post_variants(url, wire):
    original = (wire / "04.in.xml").read_bytes()
    needle = b'xsi:type="Counted"'
    require(original.count(needle) == 1, "Expected one unprefixed derived type from the proxy")
    client = build_opener(ProxyHandler({}), metadata["NoRedirect"]())
    for prefix, namespace, local in VARIANTS.values():
        name = f'xmlns:{prefix}="{namespace}" xsi:type="{prefix}:{local}"'
        data = original.replace(needle, name.encode())
        req = Request(url, data, {"Content-Type": "text/xml; charset=utf-8", "SOAPAction": '"' + ACTION + 'Submit"'})
        try:
            response = client.open(req, timeout=20)
        except HTTPError as ex:
            response = ex
        with response:
            require(response.read(2_000_000), "Missing HTTP reply")


def exercise(host, clients, out):
    out.mkdir()
    schema = schemas()
    proxy = clients / "stock" / "bin" / "Client.dll"
    report = {"lxml": xml.LXML_VERSION, "libxml": xml.LIBXML_VERSION,
              "proxy": hashlib.sha256((clients / "stock/source/Reference.cs").read_bytes()).hexdigest()}
    for mode in metadata["MODES"]:
        directory = out / mode
        wire = directory / "wire"
        with metadata["start"](host, mode, directory) as url:
            for case in PROXY:
                log = directory / (case + ".log")
                with log.open("x") as output:
                    outcome = subprocess.run(["dotnet", str(proxy.resolve()), url, case], cwd=directory,
                                             stdout=output, stderr=subprocess.STDOUT, timeout=45)
                print(mode, case, outcome.returncode, log.read_text().strip()[:200], flush=True)
                require(outcome.returncode == 0, f"{mode} {case} generated-client failure")
                if case == "fault":
                    require("configured=urn:example:dispatch/Problem received=(absent)" in log.read_text(),
                            "Unexpected fault action on BasicHttpBinding")
            post_variants(url, wire)
        cases = (*PROXY, *VARIANTS)
        require(len(list(wire.glob("*.in.xml"))) == len(cases), "Unexpected exchange count")
        report[mode] = []
        for index, case in enumerate(cases, 1):
            record = inspect(wire, index, case, schema, mode)
            print(mode, case, record["status"], flush=True)
            report[mode].append(record)
    (out / "results.json").write_text(json.dumps(report, indent=2) + "\n")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("host", type=Path)
    parser.add_argument("clients", type=Path)
    parser.add_argument("out", type=Path)
    args = parser.parse_args()
    exercise(args.host, args.clients, args.out)
