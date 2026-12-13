"""Offline acceptance check for the one synthetic CCD in this directory."""

import argparse
import hashlib
import io
import json
import os
import re
import shutil
import subprocess
import tempfile
import xml.etree.ElementTree as ET
from collections import Counter
from pathlib import Path


HERE = Path(__file__).resolve().parent
SVRL = "{http://purl.oclc.org/dsdl/svrl}"
XSI_TYPE = "{http://www.w3.org/2001/XMLSchema-instance}type"
CDA = "urn:hl7-org:v3"
DOC = "/ClinicalDocument"


def require(condition, message):
    if not condition:
        raise ValueError(message)


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def write_json(path, value):
    with path.open("x", encoding="utf-8") as output:
        json.dump(value, output, indent=2)
        output.write("\n")


def parse(data):
    # This finite UTF-8 profile has no DTD. Reject before invoking any native reader.
    data.decode("utf-8-sig")
    require(b"<!DOCTYPE" not in data and b"\0" not in data, "Unexpected DTD or NUL")
    # ElementTree expands attribute names but leaves QName *values* lexical.
    scopes = [{}]
    declarations = {}
    events = ET.iterparse(io.BytesIO(data), events=("start-ns", "start", "end"))
    for event, item in events:
        if event == "start-ns":
            declarations[item[0]] = item[1]
        elif event == "end":
            scopes.pop()
        else:
            scopes.append(scopes[-1] | declarations)
            declarations = {}
            if XSI_TYPE in item.attrib:
                prefix, _, name = item.attrib[XSI_TYPE].strip().rpartition(":")
                require(prefix in scopes[-1], f"Unbound type prefix {prefix!r}")
                item.set(XSI_TYPE, f"{{{scopes[-1][prefix]}}}{name}")
    return events.root


def check_fields(root, fields, edited=False):
    # Explicit prefixes leave numeric predicates like [1] unqualified in ElementPath.
    ns = {"c": fields["elementNamespace"]}

    def select(element, path):
        if path == ".":
            return [element]
        return element.findall("/".join("c:" + step for step in path.split("/")), ns)

    require(root.tag == f"{{{CDA}}}ClinicalDocument", f"Unexpected root {root.tag}")
    title = fields["editedTitle" if edited else "title"]
    require(root.findtext("c:title", namespaces=ns) == title, f"{DOC}/title expected {title!r}")
    for group, entries in fields["groups"].items():
        parents = select(root, group)
        require(len(parents) == 1, f"{DOC}/{group} expected exactly one parent")
        for path, expected in entries.items():
            nodes = select(parents[0], path)
            key = f"{DOC}/{group}/{path}".replace("/./", "/")
            require(len(nodes) <= 1, f"{key} occurs {len(nodes)} times")
            actual = nodes[0].attrib if nodes else None
            require(actual == expected, f"{key} expected {expected}, found {actual}")


def compare_tree(before, after, path=DOC):
    # Also cover fields outside the selection. Only inter-element indentation is ignorable.
    require(before.tag == after.tag, f"{path} found element {after.tag}")
    require(before.attrib == after.attrib, f"{path} attributes {before.attrib} became {after.attrib}")
    require(len(before) == len(after), f"{path} child count {len(before)} became {len(after)}")
    if len(before):
        require(not (before.text or "").strip() and not (after.text or "").strip(), f"{path} mixed text")
    else:
        require(before.text == after.text, f"{path} text {before.text!r} became {after.text!r}")
    indexes = Counter()
    for left, right in zip(before, after):
        indexes[left.tag] += 1
        child = f"{path}/{left.tag.removeprefix('{' + CDA + '}')}[{indexes[left.tag]}]"
        compare_tree(left, right, child)
        require(not (left.tail or "").strip() and not (right.tail or "").strip(), f"{child} tail")


def change(data, old, new):
    require(data.count(old) == 1, f"Mutation requires one occurrence of {old!r}")
    return data.replace(old, new)


def field_controls(source, fields):
    # Equivalent prefix changes belong to the semantic oracle. The official vital
    # sign rule separately compares the literal characters PQ in the raw XML.
    value = b'xsi:type="PQ" value="170.50"'
    alias = b'xmlns:v="urn:hl7-org:v3" xsi:type="v:PQ" value="170.50"'
    equivalent = change(source, value, alias)
    check_fields(parse(equivalent), fields)
    compare_tree(parse(source), parse(equivalent))
    cases = (
        (source, b'code="8302-2" codeSystem="2.16.840.1.113883.6.1"',
         b'code="8302-2" codeSystem="2.16.840.1.113883.6.2"', "/observation/code"),
        (equivalent, b'xmlns:v="urn:hl7-org:v3"', b'xmlns:v="urn:wrong"', "/observation/value"),
        (source, b'value="170.50"', b'value="170.5"', "/observation/value"),
        (source, b'unit="kg"', b'unit="g"', "/observation/value"),
        (source, b'4.119"/>', b'4.119" extension="2015-08-01"/>', "/author/templateId"),
        (source, b'<raceCode nullFlavor="ASKU"/>', b'', "/patient/raceCode"),
        (source, b'<raceCode ', b'<maritalStatusCode nullFlavor="UNK"/><raceCode ', "/patient/maritalStatusCode"),
        (source, b'19920517', b'199205', "/patient/birthTime"),
    )
    detected = []
    for data, old, new, path in cases:
        try:
            check_fields(parse(change(data, old, new)), fields)
        except ValueError as error:
            require(path in str(error), f"Wrong mutation diagnosis {error}")
            detected.append(str(error))
        else:
            raise ValueError(f"Undetected mutation at {path}")
    return detected


