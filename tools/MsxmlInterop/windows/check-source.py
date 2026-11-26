"""Source-only pin/oracle check; does not compile or execute the comparator."""
import hashlib
import pathlib
import re

root = pathlib.Path(__file__).resolve().parents[3]
doc = (root / "docs/MSXML-INTEROP.md").read_text(encoding="utf-8")
source = (pathlib.Path(__file__).parent / "Program.cs").read_text(encoding="utf-8")
names = ["order.xsd", "valid.xml", "invalid-order.xml", "invalid-value.xml", "bad-schema.xsd"]
blocks = re.findall(r"```xml\n(.*?)```", doc, re.S)
assert len(blocks) == len(names)
for name, block in zip(names, blocks):
    raw = block.encode("utf-8")
    assert raw.endswith(b"\n") and b"\r" not in raw and not raw.startswith(b"\xef\xbb\xbf")
    digest = hashlib.sha256(raw).hexdigest()
    assert f'["{name}"] = "{digest}"' in source, name
    fixture = pathlib.Path(__file__).parent.parent / "fixtures" / name
    assert fixture.is_file(), f"required shared fixture absent: {fixture}"
    assert fixture.read_bytes() == raw, name
    print(f"PASS literal/pin/shared file {name}: {digest}")
assert 'doc.load(' not in source and 'loadXML(xml)' in source
assert '"terminal-aggregate"' in source and 'code = 4' in source
assert '"loadXML/parseError consistency"' in source
assert 'observed.SequenceEqual(expectedValues)' in source
assert '"observed-load-rejection"' in source and '"schema-invalid"' not in source
assert 'stage = "cache-activation"' in source
assert 'No verified unresolved-type HRESULT oracle pinned' in source
assert '"--authorized-external-containment"' in source
print("PASS source-only checks; SDK, Linux control and Windows execution UNRUN")
