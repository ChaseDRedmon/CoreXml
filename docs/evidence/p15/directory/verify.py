"""Offline checks for the selected synthetic R4 Directory examples, independent of .NET."""
import csv
from hashlib import sha256
import itertools
import json
from pathlib import Path
import sys
import tarfile
from zipfile import ZipFile

from lxml import etree as ET

HERE = Path(__file__).resolve().parent
FHIR = "{http://hl7.org/fhir}"
XHTML = "{http://www.w3.org/1999/xhtml}"
IG = "https://sequoiaproject.org/fhir/sphd/"
SD = IG + "StructureDefinition/"
CS = IG + "CodeSystem/"
HL7 = "http://terminology.hl7.org/CodeSystem/endpoint-connection-type"
ABSENT = "http://hl7.org/fhir/StructureDefinition/data-absent-reason"
CASES = ("get", "post", "published", "new", "absent")
MODES = ("native", "stx-reflection", "stx-sourcegen")
BINDINGS = (
    (HL7, "ihe-xcpd", "XCPD ITI-55"),
    (HL7, "ihe-xca", "XCA ITI-38"),
    (HL7, "ihe-xca", "XCA ITI-39"),
    (CS + "EndpointConnectionType", "ihe-xcdr", "XCDR ITI-80"),
    (HL7, "hl7-fhir-rest", "FHIR REST"),
)


def require(condition, field):
    if not condition:
        raise ValueError(field)


def one(element, path):
    (child,) = element.findall(FHIR + path.replace("/", "/" + FHIR))
    return child


def value(node, path):
    return one(node, path).attrib["value"]


def read_package(path):
    with tarfile.open(path, "r:gz") as package:
        return {Path(i.name).stem: json.load(package.extractfile(i)) for i in package
                if i.isfile() and i.name.startswith(("package/StructureDefinition-", "package/CodeSystem-",
                                                    "package/ValueSet-", "package/package.json"))}


def definition(package, profile, identifier):
    elements = package["StructureDefinition-" + profile]["snapshot"]["element"]
    (selected,) = [e for e in elements if e["id"] == identifier]
    return selected