def read_report(path, phase, pin):
    report = ET.parse(path).getroot()
    require(report.tag == SVRL + "schematron-output" and report.get("phase") == phase,
            f"Unexpected report {path}")
    require(len(report.findall(SVRL + "active-pattern")) == pin["activePatterns"],
            f"Incomplete {phase} phase")
    fired = Counter(e.get("id") for e in report.findall(SVRL + "fired-rule"))
    require(fired[pin["requiredCcdFiredRule"]] == 1, f"CCD rule missing in {phase}")
    vital = "r-urn-hl7ii-2.16.840.1.113883.10.20.22.4.27-2014-06-09-"
    require(fired[vital + phase] == 2, f"Vital signs rules missing in {phase}")
    if phase == "errors":
        organizer = "r-urn-hl7ii-2.16.840.1.113883.10.20.22.4.26-2.1-only"
        require(fired[organizer] == 1, "Expected the R2.1-only organizer rule")
    diagnostics = []
    for failure in report.findall(SVRL + "failed-assert"):
        location = failure.attrib["location"]
        diagnostics.append({
            "severity": phase,
            "id": failure.attrib["id"],
            "location": location,
            "test": failure.attrib["test"],
            "message": "".join(failure.find(SVRL + "text").itertext()).strip(),
        })
    return diagnostics


def by_path(diagnostics, severity):
    # Shorten only paths in the CDA namespace. Retain indexes and repeated diagnostics.
    result = {}
    for item in diagnostics:
        if item["severity"] != severity:
            continue
        path = re.sub(r"\*\[local-name\(\)='(\w+)' and namespace-uri\(\)='urn:hl7-org:v3'\]",
                      r"\1", item["location"])
        result.setdefault(path, []).append(item["id"])
    return {path: sorted(ids) for path, ids in result.items()}


class Validator:
    def __init__(self, cache, out, work):
        self.cache = cache
        self.out = out
        self.work = work
        self.executables = {}
        self.pin = json.loads((out / "validator.json").read_text(encoding="utf-8"))
        self.warnings = json.loads((out / "warnings.json").read_text(encoding="utf-8"))

    def run(self, name, args, stdout, expected_status=0):
        cwd = self.out if name == "serializer" else self.cache
        if args[0] in self.executables:
            args = [self.executables[args[0]], *args[1:]]
        with stdout.open("xb") as output, (self.out / f"{name}.stderr").open("xb") as errors:
            result = subprocess.run(args, cwd=cwd, stdout=output, stderr=errors,
                                    env=os.environ | self.pin["environment"], check=False)
        with (self.out / "commands.jsonl").open("a", encoding="utf-8") as log:
            print(json.dumps({"name": name, "cwd": str(cwd), "argv": args,
                              "status": result.returncode, "stdoutSha256": digest(stdout)}), file=log)
        stderr = (self.out / f"{name}.stderr").read_text(encoding="utf-8").strip()
        require(result.returncode == expected_status, f"{name} exited {result.returncode}: {stderr}")
        return stderr

    def prepare(self):
        for name, expected in self.pin["files"].items():
            require(digest(self.cache / name) == expected, f"Wrong SHA-256 for {name}")
        for name, pin in self.pin["tools"].items():
            binary = shutil.which(name)
            require(binary and digest(Path(binary)) == pin["sha256"], f"Missing or changed {name}")
            self.executables[name] = str(Path(binary).resolve())
            log = self.out / f"{name}.version"
            stderr = self.run(name, [name, "--version"], log)
            version = log.read_text(encoding="utf-8") or stderr
            banner = version.splitlines()[0].replace(self.executables[name], name, 1)
            require(banner == pin["version"], f"Unexpected version {version}")

        # document('voc.xml') resolves relative to the compiled stylesheet.
        (self.work / "voc.xml").symlink_to(self.cache / "voc.xml")
        for phase, pin in self.pin["phases"].items():
            compiled = self.work / f"{phase}.xsl"
            args = [s.format(phase=phase) for s in self.pin["commands"]["compile"]]
            stderr = self.run(f"compile-{phase}", args, compiled)
            require(not stderr, stderr)
            require(digest(compiled) == pin["compiledXslSha256"], f"Unexpected {phase} XSLT")

    def schema(self, path, invalid=False):
        args = [s.format(input=str(path)) for s in self.pin["commands"]["schema"]]
        stderr = self.run(f"{path.stem}-schema", args, self.out / f"{path.stem}.schema", 3 if invalid else 0)
        if invalid:
            require("Schemas validity error" in stderr, f"Missing expected schema error: {stderr}")
        else:
            require(stderr == f"{path} validates", f"Unexpected schema diagnostics: {stderr}")

    def validate(self, path, expected_errors=None):
        root = parse(path.read_bytes())
        self.schema(path)
        diagnostics = []
        for phase, pin in self.pin["phases"].items():
            args = [s.format(input=str(path), phase=str(self.work / phase))
                    for s in self.pin["commands"]["evaluate"]]
            report = self.out / f"{path.stem}.{phase}.svrl"
            stderr = self.run(f"{path.stem}-{phase}", args, report)
            require(not stderr, f"{report} diagnostics: {stderr}")
            diagnostics.extend(read_report(report, phase, pin))
        write_json(self.out / f"{path.stem}.diagnostics.json", diagnostics)
        errors = by_path(diagnostics, "errors")
        warnings = by_path(diagnostics, "warnings")
        require(errors == (expected_errors or {}), f"{path.name} unexpected required assertions {errors}")
        require(warnings == self.warnings, f"{path.name} unexpected warning baseline {warnings}")
        return root


