# System.Text.Xml Documentation Hub

Welcome to the documentation index for `System.Text.Xml` (`0.1.0-preview.1`, SDK `11.0.101`, 52 `src/*` projects / **51** packable NuGet packages targeting `net10.0` and `net11.0` — 50 on `net10.0`, all 51 on `net11.0`).

---

## Core Guides

- [Getting Started](GETTING-STARTED.md) — referencing the packages, defining contracts, options, and source generation.
- [Package Catalog](PACKAGES.md) — all 51 packable NuGet packages grouped by domain with targets and links.
- [Feature Guide](FEATURE-GUIDE.md) — reading/writing, `XmlElementNode` editable trees, wildcards, collections, dictionaries, scalars, choices, `DataContract`, `IXmlSerializable`, async streaming, and XML editions.
- [Feature Map](FEATURES.md) — capability matrix comparing `System.Text.Json` / `System.Xml` areas to `System.Text.Xml` support and tracking issues.
- [UTF-8 Token APIs](UTF8-TOKENS.md) — low-level `Utf8XmlReader`, `Utf8XmlWriter`, `Utf8XmlStreamWriter`, and `XmlWriterOptions`.
- [XML Cryptography & SOAP Security](CRYPTOGRAPHY.md) — streaming Exc-C14N / C14N 1.0 / C14N 1.1, XPath Filter 2.0, XMLDSig 1.1, XML Encryption 1.1, IHE XUA SAML 2.0, WS-Security 1.1.1, WS-Trust 1.3/1.4, SwA/MTOM attachments, and PQ / XAdES architecture decisions.
- [Roslyn Analyzers, Code Fixes & Migration](analyzers/README.md) — 112 diagnostics (`STX1001`–`STX7016`, `STX9001`–`STX9006`), 11 generator diagnostics (`STXG001`–`STXG011`), 73 automated code fixes, `.editorconfig` migration presets, and per-rule documentation.
- [Backlog & Next-Steps Assessment](BACKLOG-AND-NEXT-STEPS.md) — open backlog workstreams, CI/release workflow gaps, pre-`1.0` API freeze & `CS1591` readiness, hardware SIMD status, and deferred standards roadmap.

---

## Package Documentation

