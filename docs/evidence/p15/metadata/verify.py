"""Check synthetic wire captures offline against pinned external schemas and selected profile rules."""
import base64
import csv
import gzip
from datetime import datetime
from email import policy
from email.parser import BytesParser
from hashlib import sha1, sha256
import itertools
import json
from pathlib import Path
import sys
from urllib.parse import unquote
from uuid import UUID

from lxml import etree as ET

HERE = Path(__file__).resolve().parent
S = "{http://www.w3.org/2003/05/soap-envelope}"
A = "{http://www.w3.org/2005/08/addressing}"
W = "{http://schemas.xmlsoap.org/wsdl/}"
WA = "{http://www.w3.org/2006/05/addressing/wsdl}"
XOP = "{http://www.w3.org/2004/08/xop/include}"
XML = "{http://www.w3.org/XML/1998/namespace}"
RS = "{urn:oasis:names:tc:ebxml-regrep:xsd:rs:3.0}"
LCM = "{urn:oasis:names:tc:ebxml-regrep:xsd:lcm:3.0}"
R = "{urn:oasis:names:tc:ebxml-regrep:xsd:rim:3.0}"
Q = "{urn:oasis:names:tc:ebxml-regrep:xsd:query:3.0}"
X = "{urn:ihe:iti:xds-b:2007}"
D = "{urn:ihe:iti:xdr:2014}"
SOAP = "application/soap+xml"
MIME = "application/xop+xml"
URN = "urn:uuid:"
STABLE = URN + "7edca82f-054d-47f2-a032-9b2a5b5186c1"
DEMAND = URN + "34268e47-fdf5-41a6-ba33-82133c465248"
AUTHORITY = "2.16.840.1.113883.3.99999"
HOME = "urn:oid:" + AUTHORITY + ".2"
REPO = AUTHORITY + ".20"
PATIENT = "SYNTH-MPI-0001^^^&" + AUTHORITY + ".10&ISO"
STATUS = "urn:oasis:names:tc:ebxml-regrep:StatusType:Approved"
RESPONSE = "urn:oasis:names:tc:ebxml-regrep:ResponseStatusType:"
SEVERITY = "urn:oasis:names:tc:ebxml-regrep:ErrorSeverityType:"
CASES = ("query", "all-dates", "retrieve", "provide", "unavailable", "queued", "bad-size", "bad-hash")
MODES = ("stock", "reflection", "generated")


def require(condition, detail):
    if not condition:
        raise ValueError(detail)


def only(node, tag):
    (item,) = node.findall(tag)
    return item


def parser():
    return ET.XMLParser(load_dtd=False, no_network=True, resolve_entities=False)


def contracts(directory):
    pins = {}
    for line in (HERE / "schemas.sha256").read_text().splitlines():
        digest, path = line.split()
        data = (directory / path).read_bytes()
        require(sha256(data).hexdigest() == digest, path)
        pins[Path(path).name] = data
    require(len(pins) == 8, "schema inventory")

    class Local(ET.Resolver):
        def resolve(self, url, public, context):
            return self.resolve_string(pins[Path(url).name], context, base_url=url)

    source = parser()
    source.resolvers.add(Local())
    schema = ET.XMLSchema(ET.fromstring(pins["XDS.b_DocumentRepository.xsd"], source,
                                        base_url="file:///schema/IHE/XDS.b_DocumentRepository.xsd"))

    def message(wsdl, direction):
        operation = only(wsdl, W + "portType/" + W + "operation")
        ref = only(operation, W + direction)
        key = ref.get("message").split(":")[1]
        part = only(wsdl, f"{W}message[@name='{key}']/{W}part")
        prefix, name = part.get("element").split(":")
        return ref.attrib[WA + "Action"], ET.QName(part.nsmap[prefix], name).text

    actions = {}
    for number, op in ((38, "Query"), (39, "Retrieve")):
        wsdl = ET.fromstring(pins["XCARespondingGateway" + op + ".wsdl"], parser())
        actions[number] = (message(wsdl, "input"), message(wsdl, "output"))
    # IHE XCDR Rev 1.6 `3.80.5, Table 3.80.5-1. The example XCDR.wsdl is malformed.
    actions[80] = (
        ("urn:ihe:iti:2015:CrossGatewayDocumentProvide", X + "ProvideAndRegisterDocumentSetRequest"),
        ("urn:ihe:iti:2015:CrossGatewayDocumentProvideResponse", RS + "RegistryResponse"),
    )
    return schema, actions