class Guide:
    def __init__(self, directory):
        for row in (HERE / "standards.sha256").read_text().splitlines():
            digest, name = row.split()
            require(sha256((directory / name).read_bytes()).hexdigest() == digest, name)
        self.rce = read_package(directory / "rce.sequoiaproject.org.tgz")
        self.sequoia = read_package(directory / "sequoiaproject.org.tgz")
        require(self.rce["package"]["version"] == "1.18.0" and self.sequoia["package"]["version"] == "1.19.0",
                "input versions")
        core = json.loads((directory / "CodeSystem-endpoint-connection-type.json").read_bytes())
        self.codes = {d["url"]: {c["code"] for c in d["concept"]} for d in [core, *self.sequoia.values()]
                      if d.get("resourceType") == "CodeSystem" and "concept" in d}
        self.extensions = {s["url"]: s for s in self.sequoia.values() if s.get("type") == "Extension"}
        vs = definition(self.rce, "RCE-Endpoint", "Endpoint.connectionType")["binding"]["valueSet"]
        connections = self.sequoia["ValueSet-EndpointConnectionType"]
        require(connections["url"] == vs, "profile terminology")
        self.protocols = {v["system"] for v in connections["compose"]["include"]}
        # The Sequoia value set pins the CodeSystem version, not the package version.
        terminology = json.loads((directory / "endpoint-connection-2.1.0.json").read_bytes())
        (rule,) = [v for v in connections["compose"]["include"] if v["system"] == HL7]
        require(terminology["url"] == HL7 and rule["version"] == terminology["version"] == "2.1.0",
                "connection system version")
        require(core["url"] == HL7 and core["version"] == "4.0.1", "R4 connection system")
        self.codes[HL7].intersection_update(c["code"] for c in terminology["concept"])
        for resource in ("Organization", "Endpoint"):
            xp = definition(self.rce, "RCE-" + resource, resource + ".extension:purposesofuse")
            require(xp["type"][0]["profile"] == [SD + "PurposesOfUse"], "XP profile")
            binding = definition(self.rce, "RCE-" + resource, resource + ".extension:purposesofuse.value[x]")
            purpose_set = self.sequoia["ValueSet-RCEPurposeVS"]
            require(binding["binding"]["valueSet"] == purpose_set["url"] and
                    purpose_set["compose"]["include"] == [{"system": CS + "RCE-Purpose"}], "XP binding")
        self.identifiers = {kind: definition(self.rce, "RCE-Organization", "Organization.identifier:" + kind)
                            ["patternIdentifier"] for kind in ("HCID", "TEFCAID", "NPI")}
        self.schema = self.load_schema(directory / "fhir-all-xsd.zip")

    @staticmethod
    def load_schema(path):
        with ZipFile(path) as archive:
            class SchemaResolver(ET.Resolver):
                def resolve(self, url, public, context):
                    name = Path(url).name
                    require(name in ("xml.xsd", "fhir-xhtml.xsd"), name)
                    return self.resolve_string(archive.read(name), context, base_url=url)

            parser = ET.XMLParser(load_dtd=False, no_network=True, resolve_entities=False)
            parser.resolvers.add(SchemaResolver())
            return ET.XMLSchema(ET.fromstring(archive.read("fhir-single.xsd"), parser,
                                             base_url="file:///fhir-single.xsd"))

    def coding(self, node, system=None):
        uri, code = value(node, "system"), value(node, "code")
        require((system is None or uri == system) and code in self.codes[uri], (uri, code))
        return uri, code

    def extension(self, node, context, name):
        url = SD + name
        shape = self.extensions[url]
        require(context in [c["expression"] for c in shape["context"]], context)
        (ext,) = [e for e in node.findall(FHIR + "extension") if e.attrib["url"] == url]
        (element,) = ext
        (kind,) = definition(self.sequoia, name, "Extension.value[x]")["type"]
        expected = kind["code"]
        require(element.tag == FHIR + "value" + expected[0].upper() + expected[1:], url)
        return element

    def concept(self, node, context, name, system):
        concept = self.extension(node, context, name)
        return self.coding(one(concept, "coding"), CS + system)[1]

    def transactions(self, node, context):
        require(self.concept(node, context, "PurposesOfUse", "RCE-Purpose") == "T-TREAT", "XP")
        return self.concept(node, context, "Transaction", "TransactionCodes")

    def endpoint(self, node, index, owner, contained=False):
        require(node.tag == FHIR + "Endpoint", "endpoint")
        system, code = self.coding(one(node, "connectionType"))
        require(system in self.protocols, system)
        transaction = self.transactions(node, "Endpoint")
        require((system, code, transaction) == BINDINGS[index % len(BINDINGS)], "transaction")
        if transaction == "FHIR REST":
            require(self.extension(node, "Endpoint", "Version").attrib["value"] == "4.0.1", "FHIR REST")
        require(value(node, "managingOrganization/reference") == owner and value(node, "status") == "active",
                "managing organization")
        if contained:
            require(value(node, "contact/system") == "email" and value(node, "period/start") < value(node, "period/end")
                    and value(node, "header") == "X-Example: synthetic", "endpoint details")
        return value(node, "id")


    def identifier(self, org, code):
        rule = self.identifiers[code]
        found = []
        for item in org.findall(FHIR + "identifier"):
            if value(item, "system") != rule["system"]:
                continue
            if "type" in rule:
                coding = rule["type"]["coding"][0]
                if self.coding(one(item, "type/coding"), coding["system"])[1] != coding["code"]:
                    continue
            found.append(value(item, "value"))
        return found

    def organization(self, node, index, case):
        require(node.tag == FHIR + "Organization", "organization")
        (hcid,) = self.identifier(node, "HCID")
        tefca = self.identifier(node, "TEFCAID")
        (npi,) = self.identifier(node, "NPI")
        oid = f"2.16.840.1.113883.3.99997.1.{index + 1}"
        require(hcid == "urn:oid:" + oid and value(node, "id") == oid, "HCID")
        require(tefca == ([] if case == "new" else [f"urn:oid:2.16.840.1.113883.3.99997.2.{index + 1}"]), "TEFCAID")
        # Independently compute the full Luhn sum, including the CMS prefix.
        require(len(npi) == 10 and npi.isascii() and npi.isdigit(), "NPI format")
        digits = [int(d) * (1 if i % 2 == 0 else 2) for i, d in enumerate("80840" + npi)]
        require(sum(d // 10 + d % 10 for d in digits) % 10 == 0, "NPI check digit")
        require(self.transactions(node, "Organization") == BINDINGS[index % len(BINDINGS)][2], "transaction")
        require(self.coding(self.extension(node, "Organization", "Domains"), CS + "Domains")[1] == "RCE", "domain")
        self.concept(node, "Organization", "UseCases", "EndpointUseCaseCodes")
        require(value(self.extension(node, "Organization", "org-managing-org"), "reference") == "Organization/" + oid,
                "org-managing-org")
        require(any(value(t, "coding/system") == CS + "OrganizationType" and value(t, "coding/code") == "Participant"
                    for t in node.findall(FHIR + "type")), "participant")
        contained = [list(c)[0] for c in node.findall(FHIR + "contained")]
        ids = [value(c, "id") for c in contained]
        refs = {r.attrib["value"] for r in node.iter(FHIR + "reference")}
        require(len(set(ids)) == len(ids) and all("#" + code in refs for code in ids), "dom-3")
        address = one(node, "address")
        require(value(address, "line") in value(address, "text") and value(address, "state") == "WA", "address")
        location = self.extension(address, "Organization.address", "OrgLocation")
        require(contained[0].tag == FHIR + "Location" and value(location, "reference") == "#" + ids[0], "location")
        if case in ("published", "new"):
            require(len(contained) == 2 and value(node, "endpoint/reference") == "#" + ids[1], "endpoint reference")
            self.endpoint(contained[1], index, "#", contained=True)
            require(one(node, "text").find(XHTML + "div").text == value(node, "name"), "narrative")
            contact = one(node, "contact")
            require(value(contact, "name/text") and value(contact, "purpose/coding/code") == "ADMIN" and
                    [value(t, "system") for t in contact.findall(FHIR + "telecom")] == ["phone", "email"], "contact")
        else:
            require(len(contained) == 1, "locations")
        if case == "absent":
            for path, key in (("active", "flag"), ("alias", "alias"), ("contained/Location/position/longitude", "lng")):
                primitive = one(node, path)
                extension = one(primitive, "extension")
                require(primitive.attrib == {"id": key} and extension.attrib["url"] == ABSENT
                        and value(extension, "valueCode") == "unknown", "absent primitive")
            require(value(node, "contained/Location/position/latitude") == "0", "explicit zero")
        else:
            require(value(node, "active") == "true", "active")
        return oid, value(node, "endpoint/reference")

    def check(self, root, case):
        self.schema.assertValid(root)
        require(not root.getroottree().docinfo.doctype and
                all(v.strip() for el in root.iter() for v in el.attrib.values()), "attribute content")
        for item in root.iter(FHIR + "extension"):
            require(len(item) == 1 and item[0].tag.startswith(FHIR + "value"), "extension value")
        if case in ("published", "new", "absent"):
            self.organization(root, 1, case)
            return
        require(root.tag == FHIR + "Bundle" and value(root, "type") == "searchset", "search")
        entries = root.findall(FHIR + "entry")
        require(len(entries) == 50 and len({value(x, "fullUrl") for x in entries}) == 50, "entries")
        require(sum(value(x, "search/mode") == "match" for x in entries) == int(value(root, "total")) == 25,
                "total includes only matches")
        require(value(root, "timestamp") == "2026-04-01T12:00:00Z", "timestamp")
        for i in range(25):
            match, include = entries[2 * i:2 * i + 2]
            require(value(match, "search/mode") == "match" and value(include, "search/mode") == "include", "modes")
            org, ref = self.organization(one(match, "resource/Organization"), i, case)
            ep = self.endpoint(one(include, "resource/Endpoint"), i, "Organization/" + org)
            require(ref == "Endpoint/" + ep and value(match, "fullUrl").endswith("/Organization/" + org)
                    and value(include, "fullUrl").endswith("/" + ref), "links")


def verify(standards, captures):
    guide = Guide(standards)
    matrix = list(itertools.product(("Debug", "Release"), ("10.0.8", "11.0.1"), MODES, CASES))
    required = {captures / c / version / f"{mode}-{scenario}.xml" for c, version, mode, scenario in matrix}
    require(set(captures.rglob("*.xml")) == required, "matrix")
    writer = csv.writer(sys.stdout, lineterminator="\n")
    writer.writerow(["config", "runtime", "mode", "case", "bytes", "sha256", "negative_checks"])
    for config, runtime, mode, case in matrix:
        source = captures / config / runtime / f"{mode}-{case}.xml"
        data = source.read_bytes()
        root = ET.fromstring(data, ET.XMLParser(load_dtd=False, resolve_entities=False, no_network=True))
        guide.check(root, case)

        def reject(element, key, change):
            original = element.attrib[key]
            element.attrib[key] = change
            try:
                guide.check(root, case)
            except (ET.DocumentInvalid, ValueError, KeyError):
                pass
            else:
                raise ValueError(f"mutation accepted in {source} {key}={change}")
            finally:
                element.attrib[key] = original

        negatives = 0
        if case in ("get", "post"):
            reject(one(root, "total"), "value", "50")
            reject(one(root.findall(FHIR + "entry")[1], "search/mode"), "value", "match")
            ep = root.find(FHIR + "entry/" + FHIR + "resource/" + FHIR + "Endpoint")
            reject(one(ep, "connectionType/code"), "value", "ihe-xca-query")
            reject(one(ep, "connectionType/code"), "value", "ihe-xcdr")
            reject(one(ep, "connectionType/system"), "value", CS + "EndpointConnectionType")
            negatives = 5
        else:
            reject(one(root, "name"), "value", "")
            reject(one(root, "address/extension/valueReference/reference"), "value", "#unknown")
            xp = guide.extension(root, "Organization", "PurposesOfUse")
            reject(one(xp, "coding/code"), "value", "TREATMENT")
            reject(one(root, "id"), "value", "other")
            negatives = 4
        writer.writerow([config, runtime, mode, case, len(data), sha256(data).hexdigest(), negatives])


if __name__ == "__main__":
    verify(Path(sys.argv[1]), Path(sys.argv[2]))