### Core & Tooling
- [System.Text.Xml](../src/System.Text.Xml/README.md) — [Getting Started](GETTING-STARTED.md) · [Feature Guide](FEATURE-GUIDE.md) · [UTF-8 Tokens](UTF8-TOKENS.md)
- [System.Text.Xml.SourceGeneration](../src/System.Text.Xml.SourceGeneration/README.md) — [Source Generation Setup](GETTING-STARTED.md#5-source-generation-optional)
- [System.Text.Xml.Analyzers](../src/System.Text.Xml.CodeFixes/README.md) — [Analyzer Index & Migration Presets](analyzers/README.md)

### Web, HTTP, SOAP & Messaging
- [System.Net.Http.Xml](../src/System.Net.Http.Xml/README.md) — `XmlContent`, `HttpClient`, and `HttpContent` extensions
- [System.Text.Xml.AspNetCore](../src/System.Text.Xml.AspNetCore/README.md) — ASP.NET Core MVC streaming formatters
- [System.Text.Xml.CoreWCF](../src/System.Text.Xml.CoreWCF/README.md) — CoreWCF SOAP 1.1/1.2, `DataContract`, streaming MTOM/XOP, WS-Addressing 1.0, and typed SOAP faults
- [System.Text.Xml.Wsdl](../src/System.Text.Xml.Wsdl/README.md) — offline WSDL 1.1/2.0 parser and AOT DTO/client stub generator
- [System.Text.Xml.ReliableMessaging](../src/System.Text.Xml.ReliableMessaging/README.md) — WS-ReliableMessaging 1.1/1.2 header codec and sequence state machine
- [System.Text.Xml.As4](../src/System.Text.Xml.As4/README.md) — OASIS ebMS 3.0 / eDelivery AS4 (1.15 & 2.0) messaging and NRR receipts

### Security, Cryptography & Trust
- [System.Text.Xml.Cryptography](../src/System.Text.Xml.Cryptography/README.md) — canonicalization, XMLDSig 1.1, XPath Filter 2.0, XML Encryption 1.1, and Post-Quantum ML-DSA/ML-KEM profiles
- [System.Text.Xml.Cryptography.Legacy](../src/System.Text.Xml.Cryptography.Legacy/README.md) — explicit opt-in legacy XML cryptography compatibility tier
- [System.Text.Xml.Cryptography.XAdES](../src/System.Text.Xml.Cryptography.XAdES/README.md) — ETSI EN 319 132-1 XAdES baseline signatures and verification
- [System.Text.Xml.CoreWCF.Security](../src/System.Text.Xml.CoreWCF.Security/README.md) — pre-dispatch SOAP middleware for IHE XUA SAML 2.0, WS-Security 1.1.1, WS-Trust 1.3/1.4, and SwA/MTOM
- [System.Text.Xml.Saml2](../src/System.Text.Xml.Saml2/README.md) — standalone AOT-compatible OASIS SAML 2.0 WebSSO, metadata, bindings, and `EncryptedAssertion`

### Query, Validation & Document Foundations
- [System.Text.Xml.XPath](../src/System.Text.Xml.XPath/README.md) — bounded W3C XPath 1.0 compiler and evaluator
- [System.Text.Xml.XPath2](../src/System.Text.Xml.XPath2/README.md) — bounded W3C XPath 2.0 (opt-in 3.1 subset) evaluator and Schematron `xpath2`/`xpath3` binding
- [System.Text.Xml.Schema](../src/System.Text.Xml.Schema/README.md) — bounded W3C XSD 1.0 schema compiler and streaming validator (XSD 1.0 only; no XSD 1.1 support)
- [System.Text.Xml.Schematron](../src/System.Text.Xml.Schematron/README.md) — ISO Schematron compiler and validator
- [System.Text.Xml.RelaxNg](../src/System.Text.Xml.RelaxNg/README.md) — RELAX NG (XML & Compact) validator and NVDL dispatcher
- [System.Text.Xml.DtdInfoset](../src/System.Text.Xml.DtdInfoset/README.md) — opt-in catalog-jailed DTD Infoset adapter
- [System.Text.Xml.Catalogs](../src/System.Text.Xml.Catalogs/README.md) — offline directory-jailed OASIS XML Catalogs 1.1 resolver
- [System.Text.Xml.Linking](../src/System.Text.Xml.Linking/README.md) — bounded SSRF-safe W3C XLink 1.0/1.1 and XPointer resolver
- [System.Text.Xml.Trivia](../src/System.Text.Xml.Trivia/README.md) — lossless trivia-preserving XML syntax tree and minimal-diff span patcher
- [System.Text.Xml.Svg.Sanitizer](../src/System.Text.Xml.Svg.Sanitizer/README.md) — fail-closed allowlist SVG 1.1/2 sanitizer

### Containers, Compression & JSON/FHIR Interop
- [System.Text.Xml.Packaging.Zip](../src/System.Text.Xml.Packaging.Zip/README.md) — bounded ZIP and OPC/OOXML/OCF/KMZ container reader and streaming writer
- [System.Text.Xml.Packaging.Asic](../src/System.Text.Xml.Packaging.Asic/README.md) — ETSI EN 319 162-1 ASiC-S and ASiC-E signed container writer and verifier
- [System.Text.Xml.Compression](../src/System.Text.Xml.Compression/README.md) — Zstandard pipe adapters, HTTP dictionaries, and reusable precompressed directory frames (`net11.0`)
- [System.Text.Xml.Json](../src/System.Text.Xml.Json/README.md) — bounded streaming XML↔JSON converter (convention, schema, and FHIR R4)
- [System.Text.Xml.Json.AspNetCore](../src/System.Text.Xml.Json.AspNetCore/README.md) — ASP.NET Core FHIR R4 XML↔JSON directory bridge

### Finance, Government, Legal & Tax
- [System.Text.Xml.Iso20022](../src/System.Text.Xml.Iso20022/README.md) — ISO 20022 envelope, signing, and catalog-backed schema helpers
- [System.Text.Xml.Xbrl](../src/System.Text.Xml.Xbrl/README.md) — XBRL 2.1, Taxonomy Package, DTS, Dimensions, Inline XBRL, OIM 1.0, and Formula/Table Linkbase
- [System.Text.Xml.Fpml](../src/System.Text.Xml.Fpml/README.md) — FpML derivatives XML messaging validation and streaming helpers
- [System.Text.Xml.EInvoicing](../src/System.Text.Xml.EInvoicing/README.md) — EN 16931 / UBL / CII e-invoicing helpers
- [System.Text.Xml.TaxFiling](../src/System.Text.Xml.TaxFiling/README.md) — CRS v3.0, FATCA v2.0.1, CbC v2.0, SAF-T 2.0, and IRS MeF validators
- [System.Text.Xml.LegalDocML](../src/System.Text.Xml.LegalDocML/README.md) — Akoma Ntoso / LegalDocML parsing, patching, and validation
- [System.Text.Xml.Niem](../src/System.Text.Xml.Niem/README.md) — offline NIEM 5.2/6.0 IEPD reader and CTAS validator
- [System.Text.Xml.CodeLists](../src/System.Text.Xml.CodeLists/README.md) — OASIS genericode / CVA code list validation

### Publishing, Technical Documentation & Manufacturing
- [System.Text.Xml.Epub](../src/System.Text.Xml.Epub/README.md) — EPUB 3.3 package validation, accessibility checks, and font de-obfuscation
- [System.Text.Xml.Publishing](../src/System.Text.Xml.Publishing/README.md) — DITA 1.3/2.0, DocBook 5.1/5.2, ONIX 3.0/3.1, JATS 1.4, BITS 2.2, Crossref 5.5.0, and DataCite 4.6
- [System.Text.Xml.S1000D](../src/System.Text.Xml.S1000D/README.md) — air-gapped S1000D (4.1–6.0) DMC/PMC/ICN, BREX, applicability, and CSDB package reader
- [System.Text.Xml.Manufacturing](../src/System.Text.Xml.Manufacturing/README.md) — manufacturing and industrial XML exchange helpers

### Geospatial, Media & Developer Tooling
- [System.Text.Xml.Geospatial.Gpx](../src/System.Text.Xml.Geospatial.Gpx/README.md) — streaming GPX 1.1 reader/writer
- [System.Text.Xml.Geospatial.Kml](../src/System.Text.Xml.Geospatial.Kml/README.md) — bounded KML/KMZ reader/writer
- [System.Text.Xml.Geospatial.Gml](../src/System.Text.Xml.Geospatial.Gml/README.md) — bounded GML geometry and CRS-aware parsing
- [System.Text.Xml.Geospatial.Metadata](../src/System.Text.Xml.Geospatial.Metadata/README.md) — ISO 19115/19139 geospatial metadata helpers
- [System.Text.Xml.Media.TimedText](../src/System.Text.Xml.Media.TimedText/README.md) — TTML parser, rational SMPTE timecode math, and IMSC / EBU-TT-D validators
- [System.Text.Xml.Media.Dash](../src/System.Text.Xml.Media.Dash/README.md) — MPEG-DASH MPD parser and validation
- [System.Text.Xml.Media.Imf](../src/System.Text.Xml.Media.Imf/README.md) — SMPTE IMF CPL/ASSETMAP/PKL reader and digest verifier
- [System.Text.Xml.Media.Broadcast](../src/System.Text.Xml.Media.Broadcast/README.md) — broadcast exchange XML metadata helpers
- [System.Text.Xml.BuildTools](../src/System.Text.Xml.BuildTools/README.md) — MSBuild/NuGet/project XML inspection and span patching
- [System.Text.Xml.Localization](../src/System.Text.Xml.Localization/README.md) — XLIFF / localization XML parsing and span patching

---

## Standards, Conformance, Security & Testing

- [Conformance](CONFORMANCE.md) — XML 1.0 Fourth & Fifth Edition conformance, W3C 20130923 corpus verification, and compatibility boundaries.
- [XML Edition Profiles](XML-EDITION-PROFILES.md) — XML 1.0 Fourth/Fifth Edition and XML 1.1 rules & byte admission.
- [DTD & Validation Controls](DTD-VALIDATION-CONTROLS.md) — internal/external DTD controls and resource quotas.
- [XML 1.1 Content Models](XML11-CONTENT-MODELS.md) & [XSD Profiles](XSD-PROFILES.md) — grammar and schema projection boundaries.
- [Fuzzing & Security Audit Runbook](FUZZING-AND-SECURITY-AUDIT.md) — 7-target SharpFuzz / in-process mutation harness, crash triage, and CI regression workflow.
- [BCL `System.Xml` Parity Triage Ledger](BCL-PARITY-TRIAGE.md) — bugs fixed, excluded legacy APIs, and 10 documented intentional security/spec divergences.
- [Security Policy](../SECURITY.md) — default security posture and vulnerability reporting.

---

## Performance & Engineering

- [Benchmarks Overview](BENCHMARKS.md) — headline PubMed cross-language, E2E HTTP/MVC/CoreWCF, serializer/DOM, cryptography, and SIMD comparisons.
- [Performance & Benchmarks](PERFORMANCE.md) — full BenchmarkDotNet, E2E Kestrel/CoreWCF, SIMD, Runtime Async, cryptography stage/SIMD measurements, and transport reproduction scripts.
- [Engineering Workflow](ENGINEERING.md) — SDK/TFM policy, zero-`#if` multi-targeting, PublicApiAnalyzers, NativeAOT/trim checks, and audit profiles.
- [Backlog & Next Steps](BACKLOG-AND-NEXT-STEPS.md) · [Provenance](PROVENANCE.md) · [Contributing](../CONTRIBUTING.md) · [Changelog](../CHANGELOG.md) · [Third-Party Notices](../THIRD-PARTY-NOTICES.md)
