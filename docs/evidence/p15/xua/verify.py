"""Validate synthetic SOAP captures offline with pinned IHE, OASIS and W3C inputs."""
from hashlib import sha256
from itertools import product
from pathlib import Path
import runpy
import sys

from lxml import etree as xml

HERE = Path(__file__).resolve().parent
SYNC = runpy.run_path(str(HERE.parent / "xcpd" / "verify.py"))
require = SYNC["require"]
SOAP = "{" + SYNC["SOAP"] + "}"
WSA = "{" + SYNC["WSA"] + "}"
HL7 = "{urn:hl7-org:v3}"
WS = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-"
U = "{" + WS + "utility-1.0.xsd}"
S = "{" + WS + "secext-1.0.xsd}"
A = "{urn:oasis:names:tc:SAML:2.0:assertion}"
DS = "{http://www.w3.org/2000/09/xmldsig#}"
XSI = "{http://www.w3.org/2001/XMLSchema-instance}"
XSPA = "urn:oasis:names:tc:xspa:1.0:subject:"
MODES = ("stock", "reflection", "generated")
PURPOSES = ("T-TREAT", "T-TRTMNT", "T-IAS")
PARSER = xml.XMLParser(no_network=True, resolve_entities=False, load_dtd=False)


class Local(xml.Resolver):
    def __init__(self, files):
        self.files = files

    def resolve(self, url, public_id, context):
        file = self.files.get(url.rsplit("/", 1)[-1])
        if not file:
            raise ValueError(f"Undeclared schema dependency {url}")
        root = xml.parse(str(file), PARSER)
        for element in root.iterfind(".//*[@schemaLocation]"):
            location = element.attrib["schemaLocation"]
            element.attrib["schemaLocation"] = self.files[location.rsplit("/", 1)[-1]].as_uri()
        return self.resolve_string(xml.tostring(root), context, base_url=file.as_uri())


def compile_header(folder):
    require(SYNC["inputs"]() == (SYNC["HERE"] / "ihe.sha256").read_text(), "IHE schema or WSDL pin")
    files = {}
    for line in (HERE / "schemas.sha256").read_text().splitlines():
        digest, url = line.split()
        file = folder.resolve() / url.rsplit("/", 1)[-1]
        require(sha256(file.read_bytes()).hexdigest() == digest, file)
        files[file.name] = file
    for name in ("datatypes.xsd", "datatypes-base.xsd", "voc.xsd"):
        files[name] = SYNC["SCHEMAS"].parent / "coreschemas" / name

    parser = xml.XMLParser(no_network=True, resolve_entities=False, load_dtd=False)
    parser.resolvers.add(Local(files))
    # Import the HL7 type definitions as well. Both the SAML AttributeValue
    # and the WS-Security header have extensibility points.
    imports = [(S[1:-1], S[1:-1]), (A[1:-1], "saml-schema-assertion-2.0.xsd")]
    body = "".join(f'<import namespace="{ns}" schemaLocation="{files[name.rsplit("/", 1)[-1]].as_uri()}"/>' for ns, name in imports)
    # The NE2008 datatype files adopt the target namespace of their includer.
    body += f'<include schemaLocation="{files["datatypes.xsd"].as_uri()}"/>'
    return xml.XMLSchema(xml.fromstring(
        f'<schema xmlns="http://www.w3.org/2001/XMLSchema" targetNamespace="{HL7[1:-1]}">{body}</schema>'.encode(), parser))


def single(parent, name):
    value, = parent.findall(name)
    return value


def typed(element, local):
    value = element.attrib[XSI + "type"].strip()
    prefix, _, name = value.rpartition(":")
    require(name == local and element.nsmap[prefix or None] == HL7[1:-1], value)
    return element


