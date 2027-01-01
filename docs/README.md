# CoreXml Documentation Hub

Welcome to the documentation index for `CoreXml` (`0.5.0` pre-release, SDK `11.0.101`, 52 `src/*` projects / **51** packable NuGet packages targeting `net10.0` and `net11.0` — 50 on `net10.0`, all 51 on `net11.0`, strong-name signed with `PublicKeyToken=cb1b1974a756f606`).

---

## Core Guides

- [Getting Started](GETTING-STARTED.md) — choosing a package, referencing, defining contracts, options, and source generation.
- [Runnable Samples](../samples/README.md) — copy-pasteable projects covering ASP.NET Core, CoreWCF + WS-Security, NativeAOT, streaming pipes, XMLDSig/SAML 2.0, FHIR R4, and ISO 20022.
- [Migration Guide](MIGRATION.md) — side-by-side Before/After guides for `System.Xml`, `DataContractSerializer`, `XDocument`/`XmlDocument`, and `SignedXml`.
- [Package Catalog & Tiers](PACKAGES.md) — all 51 packable NuGet packages grouped into Core Tier (10), Preview Companions (19), and Domain Vertical Companions (22).
- [Feature Map & Guide](FEATURES.md) — capability matrix, reading/writing, UTF-8 token APIs, `XmlElementNode` editable trees, wildcards, collections, dictionaries, scalars, `DataContract`, polymorphism, and async streaming.
- [XML Cryptography & SOAP Security](CRYPTOGRAPHY.md) — streaming Exc-C14N / C14N 1.0 / C14N 1.1, XPath Filter 2.0, XMLDSig 1.1, XML Encryption 1.1, post-quantum ML-DSA/ML-KEM, quarantined legacy interop, IHE XUA SAML 2.0, WS-Security 1.1.1, WS-Trust 1.3/1.4, and SwA/MTOM attachments.
- [Conformance & BCL Parity](CONFORMANCE.md) — XML 1.0/1.1 profiles, W3C 20130923 corpus setup, test coverage, and intentional `System.Xml` divergences (`DIV-01`–`DIV-10`).
- [Benchmarks Overview](BENCHMARKS.md) — cross-language PubMed, E2E HTTP/MVC/CoreWCF, serializer/DOM, companion, cryptography, and SIMD comparisons.
- [Engineering Workflow](ENGINEERING.md) — SDK/TFM policy, zero-`#if` multi-targeting, PublicApiAnalyzers, NativeAOT/trim checks, fuzzing runbook, and signed release provenance.
- [Pre-Deployment & Release Checklist](RELEASE-CHECKLIST.md) — 10-stage verification runbook covering unit, integration, CoreWCF, W3C conformance, fuzzing, packaging/NativeAOT, benchmarks, docs/wiki sync, and release publishing.
- [Regulated Healthcare & Enterprise Hardening](REGULATED-HARDENING.md) — managed .NET SC-4 memory boundaries, library vs. host/OS controls, FIPS/HSM/SIEM checklist, and non-certification disclaimer.
- [Roslyn Analyzers, Code Fixes & Migration](analyzers/README.md) — 147 diagnostics (`CXML1001`–`CXML8203`, `CXML9001`–`CXML9009`), 12 generator diagnostics (`CXMLG001`–`CXMLG012`), 87 automated code fixes, `.editorconfig` migration presets, and per-rule documentation.

---

## Package Documentation

