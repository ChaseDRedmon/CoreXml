"""Check offline FHIR profile validation of the source and all retained HTTP metadata."""
import argparse
from collections import Counter
from hashlib import sha256
import json
from pathlib import Path
import shutil
import subprocess
import xml.etree.ElementTree as ET

NS = "{http://hl7.org/fhir}"
HERE = Path(__file__).resolve().parent
VALIDATOR = "ffbde7e60e6a949a0bc6f73461732f06f47fad96e2df13bd95094c83e5143e37"
MHD = "3002a2593c8592567ba8971890ab23cff1547c5a6e7b106c3f47a115e1077e98"
SOURCE = "6939cbe175c03787e4c10456f8ef88962360ee04ac74aace2f7f41412d5fe39e"
ISSUES = [
    ("warning", "code-invalid", "Terminology_TX_NoValid_2_CC", ".masterIdentifier.type"),
    ("information", "code-invalid", "Terminology_TX_NoValid_15", ".content[0].attachment.contentType"),
    ("warning", "invariant", "http://hl7.org/fhir/StructureDefinition/DomainResource#dom-6", ""),
    ("information", "business-rule", "MSG_DRAFT_SRC_STATUS", ".status"),
]


def require(value, message):
    if not value:
        raise ValueError(message)


def digest(path):
    with path.open("rb") as source:
        return sha256(source.read()).hexdigest()


def expected(path):
    root = ET.parse(path).getroot()
    if root.tag == NS + "DocumentReference":
        refs = ["DocumentReference"]
    else:
        require(root.tag == NS + "Bundle", f"Unexpected document {path}")
        refs = []
        for i, entry in enumerate(root.findall(NS + "entry")):
            reference = entry.find(NS + "resource/" + NS + "DocumentReference")
            key = reference.find(NS + "id").get("value")
            refs.append(f"Bundle.entry[{i}].resource/*DocumentReference/{key}*/")
    return Counter((severity, code, identifier, item + suffix)
                   for item in refs for severity, code, identifier, suffix in ISSUES)


def inspect(outcomes, inputs):
    seen = set()
    counts = Counter()
    for item in json.loads(outcomes.read_text())["entry"]:
        data = item["resource"]
        require(data["resourceType"] == "OperationOutcome", "Unexpected validator output")
        filename, = [e["valueString"] for e in data["extension"] if e["url"].endswith("/operationoutcome-file")]
        name = Path(filename).name
        require(name in inputs and name not in seen, f"Unrecognized outcome {name}")
        seen.add(name)
        findings = Counter()
        allowed = expected(inputs[name])
        if not allowed:
            require(data.get("issue") == [{"severity": "information", "code": "informational",
                                           "details": {"text": "All OK"}}], f"Unexpected empty result for {name}")
            counts["empty_ok"] += 1
            continue
        for issue in data.get("issue", []):
            severity = issue["severity"]
            require(severity in ("information", "warning"), f"{name} failed validation. See {outcomes}.")
            identifier, = [e["valueCode"] for e in issue.get("extension", [])
                           if e["url"].endswith("/operationoutcome-message-id")]
            location, = issue["expression"]
            findings[severity, issue["code"], identifier, location] += 1
            counts[severity] += 1
        require(findings == allowed, f"Changed findings for {name}. See {outcomes}.")
    require(seen == inputs.keys(), f"Missing outcomes: {inputs.keys() - seen}")
    return dict(files=len(seen), errors=0, **counts)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("jar", "package", "home", "output"):
        parser.add_argument(name, type=Path)
    parser.add_argument("runs", type=Path, nargs="+")
    args = parser.parse_args()
    require(digest(args.jar) == VALIDATOR and digest(args.package) == MHD, "Validator or MHD package mismatch")
    packages = args.home / ".fhir/packages"
    pins = {line.split("  ")[1]: line.split("  ")[0] for line in
            (HERE / "packages.sha256").read_text().splitlines()}
    actual = {path.relative_to(packages).as_posix(): digest(path)
              for path in packages.glob("*/package/package.json")}
    require(actual == pins, "Use the pinned package versions in an isolated validator cache.")
    source = HERE / "metadata.xml"
    require(digest(source) == SOURCE, "Unexpected source metadata")
    out = args.output.resolve()
    out.mkdir()
    folder = out / "input"
    folder.mkdir()
    shutil.copyfile(source, folder / "metadata.xml")
    ET.register_namespace("", NS[1:-1])
    for doc in ET.parse(source).iter(NS + "DocumentReference"):
        ET.ElementTree(doc).write(folder / (doc.find(NS + "id").get("value") + ".xml"), encoding="utf-8")
    for index, folder_in in enumerate(args.runs):
        rows = [json.loads(line) for line in (folder_in / "results.ndjson").read_text().splitlines()]
        names = {row["file"] for row in rows}
        require(len(rows) == len(names) == 32 and names == {p.name for p in folder_in.glob("*.xml")},
                f"Incomplete run {folder_in}")
        for row in rows:
            path = folder_in / row["file"]
            require(path.stat().st_size == row["bytes"], "Wrong metadata size")
            shutil.copyfile(path, folder / f"{index}-{path.name}")
    inputs = {p.name: p for p in folder.glob("*.xml")}
    hashes = {name: digest(p) for name, p in sorted(inputs.items())}
    (out / "inputs.json").write_text(json.dumps(hashes, indent=2) + "\n")
    outcome = out / "outcome.json"
    with (out / "validator.log").open("x") as log:
        subprocess.run(["java", f"-Duser.home={args.home.resolve()}", "-XX:ActiveProcessorCount=2", "-Xmx2g",
                        "-jar", str(args.jar.resolve()), str(folder), "-version", "4.0.1", "-tx", "n/a",
                        "-ig", str(args.package.resolve()), "-output", str(outcome)],
                       stdout=log, stderr=subprocess.STDOUT, timeout=600, check=True)
    require(hashes == {name: digest(p) for name, p in inputs.items()}, "Validation inputs changed")
    result = inspect(outcome, inputs)
    print(json.dumps(result))
    (out / "validation.json").write_text(json.dumps(result, indent=2) + "\n")


if __name__ == "__main__":
    main()
