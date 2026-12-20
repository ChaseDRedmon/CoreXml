# System.Text.Xml.Xbrl

NativeAOT-compatible (`IsAotCompatible=true`) XBRL companion library for `System.Text.Xml` targeting `net10.0` and `net11.0`.

> **Conformance note:** This package provides an offline, bounded subset for synthetic taxonomies, instances, iXBRL 1.1 extraction, OIM 1.0 JSON/CSV round-trips, XDT 1.0 dimension checks, and XPath 2.0 Formula/Table Linkbase evaluation. It does not claim official XBRL International certification. External regulatory suites (such as EBA v5.8+ DPM packages) remain to be verified separately.

## Requirements & Dependencies

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `System.Text.Xml`, `System.Text.Xml.Packaging.Zip`, `System.Text.Xml.Catalogs`, `System.Text.Xml.Linking`, `System.Text.Xml.Json`, `System.Text.Xml.Schema`, and `System.Text.Xml.XPath2` (zero `System.Xml` DOM/reader/writer or third-party runtime dependencies)

## Features

- **Taxonomy Package 1.0 (`XbrlTaxonomyPackageReader`):** Reads ZIP taxonomy packages through `XmlZipPackageReader` with zip-slip, decompression-bomb, duplicate-entry, case-collision, symlink, and nested-archive guards. Parses `META-INF/taxonomyPackage.xml` and `META-INF/catalog.xml` with zero network I/O.
- **Catalog-Only DTS Loader (`XbrlDtsLoader`):** Resolves `xs:import`, `xs:include`, `link:linkbaseRef`, `link:schemaRef`, and `xsi:schemaLocation` strictly through an OASIS catalog virtual container. Blocks unmapped remote URIs (`http://`, `https://`, `ftp://`, `file://`, UNC) and resolves XLink arc overrides and prohibitions via `XLinkGraph.ResolveArcOverrides`.
- **Exact-Decimal Instance Reader & Writer (`XbrlInstanceReader`, `XbrlInstanceWriter`):** Streaming UTF-8 reader and writer preserving exact lexical decimal values (with zero binary `float`/`double` rounding), units, periods, contexts, dimensions, and footnotes. Refuses DTD/XXE payloads.
- **XBRL Dimensions 1.0 (`XdtDimensionValidator`):** Validates explicit and typed dimensions against `all` and `notAll` hypercubes (open and closed), domain membership, and default members.
- **Inline XBRL 1.1 (`InlineXbrlExtractor`):** Extracts `ix:nonFraction` and `ix:nonNumeric` facts with cycle- and depth-guarded `continuedAt` chains, `ix:exclude` handling, `escape="true"`, exact decimal `sign`/`scale`, common `ixt` format transforms, and mandatory `xml:lang` checks on `ix:nonNumeric`.
- **OIM 1.0 Conversion (`OimConverter`):** Lossless `xBRL-XML` <-> `xBRL-JSON` and `xBRL-CSV` conversion built directly on `Utf8JsonWriter`/`Utf8JsonReader` with zero reflection or dynamic code. Note: `xBRL-CSV` intentionally preserves raw leading `-`, `+`, and `=` characters for lossless OIM interchange (no silent spreadsheet-formula rewriting).
- **Formula 1.0 & Table Linkbase 1.0 Subset (`XbrlFormulaEvaluator`, `XbrlTableRenderer`):** Evaluates value, existence, and consistency assertions and renders tabular views using `System.Text.Xml.XPath2` with exact `xs:decimal` arithmetic.

## Documentation

- [Repository](https://github.com/ChaseDRedmon/System.Text.Xml)
- [XBRL Specifications](https://specifications.xbrl.org/)