### Core & Tooling
- [CoreXml](../src/CoreXml/README.md) — [Getting Started](GETTING-STARTED.md) · [Features & UTF-8 Tokens](FEATURES.md)
- [CoreXml.SourceGeneration](../src/CoreXml.SourceGeneration/README.md) — [Source Generation Setup](GETTING-STARTED.md#5-source-generation-optional)
- [CoreXml.Analyzers](../src/CoreXml.CodeFixes/README.md) — [Analyzer Index & Migration Presets](analyzers/README.md)

### Web, HTTP, SOAP & Messaging
- [CoreXml.Http](../src/CoreXml.Http/README.md) — `XmlContent`, `HttpClient`, and `HttpContent` extensions
- [CoreXml.AspNetCore](../src/CoreXml.AspNetCore/README.md) — ASP.NET Core MVC streaming formatters
- [CoreXml.CoreWCF](../src/CoreXml.CoreWCF/README.md) — CoreWCF SOAP 1.1/1.2, `DataContract`, streaming MTOM/XOP, WS-Addressing 1.0, and typed SOAP faults
- [CoreXml.Wsdl](../src/CoreXml.Wsdl/README.md) — offline WSDL 1.1/2.0 parser and AOT DTO/client stub generator
- [CoreXml.ReliableMessaging](../src/CoreXml.ReliableMessaging/README.md) — WS-ReliableMessaging 1.1/1.2 header codec and sequence state machine
- [CoreXml.As4](../src/CoreXml.As4/README.md) — OASIS ebMS 3.0 / eDelivery AS4 (1.15 & 2.0) messaging and NRR receipts

### Security, Cryptography & Trust
- [CoreXml.Cryptography](../src/CoreXml.Cryptography/README.md) — canonicalization, XMLDSig 1.1, XPath Filter 2.0, XML Encryption 1.1, and Post-Quantum ML-DSA/ML-KEM profiles
- [CoreXml.Cryptography.Legacy](../src/CoreXml.Cryptography.Legacy/README.md) — explicit opt-in legacy XML cryptography compatibility tier
- [CoreXml.Cryptography.XAdES](../src/CoreXml.Cryptography.XAdES/README.md) — ETSI EN 319 132-1 XAdES baseline signatures and verification
- [CoreXml.CoreWCF.Security](../src/CoreXml.CoreWCF.Security/README.md) — pre-dispatch SOAP middleware for IHE XUA SAML 2.0, WS-Security 1.1.1, WS-Trust 1.3/1.4, and SwA/MTOM
- [CoreXml.Saml2](../src/CoreXml.Saml2/README.md) — standalone AOT-compatible OASIS SAML 2.0 WebSSO, metadata, bindings, and `EncryptedAssertion`

### Query, Validation & Document Foundations
- [CoreXml.XPath](../src/CoreXml.XPath/README.md) — bounded W3C XPath 1.0 compiler and evaluator
- [CoreXml.XPath2](../src/CoreXml.XPath2/README.md) — bounded W3C XPath 2.0 (opt-in 3.1 subset) evaluator and Schematron `xpath2`/`xpath3` binding
- [CoreXml.Schema](../src/CoreXml.Schema/README.md) — bounded W3C XSD 1.0 schema compiler and streaming validator (XSD 1.0 only; no XSD 1.1 support)
- [CoreXml.Schematron](../src/CoreXml.Schematron/README.md) — ISO Schematron compiler and validator
- [CoreXml.RelaxNg](../src/CoreXml.RelaxNg/README.md) — RELAX NG (XML & Compact) validator and NVDL dispatcher
- [CoreXml.DtdInfoset](../src/CoreXml.DtdInfoset/README.md) — opt-in catalog-jailed DTD Infoset adapter
- [CoreXml.Catalogs](../src/CoreXml.Catalogs/README.md) — offline directory-jailed OASIS XML Catalogs 1.1 resolver
- [CoreXml.Linking](../src/CoreXml.Linking/README.md) — bounded SSRF-safe W3C XLink 1.0/1.1 and XPointer resolver
- [CoreXml.Trivia](../src/CoreXml.Trivia/README.md) — lossless trivia-preserving XML syntax tree and minimal-diff span patcher
- [CoreXml.Svg.Sanitizer](../src/CoreXml.Svg.Sanitizer/README.md) — fail-closed allowlist SVG 1.1/2 sanitizer

### Containers, Compression & JSON/FHIR Interop
- [CoreXml.Packaging.Zip](../src/CoreXml.Packaging.Zip/README.md) — bounded ZIP and OPC/OOXML/OCF/KMZ container reader and streaming writer
- [CoreXml.Packaging.Asic](../src/CoreXml.Packaging.Asic/README.md) — ETSI EN 319 162-1 ASiC-S and ASiC-E signed container writer and verifier
- [CoreXml.Compression](../src/CoreXml.Compression/README.md) — Zstandard pipe adapters, HTTP dictionaries, and reusable precompressed directory frames (`net11.0`)
- [CoreXml.Json](../src/CoreXml.Json/README.md) — bounded streaming XML↔JSON converter (convention, schema, and FHIR R4)
- [CoreXml.Json.AspNetCore](../src/CoreXml.Json.AspNetCore/README.md) — ASP.NET Core FHIR R4 XML↔JSON directory bridge

### Finance, Government, Legal & Tax
- [CoreXml.Iso20022](../src/CoreXml.Iso20022/README.md) — ISO 20022 envelope, signing, and catalog-backed schema helpers
- [CoreXml.Xbrl](../src/CoreXml.Xbrl/README.md) — XBRL 2.1, Taxonomy Package, DTS, Dimensions, Inline XBRL, OIM 1.0, and Formula/Table Linkbase
- [CoreXml.Fpml](../src/CoreXml.Fpml/README.md) — FpML derivatives XML messaging validation and streaming helpers
- [CoreXml.EInvoicing](../src/CoreXml.EInvoicing/README.md) — EN 16931 / UBL / CII e-invoicing helpers
- [CoreXml.TaxFiling](../src/CoreXml.TaxFiling/README.md) — CRS v3.0, FATCA v2.0.1, CbC v2.0, SAF-T 2.0, and IRS MeF validators
- [CoreXml.LegalDocML](../src/CoreXml.LegalDocML/README.md) — Akoma Ntoso / LegalDocML parsing, patching, and validation
- [CoreXml.Niem](../src/CoreXml.Niem/README.md) — offline NIEM 5.2/6.0 IEPD reader and CTAS validator
- [CoreXml.CodeLists](../src/CoreXml.CodeLists/README.md) — OASIS genericode / CVA code list validation

### Publishing, Technical Documentation & Manufacturing
- [CoreXml.Epub](../src/CoreXml.Epub/README.md) — EPUB 3.3 package validation, accessibility checks, and font de-obfuscation
- [CoreXml.Publishing](../src/CoreXml.Publishing/README.md) — DITA 1.3/2.0, DocBook 5.1/5.2, ONIX 3.0/3.1, JATS 1.4, BITS 2.2, Crossref 5.5.0, and DataCite 4.6
- [CoreXml.S1000D](../src/CoreXml.S1000D/README.md) — air-gapped S1000D (4.1–6.0) DMC/PMC/ICN, BREX, applicability, and CSDB package reader
- [CoreXml.Manufacturing](../src/CoreXml.Manufacturing/README.md) — manufacturing and industrial XML exchange helpers

### Geospatial, Media & Developer Tooling
- [CoreXml.Geospatial.Gpx](../src/CoreXml.Geospatial.Gpx/README.md) — streaming GPX 1.1 reader/writer
- [CoreXml.Geospatial.Kml](../src/CoreXml.Geospatial.Kml/README.md) — bounded KML/KMZ reader/writer
- [CoreXml.Geospatial.Gml](../src/CoreXml.Geospatial.Gml/README.md) — bounded GML geometry and CRS-aware parsing
- [CoreXml.Geospatial.Metadata](../src/CoreXml.Geospatial.Metadata/README.md) — ISO 19115/19139 geospatial metadata helpers
- [CoreXml.Media.TimedText](../src/CoreXml.Media.TimedText/README.md) — TTML parser, rational SMPTE timecode math, and IMSC / EBU-TT-D validators
- [CoreXml.Media.Dash](../src/CoreXml.Media.Dash/README.md) — MPEG-DASH MPD parser and validation
- [CoreXml.Media.Imf](../src/CoreXml.Media.Imf/README.md) — SMPTE IMF CPL/ASSETMAP/PKL reader and digest verifier
- [CoreXml.Media.Broadcast](../src/CoreXml.Media.Broadcast/README.md) — broadcast exchange XML metadata helpers
- [CoreXml.BuildTools](../src/CoreXml.BuildTools/README.md) — MSBuild/NuGet/project XML inspection and span patching
- [CoreXml.Localization](../src/CoreXml.Localization/README.md) — XLIFF / localization XML parsing and span patching

---

## Project Links

[Security Policy](../SECURITY.md) · [Contributing](../CONTRIBUTING.md) · [Changelog](../CHANGELOG.md) · [Third-Party Notices](../THIRD-PARTY-NOTICES.md)
