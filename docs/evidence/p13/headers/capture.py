"""Keep one success and one mandatory-header failure per binding from a passing TRX."""
import re
import sys
from pathlib import Path
from xml.etree import ElementTree as xml


def captures(trx):
    result = {}
    for test in xml.parse(trx).iterfind(".//{*}UnitTestResult"):
        if "TargetedHeaderTests.Live_service_" not in test.attrib["testName"]:
            continue
        if test.attrib["outcome"] != "Passed":
            raise ValueError("Wire test failed")
        output = test.findtext("{*}Output/{*}StdOut", "")
        for case in re.split(r"(?m)(?=^(?:stock|reflection|generated)/)", output):
            if not case.startswith(("generated/known ", "generated/unknown-mandatory ")):
                continue
            prefix = "soap12" if "application/soap+xml" in case else "soap11"
            suffix = "success" if case.startswith("generated/known ") else "fault"
            name = prefix + "-" + suffix + ".txt"
            if name in result:
                raise ValueError("Use exactly one TRX file")
            case = re.sub(r"http://127\.0\.0\.1:\d+/", "http://127.0.0.1:1/", case)
            ids = set(re.findall(r"urn:uuid:[0-9a-f-]{36}", case))
            if len(ids) != (1 if prefix == "soap12" else 0):
                raise ValueError("Expected one correlated WS-Addressing ID only on SOAP 1.2")
            for value in ids:
                case = case.replace(value, "urn:uuid:00000000-0000-4000-8000-000000000001")
            result[name] = "\n".join(line.rstrip() for line in case.splitlines()) + "\n"
    if len(result) != 4:
        raise ValueError("Missing success or mandatory-header fault capture")
    return result


if __name__ == "__main__":
    for filename, text in captures(Path(sys.argv[1])).items():
        with (Path(sys.argv[2]) / filename).open("x", encoding="utf-8") as stream:
            stream.write(text)