def parse_wire(wire, action, body_name, mtom, count, schema):
    raw = base64.b64decode(wire["Bytes"], validate=True)
    mime = BytesParser(policy=policy.default).parsebytes(
        b"Content-Type: " + wire["ContentType"].encode("ascii") + b"\r\nMIME-Version: 1.0\r\n\r\n" + raw)
    parts = {}
    root = mime
    if mtom:
        require(mime.get_content_type() == "multipart/related" and mime.get_param("type") == MIME and
                mime.get_param("start-info") == SOAP, "MTOM type")
        for part in mime.iter_parts():
            cid = part["Content-ID"]
            require(cid and cid.startswith("<") and cid.endswith(">") and cid not in parts, "Content-ID")
            parts[cid] = part
        root = parts.pop(mime.get_param("start"))
        require(root.get_content_type() == MIME and root.get_param("type") == SOAP, "XOP root")
        require(len(parts) == count, "attachment count")
        if count == 2:
            require(list(parts) == ["<Document002@example.invalid>", "<Document001@example.invalid>"],
                    "physical order")
    else:
        require(root.get_content_type() == SOAP, "SOAP 1.2")
    envelope = ET.fromstring(root.get_payload(decode=True), parser())
    require(envelope.tag == S + "Envelope" and not envelope.getroottree().docinfo.doctype, "envelope")
    header = only(envelope, S + "Header")
    require(only(header, A + "Action").text == action, "WS-A Action")
    (body,) = only(envelope, S + "Body")
    require(body.tag == body_name, body.tag)
    for include in body.findall(".//" + XOP + "Include"):
        doc = include.getparent()
        href = include.attrib["href"]
        require(doc.tag == X + "Document" and len(doc) == 1 and not doc.text and not include.tail
                and not len(include) and not include.text and href.startswith("cid:"), "XOP link")
        cid = unquote(href[4:])
        if count == 2:
            require(cid == doc.attrib["id"] + "@example.invalid", "wrong document part")
        part = parts.pop("<" + cid + ">")
        require(part["Content-Transfer-Encoding"] == "binary", "transfer coding")
        doc.remove(include)
        doc.text = base64.b64encode(part.get_payload(decode=True)).decode("ascii")
    require(not parts, "unused MIME part")
    schema.assertValid(body)
    return header, body, len(raw), sha256(raw).hexdigest()


def slots(node):
    result = {s.attrib["name"]: [v.text for v in only(s, R + "ValueList").findall(R + "Value")]
              for s in node.findall(R + "Slot")}
    require(len(result) == len(node.findall(R + "Slot")), "duplicate slot")
    return result


def scalar(node, name):
    (value,) = slots(node)[name]
    require(value, name)
    return value


def dtm(node, name):
    text = scalar(node, name)
    value = datetime.strptime(text, "%Y%m%d%H%M%S")
    require(value.strftime("%Y%m%d%H%M%S") == text, name)
    return value


def unique(nodes, key):
    result = {n.attrib[key]: n for n in nodes}
    require(len(result) == len(nodes), key)
    return result


