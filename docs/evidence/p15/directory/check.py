"""Fail closed on missing reports, malformed outcomes, unexpected resources and HL7 errors."""
from collections import Counter
import csv
import json
from pathlib import Path
import sys

out = Path(sys.argv[1])
writer = csv.writer(sys.stdout, lineterminator="\n")
writer.writerow(["batch", "severity", "code", "identifier", "count"])
errors = 0
for batch, expected in (("input", 60), ("participants", 12), ("endpoints", 60)):
    files = {f.name for f in (out / batch).glob("*.xml")}
    data = json.loads((out / (batch + ".json")).read_text())
    if len(files) != expected or data["resourceType"] != "Bundle":
        raise ValueError(batch)
    findings = Counter()
    for item in data["entry"]:
        outcome = item["resource"]
        if outcome["resourceType"] != "OperationOutcome" or not outcome["issue"]:
            raise ValueError("unexpected result")
        (path,) = [e["valueString"] for e in outcome["extension"] if e["url"].endswith("/operationoutcome-file")]
        files.remove(Path(path).name)
        for issue in outcome["issue"]:
            level = issue["severity"]
            if level not in ("warning", "information"):
                errors += 1
                if errors <= 4:
                    print(batch, Path(path).name, issue["details"]["text"], file=sys.stderr)
            label = next((e["valueCode"] for e in issue.get("extension", [])
                          if e["url"].endswith("/operationoutcome-message-id")), issue["code"])
            findings[level, issue["code"], label] += 1
    if files:
        raise ValueError(files)
    for (level, code, identifier), count in sorted(findings.items()):
        writer.writerow([batch, level, code, identifier, count])
if errors:
    raise ValueError(f"{errors} validation errors")
