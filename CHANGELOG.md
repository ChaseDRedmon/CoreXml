# Changelog

All notable changes to `CoreXml` are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/).

## [Unreleased]

## [0.1.0] - 2026-12-22

Initial `0.1.0` release baseline of the `CoreXml` ecosystem (**52 `src/*` projects**, **51 packable NuGet packages**: 50 on `net10.0`, all 51 including `net11.0`-only `CoreXml.Compression` on `net11.0`).

### Changed
- Renamed the pre-1.0 ecosystem (zero shipped APIs) from `System.Text.Xml` / `System.Net.Http.Xml` to **`CoreXml`** / **`CoreXml.Http`** (packages, namespaces, solutions, `CoreXml*` public adapter types, `CXML*`/`CXMLG*`/`CXMLPQC001` diagnostic IDs, `CoreXml.*` analyzer categories, `CoreXml.Serialization.EnableReflectionContractDiscovery` feature switch, `CXML_*` runtime reason codes, and `ChaseDRedmon/CoreXml` repository links).

### Added
- **Core Serialization, UTF-8 Token APIs & Streaming I/O (`CoreXml`, `CoreXml.SourceGeneration`):**
  - Owned UTF-8/UTF-16 XML 1.0 (Fourth & Fifth Edition) and XML 1.1 / Namespaces 1.1 readers, writers, read-only `XmlDocument` DOM, mutable `XmlElementNode`, `xml:id`, `xml:base`, opt-in XInclude 1.0/1.1, opt-in `ExternalDtdResolver` with `XmlExternalDtdLimits`, and `AllowAdditionalEncodings` / `EncodingProvider`.
  - SIMD-accelerated `Utf8XmlReader` (`ref struct`, multi-segment, `FragmentMode`, attribute-dense fast paths, contiguous UTF-8 scalar parsing) and `Utf8XmlWriter` (`IBufferWriter<byte>`, `XmlEncodedText`, `WriteRawUtf8`), plus `XmlPooledBufferWriter`, `XmlPrefixedReadStream`, `XmlMultipartReader`, and `XmlScalar`/`XmlWhitespace`/`XmlEncoding` primitives.
  - Reflection and Roslyn source-generated (`[XmlSerializable]`, `XmlSerializerContext`, `CXMLG001`–`CXMLG011`) serialization with `DataContract` parity, C# 15 unions, polymorphism, `XmlReferenceHandler.Preserve`, `[XmlChoiceIdentifier]`, unwrapped repeated collections, typed mixed content, opt-in `IXmlSerializable`, and incremental `PipeReader`/`PipeWriter`/`IAsyncEnumerable<T>` streaming (including `0x1E` `FramedDocuments` and streaming MTOM/XOP).
- **`.NET 10` & `.NET 11` Multi-Targeting & Runtime Async:**
  - Dual-targets `net10.0` (SDK `10.0.405` / runtime `10.0.16`) and `net11.0` (SDK `11.0.101` / runtime `11.0.1`) with zero `#if NET*` blocks in `src/` (`.net10.cs`/`.net11.cs` suffix routing), centralized `runtime-async=on` on `net11.0`, `IsAotCompatible=true`, `PublicApiAnalyzers` baselines, SourceLink, and deterministic builds.
- **Roslyn Analyzers, Code Fixes & Migration Tooling (`CoreXml.Analyzers`):**
  - **143** `CXML*` Roslyn diagnostics (`CXML1001`–`CXML8203`, `CXML9001`–`CXML9009`), **11** `CXMLG*` generator diagnostics (`CXMLG001`–`CXMLG011`) — **154** rules total — and **86** automated IDE / `dotnet format` code fixes (`81 CXML*` + `5 CXMLG*`) covering all 51 packable packages.
  - Auto-bundled in `CoreXml.nupkg` and available standalone (`netstandard2.0`, zero runtime dependency) with `.editorconfig` migration and post-quantum governance presets.