def codes(entry, author, codes, identifiers):
    classified = unique(entry.findall(R + "Classification"), "classificationScheme")
    require(set(classified) == {URN + code for code in [author] + codes}, "classifications")
    for scheme, node in classified.items():
        require(node.attrib["classifiedObject"] == entry.attrib["id"] and
                node.attrib["objectType"] == "urn:oasis:names:tc:ebxml-regrep:ObjectType:RegistryObject:Classification", scheme)
        if scheme == URN + author:
            scalar(node, "authorPerson")
            scalar(node, "authorInstitution")
        else:
            require(node.attrib["nodeRepresentation"] and scalar(node, "codingScheme"), scheme)
            only(only(node, R + "Name"), R + "LocalizedString")
    ids = unique(entry.findall(R + "ExternalIdentifier"), "identificationScheme")
    require(set(ids) == {URN + code for code in identifiers}, "identifiers")
    for node in ids.values():
        require(node.attrib["registryObject"] == entry.attrib["id"] and node.attrib["value"] and
                node.attrib["objectType"] == "urn:oasis:names:tc:ebxml-regrep:ObjectType:RegistryObject:ExternalIdentifier",
                "identifier")
    require(ids[URN + identifiers[0]].attrib["value"] == PATIENT, "patient")
    for item in entry.iter(R + "LocalizedString"):
        require(item.attrib[XML + "lang"] == "en-US" and item.attrib["value"], "localized label")
    return ids[URN + identifiers[-1]].attrib["value"]


def entry_rules(node, kind):
    require(node.attrib["objectType"] == kind and node.attrib["mimeType"] == "text/xml" and
            node.attrib["status"] == STATUS, "DocumentEntry")
    scalar(node, "languageCode")
    scalar(node, "sourcePatientId")
    require(dtm(node, "serviceStartTime") < dtm(node, "serviceStopTime"), "service period")
    if kind == STABLE:
        dtm(node, "creationTime")
        require(int(scalar(node, "size")) > 0 and len(bytes.fromhex(scalar(node, "hash"))) == 20, "metadata")
    else:
        require(not {"hash", "size", "creationTime"}.intersection(slots(node)), "on-demand")
    return codes(node, "93606bcf-9494-43ec-9b4e-a7748d1a838d", [
        "41a5887f-8865-4c09-adf7-e362475b143a", "f4f85eac-e6cb-4883-b524-f2705394840f",  # class, confidentiality
        "a09d5840-386c-46f2-b5ad-9c3699a4309d", "f33fb8ac-18af-42cc-ae0e-ed0b0bdb91e1",  # format, facility
        "cccf5598-8b07-4b77-a05e-ae952c785ead", "f0306f51-975f-434e-a61c-c59651d33983",  # practice, type
    ], ["58a6f841-87b3-4a3e-92fd-a8ffeff98427", "2e82c1f6-a085-4c72-9da3-8640a32e42ab"])


def oid(position, octets):
    key = position.to_bytes(4, "big") + sha256(octets).digest()
    payload = bytearray(sha256(key).digest()[:16])
    payload[6] = (payload[6] & 15) | 128
    payload[8] = (payload[8] & 63) | 128
    return "2.25." + str(int.from_bytes(payload, "big"))


def query(case, body, reply):
    options = only(body, Q + "ResponseOption")
    require(options.attrib["returnType"] == "LeafClass" and
            options.attrib["returnComposedObjects"] in ("1", "true"), "returnType")
    stored = only(body, R + "AdhocQuery")
    require(stored.attrib["id"] == URN + "14d4debf-8f97-4251-9a74-a90016b0af0d" and
            stored.attrib["home"] == HOME, "FindDocuments")
    expected = {"$XDSDocumentEntryPatientId": [f"'{PATIENT}'"], "$XDSDocumentEntryStatus": [f"('{STATUS}')"],
                "$XDSDocumentEntryType": [f"('{STABLE}','{DEMAND}')"]}
    if case == "query":
        expected.update({"$XDSDocumentEntryServiceStartTimeTo": ["20261202000000"],
                         "$XDSDocumentEntryServiceStopTimeFrom": ["20261201000000"]})
    require(slots(stored) == expected, "FindDocuments parameters")
    require(reply.attrib["requestId"] == body.attrib["id"] and reply.attrib["startIndex"] == "0"
            and reply.attrib["totalResultCount"] == "2" and reply.attrib["status"] == RESPONSE + "Success", "page")
    objects = only(reply, R + "RegistryObjectList")
    stable, live = objects.findall(R + "ExtrinsicObject")
    for node, kind in ((stable, STABLE), (live, DEMAND)):
        require(node.attrib["home"] == HOME and scalar(node, "repositoryUniqueId") == REPO, "routing")
        for child in node.findall(".//*[@id]"):
            require(UUID(child.attrib["id"]).urn == child.attrib["id"], "returned ID")
    require(entry_rules(live, DEMAND) == REPO + ".2000.1", "on-demand UID")
    return entry_rules(stable, STABLE), scalar(stable, "size"), scalar(stable, "hash")


