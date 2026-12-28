# CoreXml.Trivia

> **Package Tier:** **Preview Platform / Protocol Companion** (pre-1.0) — opt-in companion built on Core Tier primitives; APIs may evolve more rapidly before 1.0. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

Lossless, trivia-preserving, NativeAOT-compatible (`IsAotCompatible=true`) UTF-8 XML document model and minimal-diff span patcher built on `CoreXml`'s `Utf8XmlReader`, targeting `net10.0` and `net11.0`.

## Requirements & Dependencies

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `CoreXml` only (zero `System.Xml` runtime usage or reflection dependencies)

## Usage

```csharp
using CoreXml.Trivia;

XmlTriviaDocument doc = XmlTriviaDocument.Parse(
    """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><Version>1.0.0</Version></PropertyGroup></Project>""");

XmlTriviaElement version = doc.Root.Element("PropertyGroup")!.Element("Version")!;
byte[] patched = new XmlSpanPatcher(doc)
    .ReplaceElementText(version, "1.0.1")
    .ToUtf8Bytes();
```

## Features

- Byte-for-byte lossless UTF-8 round-tripping: preserves BOM, XML declaration quote/spacing/encoding/standalone attributes, comments, processing instructions, attribute ordering/quoting/multiline indentation, `<Foo/>` vs `<Foo></Foo>`, entity spellings (`&amp;` vs `&#38;` vs `&#x26;`), and mixed CRLF/LF newlines.
- Strict fail-closed validation via `Utf8XmlReader`: DTDs are unconditionally rejected (`AllowDtd` is always `false`), strict UTF-8 & BOM checks, and configurable `MaxDepth`, `MaxAttributes`, `MaxNameLength`, and `MaxInputBytes` quotas.
- Minimal-diff span patching (`XmlSpanPatcher`): untouched byte ranges are copied verbatim without re-serialization. Values are escaped for XML, inserted fragments are validated with `Utf8XmlReader` (`FragmentMode = true`), and overlapping edits are rejected fail-closed.
- Zero-reflection, lazy string decoding, and NativeAOT compatibility (`IsAotCompatible=true`).

## Documentation

- [Repository](https://github.com/ChaseDRedmon/CoreXml)