- **Web, HTTP, SOAP, Compression & JSON Companions:**
  - `CoreXml.Http` (`XmlContent`, `HttpClient`/`HttpContent` streaming XML extensions, plus streaming MTOM/XOP and zero-spill multipart helpers: `MtomXmlContent`, `MtomPackageContent`, `HttpContentMtomExtensions`, `HttpClientMtomExtensions`), `CoreXml.AspNetCore` (`PipeReader`/`PipeWriter` MVC formatters), `CoreXml.CoreWCF` (SOAP 1.1/1.2, `DataContract`, streaming MTOM/XOP, WS-Addressing 1.0, typed SOAP faults), `CoreXml.Compression` (`net11.0` Zstandard pipe framing), `CoreXml.Json`, and `CoreXml.Json.AspNetCore` (FHIR R4 directory bridge).
- **XML Cryptography, Post-Quantum & Trust Packages:**
  - `CoreXml.Cryptography` (streaming Exc-C14N / C14N 1.0 / C14N 1.1, XPath Filter 2.0, XMLDSig 1.1, XML Encryption 1.1 AES-GCM/RSA-OAEP-SHA256/ECDH-ES, detached AEAD, and `[Experimental("CXMLPQC001")]` ML-DSA/ML-KEM profiles), quarantined opt-in `CoreXml.Cryptography.Legacy`, `CoreXml.CoreWCF.Security` (IHE XUA SAML 2.0, WS-Security 1.1.1, WS-Trust 1.3/1.4, SwA/MTOM), `CoreXml.Cryptography.XAdES`, `CoreXml.Packaging.Asic`, `CoreXml.Saml2`, `CoreXml.As4`, and `CoreXml.Iso20022`.
- **Query, Validation, Containers, Security & Industry Verticals:**
  - `XPath`, `XPath2` (with Schematron `xpath2`/`xpath3`), `Schema` (W3C XSD 1.0), `Schematron`, `RelaxNg` (XML/Compact + NVDL), `DtdInfoset`, `Packaging.Zip` (OPC/OCF/KMZ), `Svg.Sanitizer`, `Trivia` (lossless red/green tree & span patcher), `Catalogs`, `Linking` (XLink/XPointer), and 23 industry vertical packages (`Wsdl`, `ReliableMessaging`, `Xbrl`, `Fpml`, `EInvoicing`, `TaxFiling`, `LegalDocML`, `Niem`, `CodeLists`, `Epub`, `Publishing`, `S1000D`, `Manufacturing`, `Geospatial.{Gpx,Kml,Gml,Metadata}`, `Media.{TimedText,Dash,Imf,Broadcast}`, `BuildTools`, `Localization`). See [docs/PACKAGES.md](docs/PACKAGES.md) for the full catalog.
- **Verification, Benchmarks & Supply-Chain Hardening:**
  - W3C 20130923 XML conformance suite, `tests/CoreXml.BclParity.Tests`, SharpFuzz harness (`tools/CoreXml.Fuzzing`) + `tests/CoreXml.FuzzRegressions`, NativeAOT/trimmed `AotGate`, external 51-package consumer verification (`verify_packages.py`), and cross-language PubMed / Attribute-Heavy / TechEmpower / CoreWCF / companion benchmark suites (`CoreXml.Benchmarks.slnx`, [docs/BENCHMARKS.md](docs/BENCHMARKS.md)).
  - SHA-pinned GitHub Actions (including NuGet.org Trusted Publishing via `NuGet/login` and immutable draft-first GitHub Releases with `SHA256SUMS.txt` and build provenance attestations in `release.yml`), Central Package Management (`Directory.Packages.props`), NuGet `packages.lock.json` lockfiles, `NuGetAudit` (`all`/`low`), `dependency-submission.yml` snapshot workflow, Dependabot, cross-platform Windows/macOS CI sanity checks, `.gitattributes`, `CODE_OF_CONDUCT.md`, and shared NuGet `<PackageIcon>`.