def retrieve(body, reply):
    request = only(body, X + "DocumentRequest")
    result = only(reply, X + "DocumentResponse")
    require(only(reply, RS + "RegistryResponse").attrib["status"] == RESPONSE + "Success", "retrieve")
    for tag, value in (("HomeCommunityId", HOME), ("RepositoryUniqueId", REPO), ("DocumentUniqueId", REPO + ".2000.1")):
        require(only(request, X + tag).text == only(result, X + tag).text == value, tag)
    require(only(result, X + "NewDocumentUniqueId").text == REPO + ".3000.1" and
            only(result, X + "NewRepositoryUniqueId").text == REPO + ".1" and
            only(result, X + "mimeType").text == "text/xml", "persistence")
    return [base64.b64decode(only(result, X + "Document").text, validate=True)]


def provide(case, head, body, reply):
    submit = only(body, LCM + "SubmitObjectsRequest")
    require(only(only(head, D + "homeCommunityBlock"), D + "homeCommunityId").text ==
            scalar(only(submit, RS + "RequestSlotList"), "homeCommunityId") == HOME, "destination")
    objects = only(submit, R + "RegistryObjectList")
    unique(objects.findall(".//*[@id]"), "id")
    package = only(objects, R + "RegistryPackage")
    identity = only(objects, R + "Classification")
    require(identity.attrib["classificationNode"] == URN + "a54d6aa5-d40d-43f9-88c5-b4633d873bdd" and
            identity.attrib["classifiedObject"] == package.attrib["id"] and
            identity.attrib["objectType"] == "urn:oasis:names:tc:ebxml-regrep:ObjectType:RegistryObject:Classification" and
            "classificationScheme" not in identity.attrib, "SubmissionSet identity")
    require(package.attrib["status"] == STATUS and package.attrib["objectType"] ==
            "urn:oasis:names:tc:ebxml-regrep:ObjectType:RegistryObject:RegistryPackage",
            "RegistryPackage")
    only(only(package, R + "Description"), R + "LocalizedString")
    dtm(package, "submissionTime")
    scalar(package, "intendedRecipient")
    package_uid = codes(package, "a7058bb9-b4e4-4307-ba5b-e3f0ab85e12d", ["aa543740-bdda-424e-8c96-df4873be8500"], [
        "6b5aea1a-874d-4603-a4bc-96a0a7b38446", "554ac39e-e3fe-47fe-b233-965d2a147832",
        "96fdda7c-d067-4183-912e-bf5ee74998a8"])
    entries = unique(objects.findall(R + "ExtrinsicObject"), "id")
    links = unique(objects.findall(R + "Association"), "targetObject")
    docs = unique(body.findall(X + "Document"), "id")
    require(docs.keys() == entries.keys() == links.keys() == {"Document001", "Document002"}, "document IDs")
    errors = []
    payloads = []
    uid_list = ""
    for i, key in enumerate(sorted(entries), 1):
        link = links[key]
        require(link.attrib["sourceObject"] == package.attrib["id"] and
                link.attrib["associationType"] == "urn:oasis:names:tc:ebxml-regrep:AssociationType:HasMember" and
                scalar(link, "SubmissionSetStatus") == "Original", key)
        entry = entries[key]
        octets = base64.b64decode(docs[key].text, validate=True)
        uid = entry_rules(entry, STABLE)
        require(uid == oid(i, octets), key)
        uid_list += uid + "|"
        payloads.append(octets)
        # XDS DocumentEntry.hash is a metadata checksum, never authentication.
        if scalar(entry, "hash") != sha1(octets, usedforsecurity=False).hexdigest():
            errors.append((key, "bad-hash"))
        if scalar(entry, "size") != str(len(octets)):
            errors.append((key, "bad-size"))
    require(package_uid == oid(0, uid_list.encode("ascii")), "SubmissionSet UID")
    require(payloads[0] != payloads[1], "identical documents")
    require(errors == ([("Document002", case)] if case.startswith("bad-") else []), "octet metadata")
    success = case in ("provide", "queued")
    require(reply.attrib["requestId"] == submit.attrib["id"] and
            reply.attrib["status"] == RESPONSE + ("Success" if success else "Failure"), "delivery response")
    if case == "provide":
        require(not reply.findall(RS + "RegistryErrorList"), "unexpected error")
    else:
        expected = {"unavailable": "XDSUnavailableCommunity", "queued": "DocumentQueued"}.get(
            case, "XDSRepositoryMetadataError")
        issues = only(reply, RS + "RegistryErrorList")
        error = only(issues, RS + "RegistryError")
        severity = SEVERITY + ("Warning" if success else "Error")
        require(issues.attrib["highestSeverity"] == error.attrib["severity"] == severity and
                error.attrib["errorCode"] == expected and error.attrib["codeContext"] and
                error.attrib["location"] == HOME and not error.text and not len(error), "delivery error")
    return payloads


