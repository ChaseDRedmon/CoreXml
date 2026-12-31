# CoreXml.CodeLists

> **Package Tier:** **Preview Domain Vertical Companion** (pre-1.0) — bounded industry-format companion tested against synthetic in-repo fixtures; external conformance suites are unbundled. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

NativeAOT-compatible (`IsAotCompatible=true`) OASIS genericode 1.0 streaming reader and Context/Value Association (CVA) 1.0 validator built directly over `Utf8XmlReader`, `CoreXml.XPath`, and `CoreXml.XPath2` targeting `net10.0` and `net11.0`.

> Note: Exact OASIS approval dates for `genericode 1.0` and `CVA 1.0` remain unverified in this repository and should be confirmed against official OASIS records before final release freeze.

## Requirements & Dependencies

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `CoreXml`, `CoreXml.XPath`, and `CoreXml.XPath2` (zero `System.Xml`, XSLT, or third-party runtime dependencies)

## Usage

```csharp
using CoreXml.CodeLists;

CodeListTable currencies = GenericodeReader.Read(gcUtf8Bytes);
bool validUsd = currencies.ContainsCode("USD"u8); // 0 B warm lookup

var tables = new Dictionary<string, CodeListTable>(StringComparer.Ordinal)
{
    ["urn:codes:currency"] = currencies,
};

CvaCompiledDocument compiled = CvaCompiler.Compile(cvaUtf8Bytes, tables);
CvaValidator validator = new(compiled);
CvaValidationResult result = validator.Validate(ublInvoiceUtf8Bytes);
```

## Features

- Streaming `Utf8XmlReader`-based genericode 1.0 (`.gc`) reader rejecting DTD/XXE and enforcing strict byte, depth, column, row, and string limits.
- Immutable `CodeListTable` backed by `FrozenDictionary` and `FrozenSet` with custom alternate `ReadOnlySpan<char>` and `ReadOnlySpan<byte>` lookups so warm lookups allocate `0 B`.
- OASIS CVA 1.0 compiler and validator supporting UBL 2.1-2.4, UN/CEFACT CII, and NIEM contexts over XPath 1.0 and XPath 2.0 with zero XSLT dependency.
- Fails closed on DTD/XXE, missing value-list references, cyclic `Include` references, and `xslt`/`xslt2`/`xslt3` bindings; skips foreign/unknown child elements safely without truncating tables or rules.

## Documentation

- [OASIS genericode 1.0](https://docs.oasis-open.org/codelist/cs-genericode-1.0/doc/oasis-code-list-representation-genericode.html)
- [OASIS CVA 1.0](https://docs.oasis-open.org/codelist/ContextValueAssociation/v1.0/cs02/ContextValueAssociation-v1.0-cs02.html)
- [Repository](https://github.com/ChaseDRedmon/CoreXml)