def inspect_request(schema, envelope, purpose):
    header = single(envelope, SOAP + "Header")
    security = single(header, S + "Security")
    stamp = single(security, U + "Timestamp")
    assertion = single(security, A + "Assertion")
    for node in (security, stamp, assertion):
        # Preserve in-scope namespace bindings, including prefixes appearing only in QNames.
        schema.assertValid(xml.fromstring(xml.tostring(node), PARSER))
    require("Id" not in stamp.attrib and stamp.get(U + "Id") == "TS-TEFCA-0001", "wsu:Id")
    require(envelope.xpath("count(//*[@*[local-name()='Id' or local-name()='ID']='TS-TEFCA-0001'])") == 1,
            "timestamp ID uniqueness")
    require(assertion.get("ID") == "_tefca-synthetic-assertion-0001" and assertion.get("Version") == "2.0", "assertion")
    require(single(assertion, A + "Issuer").text == "https://issuer.example.invalid/saml", "issuer")
    require(not list(security.iter(DS + "Signature")), "unsigned fixture")
    conditions = single(assertion, A + "Conditions")
    audience = single(single(conditions, A + "AudienceRestriction"), A + "Audience").text
    require(audience == "https://responder.example.invalid/tefca/iti55", "audience")
    individual, holder = purpose == "T-IAS", purpose == "T-TRTMNT"
    subject = single(assertion, A + "Subject")
    name = single(subject, A + "NameID")
    require(name.text == ("alex" if individual else "clinician") + "@example.invalid" and
            name.get("Format") == "urn:oasis:names:tc:SAML:1.1:nameid-format:emailAddress", "principal")
    confirmation = single(subject, A + "SubjectConfirmation")
    method = "holder-of-key" if holder else "bearer"
    require(confirmation.get("Method") == "urn:oasis:names:tc:SAML:2.0:cm:" + method, "confirmation")
    data = single(confirmation, A + "SubjectConfirmationData")
    require(data.get("Recipient") == audience, "recipient")
    require(assertion.get("IssueInstant") == conditions.get("NotBefore") == single(stamp, U + "Created").text ==
            "2026-12-01T12:00:00Z", "start time")
    require(data.get("NotOnOrAfter") == conditions.get("NotOnOrAfter") == single(stamp, U + "Expires").text ==
            "2026-12-01T12:05:00Z", "end time")
    if holder:
        require(single(single(data, DS + "KeyInfo"), DS + "KeyName").text == "synthetic-holder-01", "key name")
    else:
        require(not data.findall(DS + "KeyInfo"), "bearer")
    locality = single(single(assertion, A + "AuthnStatement"), A + "SubjectLocality")
    require(locality.get("Address") == "192.0.2.10" and locality.get("DNSName") == "client.example.invalid", "locality")
    attributes = single(assertion, A + "AttributeStatement").findall(A + "Attribute")
    claims = {node.attrib["Name"]: single(node, A + "AttributeValue") for node in attributes}
    require(len(attributes) == len(claims) == (7 if individual else 8), "claim cardinality")
    require(all(node.get("NameFormat") == "urn:oasis:names:tc:SAML:2.0:attrname-format:uri"
                for node in attributes), "claim format")
    expected = {
        XSPA + "subject-id": "Alex Example" if individual else "Synthetic Clinician",
        XSPA + "organization": "Synthetic Initiating Clinic",
        XSPA + "organization-id": "Organization/clinic-0001",
        "urn:ihe:iti:xca:2010:homeCommunityId": "urn:oid:2.16.840.1.113883.3.99999.1",
        "urn:oasis:names:tc:xacml:2.0:resource:resource-id": "LOCAL-0001^^^&2.16.840.1.113883.3.99999.1.9&ISO",
    }
    if not individual:
        expected[XSPA + "npi"] = "0000000000"
    for key, text in expected.items():
        require(claims[key].text == text, key)
    patient = single(single(envelope, ".//" + HL7 + "livingSubjectId"), HL7 + "value")
    require(patient.get("extension") == "LOCAL-0001" and patient.get("root") == "2.16.840.1.113883.3.99999.1.9",
            "patient identifier")
    role = typed(single(claims["urn:oasis:names:tc:xacml:2.0:subject:role"], HL7 + "Role"), "CE")
    require(role.get("code") == ("PATIENT" if individual else "CLINICIAN"), "role")
    xp = typed(single(claims[XSPA + "purposeofuse"], HL7 + "PurposeOfUse"), "CE")
    require(xp.get("code") == purpose and xp.get("codeSystem") == "2.16.840.1.113883.3.7204.1.5.2.1" and
            xp.get("displayName") == ("Individual Access Services" if individual else "Treatment"), "XP")
    return single(header, WSA + "MessageID").text


def negatives(schema, request, purpose):
    for change in ("unqualified", "wrong-type", "wrong-system", "missing-purpose"):
        doc = xml.fromstring(request, PARSER)
        stamp = single(doc, ".//" + U + "Timestamp")
        xp = single(doc, ".//" + HL7 + "PurposeOfUse")
        if change == "unqualified":
            stamp.set("Id", stamp.attrib.pop(U + "Id"))
        elif change == "wrong-type":
            xp.set(XSI + "type", "INT")
        elif change == "wrong-system":
            xp.set("codeSystem", "2.16.840.1.113883.3.18.7.1")
        else:
            xp.getparent().remove(xp)
        try:
            inspect_request(schema, doc, purpose)
        except (xml.DocumentInvalid, ValueError):
            continue
        raise ValueError(f"Accepted mutation: {change}")


def verify(folder, schema):
    actions = SYNC["sync"]()
    expected = {f"xua-{mode}-{purpose}-{leg}.xml" for mode, purpose, leg in product(MODES, PURPOSES, actions)}
    require({p.name for p in folder.glob("xua-*.xml")} == expected, folder)
    ids = set()
    for mode, purpose in product(MODES, PURPOSES):
        stem = f"xua-{mode}-{purpose}-"
        for leg, spec in actions.items():
            SYNC["body"](folder / (stem + leg + ".xml"), *spec)
        request = (folder / (stem + "request.xml")).read_bytes()
        correlation = inspect_request(schema, xml.fromstring(request, PARSER), purpose)
        require(correlation.startswith("urn:uuid:") and correlation not in ids, "MessageID")
        ids.add(correlation)
        negatives(schema, request, purpose)
        reply = xml.fromstring((folder / (stem + "reply.xml")).read_bytes(), PARSER)
        header = single(reply, SOAP + "Header")
        require(single(header, WSA + "RelatesTo").text == correlation, "RelatesTo")
        require(not header.findall(S + "Security"), "reply")
        score = typed(single(single(reply, ".//" + HL7 + "queryMatchObservation"), HL7 + "value"), "INT")
        require(score.get("value") == "98", "match score")
    print("PASS", folder, "18 envelopes, 9 headers, 36 rejected mutations")


if __name__ == "__main__":
    require(len(sys.argv) >= 4, "Supply ITI repository, header schemas and capture folder(s)")
    compiled = compile_header(Path(sys.argv[2]))
    for root in map(Path, sys.argv[3:]):
        verify(root, compiled)