def verify(standards, captures):
    schema, actions = contracts(standards)
    matrix = list(itertools.product(("Release", "Debug"), ("10.0.8", "11.0.1"), MODES, CASES))
    expected = {f"{config}/{version}/{mode}-{case}.json" for config, version, mode, case in matrix}
    if captures.is_dir():
        packets = {p.relative_to(captures).as_posix(): json.loads(p.read_bytes()) for p in captures.rglob("*.json")}
    else:
        blob = captures.read_bytes()
        require(sha256(blob).hexdigest() == "c3f5cf7f69a25fbf8a58dd9d5cd8ded6e7c02b183834c24bb1f744a0f26c1cbc",
                "published capture digest")
        packets = json.loads(gzip.decompress(blob))
    require(set(packets) == expected, "capture matrix")
    messages, payloads, stable = set(), {}, set()
    writer = csv.writer(sys.stdout, lineterminator="\n")
    writer.writerow(["config", "runtime", "server", "scenario", "iti", "request_B", "reply_B",
                     "request_sha256", "reply_sha256", "documents_B", "document_sha256"])
    for config, version, mode, case in matrix:
        packet = packets[f"{config}/{version}/{mode}-{case}.json"]
        number = 38 if case in ("query", "all-dates") else 39 if case == "retrieve" else 80
        incoming, outgoing = actions[number]
        head, body, req_size, req_hash = parse_wire(
            packet["Request"], *incoming, number != 38, 2 if number == 80 else 0, schema)
        control, reply, res_size, res_hash = parse_wire(
            packet["Reply"], *outgoing, number != 38, 1 if number == 39 else 0, schema)
        message = only(head, A + "MessageID").text
        require(UUID(message).urn == message and message not in messages and
                message == only(control, A + "RelatesTo").text, "correlation")
        messages.add(message)
        docs = []
        if number == 38:
            stable.add(query(case, body, reply))
        elif number == 39:
            docs = retrieve(body, reply)
            stable.add((oid(1, docs[0]), str(len(docs[0])), sha1(docs[0], usedforsecurity=False).hexdigest()))
        else:
            docs = provide(case, head, body, reply)
        digests = [sha256(d).hexdigest() for d in docs]
        require(payloads.setdefault(number, digests) == digests, "payload drift")
        writer.writerow([config, version, mode, case, number, req_size, res_size, req_hash, res_hash,
                         "|".join(str(len(d)) for d in docs), "|".join(digests)])
    require(len(stable) == 1, "stable document identity and metadata")
    require(payloads[39] == payloads[80][1:], "retrieved bytes")


if __name__ == "__main__":
    verify(Path(sys.argv[1]), Path(sys.argv[2]) if len(sys.argv) > 2 else HERE / "captures.json.gz")
