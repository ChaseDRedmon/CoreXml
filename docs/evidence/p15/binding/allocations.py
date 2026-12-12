"""Reduce allocation samples by object type and the nearest library frame."""
from collections import Counter
import csv
import json
from pathlib import Path
import re
import sys

ROOT = Path(sys.argv[1])
writer = csv.writer(sys.stdout, lineterminator="\n")
writer.writerow(("runtime", "mode", "events", "lost", "ticks", "presence", "enumerator",
                 "builder_map", "element_closure", "subtree_callback"))
for runtime in ("net10.0", "net11.0"):
    for mode in ("stock", "generated", "reflection"):
        name = runtime + "-" + mode
        events, lost, ticks = map(int, re.fullmatch(
            r"Total (\d+) lost (\d+)\s+Allocation ticks (\d+)\s*",
            (ROOT / (name + ".counts")).read_text()).groups())
        tally = Counter()
        with (ROOT / (name + ".ndjson")).open() as stream:
            for line in stream:
                sample = json.loads(line)
                tally["ticks"] += 1
                caller = next((c.split("(")[0] for c in sample["calls"] if c and c.startswith("System.Text.Xml.")), "")
                obj = sample["TypeName"] or ""
                if caller == "System.Text.Xml.XmlSerializer.ReadObject":
                    if obj == "System.Boolean[]":
                        tally["presence"] += 1
                    if obj.startswith("System.SZGenericArrayEnumerator") and obj.endswith("Metadata.XmlPropertyInfo]"):
                        tally["enumerator"] += 1
                    if obj.startswith("System.Collections.Generic.Dictionary") and "System.Text.Xml.CollectionShape" in obj:
                        tally["builder_map"] += 1
                if caller == "System.Text.Xml.XmlSerializer.WriteElementCore" and obj.startswith("<>c__DisplayClass"):
                    tally["element_closure"] += 1
                if caller == "System.Text.Xml.CoreXmlSubtreeReader.ReadContentAsString" and obj.startswith("System.Func"):
                    tally["subtree_callback"] += 1
        if lost or ticks != tally["ticks"] or not ticks:
            raise ValueError(name)
        writer.writerow((runtime, mode, events, lost, ticks, tally["presence"], tally["enumerator"],
                         tally["builder_map"], tally["element_closure"], tally["subtree_callback"]))
