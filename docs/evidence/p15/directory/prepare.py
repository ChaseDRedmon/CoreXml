"""Prepare the independent HL7 validator in an isolated directory with pinned inputs."""
from hashlib import sha256
import json
from pathlib import Path
import shutil
import sys
import tarfile
from lxml import etree as ET

HERE = Path(__file__).resolve().parent
JAR = "ffbde7e60e6a949a0bc6f73461732f06f47fad96e2df13bd95094c83e5143e37"


def manifest(path):
    return {name: digest for digest, name in (line.split("  ") for line in path.read_text().splitlines())}


def prepare(standards, wire, jar, home, output):
    if sha256(jar.read_bytes()).hexdigest() != JAR:
        raise ValueError("HL7 validator")
    packages = home / ".fhir/packages"
    actual = {p.relative_to(packages).as_posix(): sha256(p.read_bytes()).hexdigest()
              for p in packages.glob("*/package/package.json")}
    if actual != manifest(HERE / "packages.sha256"):
        raise ValueError("Use the pinned validator cache")
    for name, digest in manifest(HERE / "standards.sha256").items():
        if sha256((standards / name).read_bytes()).hexdigest() != digest:
            raise ValueError(name)

    output.mkdir()
    inputs, ig = output / "input", output / "guide"
    inputs.mkdir()
    ig.mkdir()
    participants = output / "participants"
    endpoints = output / "endpoints"
    participants.mkdir()
    endpoints.mkdir()
    files = {}
    for path in sorted(wire.glob("*/*/*.xml")):
        target = inputs / "-".join(path.relative_to(wire).parts)
        shutil.copyfile(path, target)
        files[target.name] = sha256(target.read_bytes()).hexdigest()
        if target.name.endswith("-published.xml"):
            shutil.copyfile(target, participants / target.name)
        elif target.name.endswith("-get.xml"):
            bundle = ET.parse(str(target), ET.XMLParser(resolve_entities=False, no_network=True))
            # Validate one of each protocol/transaction pair in every capture.
            for i, node in enumerate(bundle.findall(".//{http://hl7.org/fhir}Endpoint")[:5]):
                (endpoints / f"{target.stem}-{i}.xml").write_bytes(ET.tostring(node))
    if len(files) != 60:
        raise ValueError("incomplete captures")
    (output / "files.json").write_text(json.dumps(files, sort_keys=True, indent=2) + "\n")

    expansions = json.loads((standards / "expansions.json").read_bytes())
    (states,) = [e["resource"] for e in expansions["entry"] if e["resource"]["url"] ==
                 "http://hl7.org/fhir/us/core/ValueSet/us-core-usps-state"]
    if states["version"] != "6.1.0" or len(states["expansion"]["contains"]) != 62:
        raise ValueError("US Core state expansion")
    (ig / "ValueSet-us-core-usps-state.json").write_text(json.dumps(states))

    # Read publication snapshots directly. No automatic package dependency resolution.
    sources = [("us-core.tgz", ("package/StructureDefinition-us-core-organization.json",)),
               ("sequoiaproject.org.tgz", ("package/CodeSystem-", "package/ValueSet-", "package/StructureDefinition-")),
               ("rce.sequoiaproject.org.tgz", ("package/StructureDefinition-",))]
    for archive, names in sources:
        with tarfile.open(standards / archive, "r:gz") as package:
            for item in package:
                if item.isfile() and item.name.startswith(names) and item.name.endswith(".json"):
                    with (ig / Path(item.name).name).open("xb") as copy:
                        copy.write(package.extractfile(item).read())


if __name__ == "__main__":
    prepare(*(Path(p) for p in sys.argv[1:]))