def qualify_input(validator, fields):
    out = validator.out
    document = out / "ccd.xml"
    require(digest(document) == fields["inputSha256"], "Synthetic input hash mismatch")
    source = document.read_bytes()
    root = validator.validate(document)
    check_fields(root, fields)
    detected = field_controls(source, fields)

    schema_control = out / "missing-type.xml"
    schema_control.write_bytes(change(source, b'<typeId root="2.16.840.1.113883.1.3" extension="POCD_HD000040"/>', b""))
    validator.schema(schema_control, invalid=True)

    rule_control = out / "wrong-code.xml"
    rule_control.write_bytes(change(source, b'code="34133-9"', b'code="00000-0"'))
    validator.validate(rule_control, {DOC: ["a-1198-17181"]})

    # Independently valid yet semantically different. Only the offset changed.
    offset = out / "changed-offset.xml"
    offset.write_bytes(change(source, b'<effectiveTime value="20250926103045-0400"/>',
                              b'<effectiveTime value="20250926103045-0500"/>'))
    different = validator.validate(offset)
    try:
        check_fields(different, fields)
    except ValueError as error:
        require(f"{DOC}/effectiveTime" in str(error), f"Unexpected offset diagnosis {error}")
        detected.append(str(error))
    else:
        raise ValueError("The offset mutation passed the field manifest")
    write_json(out / "detected-field-changes.json", detected)
    return root


def roundtrip(validator, dll, original, fields):
    out = validator.out
    require(dll.name == "CcdaValidation.dll" and dll.is_file(), f"Missing serializer {dll}")
    write_json(out / "assemblies.json", {name: digest(dll.parent / name)
                                         for name in (dll.name, "System.Text.Xml.dll")})
    stderr = validator.run("serializer", ["dotnet", str(dll), str(out / "ccd.xml"), str(out)],
                           out / "serializer.log")
    require(not stderr, stderr)
    require(digest(out / "ccd.xml") == fields["inputSha256"], "Input changed during serialization")
    for edited in (False, True):
        if edited:
            original.find(f"{{{CDA}}}title").text = fields["editedTitle"]
        for mode in ("reflection", "generated"):
            path = out / (mode + ("-edited" if edited else "") + ".xml")
            actual = validator.validate(path)
            try:
                check_fields(actual, fields, edited)
                compare_tree(original, actual)
            except ValueError as error:
                raise ValueError(f"{path.name} {error}") from error


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True, help="Fresh directory outside the cache")
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--input-only", action="store_true", help="No serializer execution")
    mode.add_argument("--serializer", type=Path, help="Built CcdaValidation.dll")
    args = parser.parse_args()
    cache = args.cache.resolve(strict=True)
    out = args.out.resolve()
    require(not out.is_relative_to(cache), "Evidence must be outside the immutable cache")
    out.mkdir()
    try:
        for name in ("validator.json", "warnings.json", "fields.json", "ccd.xml", "validate.py"):
            shutil.copyfile(HERE / name, out / name)
        fields = json.loads((out / "fields.json").read_text(encoding="utf-8"))
        with tempfile.TemporaryDirectory(dir=out) as work:
            validator = Validator(cache, out, Path(work))
            validator.prepare()
            root = qualify_input(validator, fields)
            if args.serializer:
                roundtrip(validator, args.serializer.resolve(), root, fields)
        hashes = {p.name: digest(p) for p in sorted(out.iterdir()) if p.is_file()}
        write_json(out / "sha256.json", hashes)
    except Exception as error:
        (out / "status").write_text(f"FAIL {error}\n", encoding="utf-8")
        raise
    result = "PASS input and controls" if args.input_only else "PASS input, controls and four outputs"
    (out / "status").write_text(result + "\n", encoding="utf-8")
    print(result)


if __name__ == "__main__":
    main()
