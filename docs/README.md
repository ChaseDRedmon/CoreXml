# System.Text.Xml Documentation Hub

Welcome to the documentation index for `System.Text.Xml` (`0.1.0-preview.1`, SDK `11.0.101`, 15 `src/*` projects / **14** packable NuGet packages targeting `net10.0` and `net11.0` — 13 on `net10.0`, all 14 on `net11.0`).

---

## Core Guides

- [Getting Started](GETTING-STARTED.md) — referencing the packages, defining contracts, options, and source generation.
- [Feature Guide](FEATURE-GUIDE.md) — reading/writing, `XmlElementNode` editable trees, wildcards, collections, dictionaries, scalars, choices, `DataContract`, `IXmlSerializable`, async streaming, and XML editions.
- [Feature Map](FEATURES.md) — capability matrix comparing `System.Text.Json` / `System.Xml` areas to `System.Text.Xml` support and tracking issues.
- [UTF-8 Token APIs](UTF8-TOKENS.md) — low-level `Utf8XmlReader`, `Utf8XmlWriter`, `Utf8XmlStreamWriter`, and `XmlWriterOptions`.
- [XML Cryptography & SOAP Security](CRYPTOGRAPHY.md) — streaming Exc-C14N / C14N 1.0 / C14N 1.1, XPath Filter 2.0, XMLDSig 1.1, XML Encryption 1.1, IHE XUA SAML 2.0, WS-Security 1.1.1, WS-Trust 1.3/1.4, SwA/MTOM attachments, and PQ / XAdES architecture decisions.
- [Roslyn Analyzers, Code Fixes & Migration](analyzers/README.md) — 106 diagnostics (`STX1001`–`STX7016`), 69 automated code fixes, `.editorconfig` migration presets, and per-rule documentation.
- [Backlog & Next-Steps Assessment](BACKLOG-AND-NEXT-STEPS.md) — open GitHub issues (`#660`, `#537`, `#536`), CI/release workflow gaps, pre-`1.0` API freeze & `CS1591` readiness, hardware SIMD status, and deferred standards roadmap.

---

## Package Documentation

### Core & Serialization
- `System.Text.Xml` — [Getting Started](GETTING-STARTED.md) · [Feature Guide](FEATURE-GUIDE.md) · [UTF-8 Tokens](UTF8-TOKENS.md)
- `System.Text.Xml.SourceGeneration` — [Source Generation Setup](GETTING-STARTED.md#5-source-generation-optional)
- [System.Text.Xml.Analyzers](../src/System.Text.Xml.CodeFixes/README.md) — [Analyzer Index & Migration Presets](analyzers/README.md)

### Web, HTTP & SOAP
- [System.Net.Http.Xml](../src/System.Net.Http.Xml/README.md) — `XmlContent`, `HttpClient`, and `HttpContent` extensions
- [System.Text.Xml.AspNetCore](../src/System.Text.Xml.AspNetCore/README.md) — ASP.NET Core MVC streaming formatters
- [System.Text.Xml.CoreWCF](../src/System.Text.Xml.CoreWCF/README.md) — CoreWCF SOAP 1.1/1.2, `DataContract`, streaming MTOM/XOP, WS-Addressing 1.0, and typed SOAP faults

### Security & Cryptography
- [System.Text.Xml.Cryptography](../src/System.Text.Xml.Cryptography/README.md) — standalone AOT-compatible canonicalization, XMLDSig 1.1, XPath Filter 2.0, and XML Encryption 1.1
- [System.Text.Xml.CoreWCF.Security](../src/System.Text.Xml.CoreWCF.Security/README.md) — pre-dispatch SOAP 1.2 middleware for IHE XUA SAML 2.0 (Bearer/HoK/Sender-Vouches), WS-Security 1.1.1, WS-Trust 1.3/1.4, and SwA/MTOM

### Query & Validation
- [System.Text.Xml.XPath](../src/System.Text.Xml.XPath/README.md) — bounded W3C XPath 1.0 compiler and evaluator
- [System.Text.Xml.Schema](../src/System.Text.Xml.Schema/README.md) — bounded W3C XSD 1.0 schema compiler and streaming validator (XSD 1.0 only; no XSD 1.1 support)
- [System.Text.Xml.Schematron](../src/System.Text.Xml.Schematron/README.md) — ISO Schematron compiler and validator

### Compression & JSON Interop
- [System.Text.Xml.Compression](../src/System.Text.Xml.Compression/README.md) — Zstandard pipe adapters, HTTP dictionaries, and reusable precompressed directory frames (`net11.0`)
- [System.Text.Xml.Json](../src/System.Text.Xml.Json/README.md) — bounded streaming XML↔JSON converter (convention, schema, and FHIR R4)
- [System.Text.Xml.Json.AspNetCore](../src/System.Text.Xml.Json.AspNetCore/README.md) — ASP.NET Core FHIR R4 XML↔JSON directory bridge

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

- [Performance & Benchmarks](PERFORMANCE.md) — full BenchmarkDotNet, E2E Kestrel/CoreWCF, SIMD, Runtime Async, P29 stage/SIMD measurements, and transport reproduction scripts.
- [Post-P22 SIMD Qualification Report](evidence/p22/p22-simd-qualification.md) — full `.NET 10` & `.NET 11` E2E, DOM, Core, and Cryptography evidence.
- [Engineering Workflow](ENGINEERING.md) — SDK/TFM policy, zero-`#if` multi-targeting, PublicApiAnalyzers, NativeAOT/trim checks, and audit profiles.
- [Backlog & Next Steps](BACKLOG-AND-NEXT-STEPS.md) · [Provenance](PROVENANCE.md) · [Contributing](../CONTRIBUTING.md) · [Changelog](../CHANGELOG.md) · [Third-Party Notices](../THIRD-PARTY-NOTICES.md)
