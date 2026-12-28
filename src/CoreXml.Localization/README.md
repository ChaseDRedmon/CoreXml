# CoreXml.Localization

> **Package Tier:** **Preview Domain Vertical Companion** (pre-1.0) — bounded industry-format companion tested against synthetic in-repo fixtures; external conformance suites are unbundled. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

Fail-closed, minimal-diff, NativeAOT-compatible (`IsAotCompatible=true`) localization XML readers and editors built on `CoreXml` and `CoreXml.Trivia`.

## Requirements & Dependencies

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `CoreXml`, `CoreXml.Trivia` (zero external runtime NuGet packages, zero `System.Xml` runtime usage, zero reflection)

## Features

- **`ResxSafeReader` & `ResxSafeWriter`:** Reads and writes string, allowlisted primitive, and repository-contained `ResXFileRef` entries. Permanently rejects `application/x-microsoft.net.object.binary.base64`, `soap.base64`, `bytearray.base64`, unknown mimetypes, and arbitrary `TypeConverter` deserialization fail-closed.
- **`Xliff12Document` & `Xliff2Document`:** Supports OASIS XLIFF 1.2 and 2.0/2.1/2.2, inline codes (`<ph>`, `<g>`, `<x>`, `<pc>`, `<sc>`, `<ec>`), `xml:space="preserve"`, BCP-47 language tag validation, and trivia-preserving minimal-diff edits.
- **`AndroidResourceXmlEditor`:** Supports `android:`, `app:`, `tools:`, and `<xliff:g>` placeholders with Android apostrophe, quote, `@`, `?`, and `%1$s` escaping rules. Rejects binary Android AXML payloads (`0x00080003` / `03 00 08 00`) with `AndroidBinaryXmlException`.
- **Fail-closed security:** DTD/XXE payloads are unconditionally rejected.

## Documentation

- [Repository](https://github.com/ChaseDRedmon/CoreXml)
