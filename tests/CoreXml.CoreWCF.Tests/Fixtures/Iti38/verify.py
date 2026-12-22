"""Offline schema check for the five independent registry responses."""
from hashlib import sha256
from pathlib import Path
import sys
from lxml import etree

PINS = {
    "rim.xsd": "c8f49efd7148864066041443450f27b27a134c73ef910b4a258e899c8bc35e34",
    "rs.xsd": "801b5c3d7721dcb6b397ef5b59218931f6733a818c5f216f13a02e85f478b354",
    "query.xsd": "18bf490afacf6ad5a702b466ebb32ede375ff1e93d757a7c9c62d7783674be0e",
    "xml.xsd": "61960fb3131e38022caad5360e2f33a3382578ab3c80cd58bd74320ede61b20c",
}


class RegistrySchemas(etree.Resolver):
    def __init__(self, cache):
        self.inputs = {}
        for name, digest in PINS.items():
            raw = (cache / name).read_bytes()
            if sha256(raw).hexdigest() != digest:
                raise ValueError(f"Incorrect schema hash for {name}")
            self.inputs[name] = raw

    def resolve(self, url, public_id, context):
        name = url.rsplit("/", 1)[-1]
        if name not in self.inputs:
            raise ValueError(f"Unpinned import {url}")
        return self.resolve_string(self.inputs[name], context, base_url=url)


def validate(cache):
    parser = etree.XMLParser(no_network=True, load_dtd=False, resolve_entities=False)
    parser.resolvers.add(RegistrySchemas(cache))
    schema = etree.XMLSchema(etree.parse("query.xsd", parser))
    for name in ("Consolidated", "TwoReferences", "Failure", "Empty", "NoHome"):
        raw = Path(__file__).with_name(name + ".xml").read_bytes()
        node = etree.fromstring(raw, parser)
        schema.assertValid(node)
        print(name, sha256(raw).hexdigest())
        if name == "NoHome":
            # Missing home is detected at the gateway. Missing id is a schema error.
            ref = node.find(".//{urn:oasis:names:tc:ebxml-regrep:xsd:rim:3.0}ObjectRef")
            del ref.attrib["id"]
            if schema.validate(node):
                raise ValueError("Invalid ObjectRef without id was accepted")


if __name__ == "__main__":
    validate(Path(sys.argv[1]))
