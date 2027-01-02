# CoreXml Package Catalog

52 `src/*` projects produce **51 packable NuGet packages** (`CoreXml.Analyzers.csproj` is `IsPackable=false`, while `CoreXml.CodeFixes.csproj` packs under `PackageId=CoreXml.Analyzers`). **50** packages apply on `net10.0`, and all **51** (including `net11.0`-only `CoreXml.Compression`) apply on `net11.0`. The core `CoreXml` package auto-bundles `CoreXml.Analyzers`. All shipped assemblies are strong-name signed (`PublicKeyToken=cb1b1974a756f606`) with `<AllowUnsafeBlocks>false</AllowUnsafeBlocks>`.

## Package Tiers

Every packable package carries its tier in both its NuGet `<Description>` prefix, its `<PackageTags>` (`core-tier` / `companion-preview` / `domain-companion`), and its package `README.md`:

| Tier | Count | Tag / Prefix | Support Expectations (Pre-1.0) |
| --- | :---: | --- | --- |
| **Core Tier** | 10 | `[Core Tier]` / `core-tier` | Primary general-purpose packages prioritized for API stability, performance, cross-stack parity, and migration tooling. Start here for most applications. |
| **Preview Platform & Protocol Companions** | 19 | `[Preview Companion]` / `companion-preview` | Opt-in platform, query, packaging, compression, and security/protocol libraries built on Core Tier primitives. APIs may evolve more rapidly before `1.0`. |
| **Preview Domain Vertical Companions** | 22 | `[Domain Companion]` / `domain-companion` | Bounded industry-format packages (finance, gov/tax, publishing, aerospace, geospatial, media, tooling) tested against synthetic in-repo fixtures. External conformance suites are separate and unbundled. |

---

## Which Package Should I Install?

| Scenario | Install | Tier |
| --- | --- | --- |
| XML serialization, UTF-8 tokens (`Utf8XmlReader`/`Utf8XmlWriter`), `Dom.XmlDocument`, `Nodes`, `DataContract`, MTOM/XOP | `CoreXml` (auto-bundles `CoreXml.Analyzers`) | Core Tier |
| NativeAOT / trimming / fastest compile-time `XmlSerializerContext` | `CoreXml` + `CoreXml.SourceGeneration` | Core Tier |
| Audit a legacy `System.Xml` codebase *before* adding runtime dependencies | `CoreXml.Analyzers` (`PrivateAssets="all"`) | Core Tier |
| ASP.NET Core MVC streaming `PipeReader`/`PipeWriter` formatters | `CoreXml.AspNetCore` | Core Tier |
| `HttpClient` / `XmlContent` streaming XML extensions | `CoreXml.Http` | Core Tier |
| CoreWCF SOAP 1.1/1.2 (`[UseCoreXml]`, MTOM/XOP, faults) | `CoreXml.CoreWCF` | Core Tier |
| Streaming Exc-C14N / C14N 1.0 & 1.1, XMLDSig 1.1, XML Encryption 1.1 | `CoreXml.Cryptography` | Core Tier |
| Streaming XML↔JSON & FHIR R4 directory transcoding | `CoreXml.Json` | Core Tier |
| Streaming W3C XSD 1.0 schema validation | `CoreXml.Schema` | Core Tier |
| W3C XPath 2.0 (opt-in 3.1 subset) queries | `CoreXml.XPath2` | Core Tier |
| SAML 2.0 WebSSO, CoreWCF WS-Security / IHE XUA, AS4, XAdES, ASiC, ZIP/OPC, Zstandard (`net11.0`), XPath 1.0, Schematron, RELAX NG | See **Preview Platform & Protocol Companions** below | Preview Companion |
| ISO 20022, XBRL, FpML, e-invoicing, tax filing, LegalDocML, NIEM, EPUB, S1000D, GPX/KML/GML, TTML/DASH/IMF, MSBuild/XLIFF | See **Preview Domain Vertical Companions** below | Domain Companion |

---

## Core Tier (10 packages)

| Package | Targets | Purpose |
| --- | --- | --- |
| [CoreXml](../src/CoreXml/README.md) | `net10.0`, `net11.0` | Core reflection & async XML serializer, `Utf8XmlReader`/`Utf8XmlWriter`, `XmlDocument` DOM, `XmlElementNode`, `DataContract`, MTOM/XOP, XML 1.0/1.1 & XInclude (auto-bundles `CoreXml.Analyzers`) |
| [CoreXml.SourceGeneration](../src/CoreXml.SourceGeneration/README.md) | `net10.0` analyzer | Roslyn compile-time serializer & AOT-ready metadata generator (`CXMLG001`–`CXMLG012`) |
| [CoreXml.Analyzers](../src/CoreXml.CodeFixes/README.md) | `netstandard2.0` analyzer | 147 Roslyn diagnostics (`CXML1001`–`CXML8203`, `CXML9001`–`CXML9009`) & 87 code fixes (`82` `CXML*`, `5` `CXMLG*`) for correctness, security, AOT fast paths & `System.Xml` migration (auto-bundled + standalone) |
| [CoreXml.Http](../src/CoreXml.Http/README.md) | `net10.0`, `net11.0` | `XmlContent`, `HttpClient`, and `HttpContent` streaming XML extensions |
| [CoreXml.AspNetCore](../src/CoreXml.AspNetCore/README.md) | `net10.0`, `net11.0` | `PipeReader`/`PipeWriter` ASP.NET Core MVC input and output formatters |
| [CoreXml.CoreWCF](../src/CoreXml.CoreWCF/README.md) | `net10.0`, `net11.0` | Opt-in CoreWCF SOAP 1.1/1.2 formatter (`XmlSerializer` & `DataContract`), streaming MTOM/XOP, WS-Addressing 1.0, and typed SOAP faults |
| [CoreXml.Cryptography](../src/CoreXml.Cryptography/README.md) | `net10.0`, `net11.0` | Streaming Exc-C14N / C14N 1.0 / C14N 1.1, XPath Filter 2.0, XMLDSig 1.1, XML Encryption 1.1, and Post-Quantum ML-DSA/ML-KEM profiles |
| [CoreXml.Json](../src/CoreXml.Json/README.md) | `net10.0`, `net11.0` | Bounded streaming XML↔JSON transcoder (convention, schema, and FHIR R4 directory profiles) |
| [CoreXml.Schema](../src/CoreXml.Schema/README.md) | `net10.0`, `net11.0` | Bounded W3C XSD 1.0 schema compiler and streaming document validator (XSD 1.0 only; no XSD 1.1 support) |
| [CoreXml.XPath2](../src/CoreXml.XPath2/README.md) | `net10.0`, `net11.0` | Bounded W3C XPath 2.0 (opt-in XPath 3.1 subset) evaluator and ISO Schematron `xpath2`/`xpath3` binding |

## Preview Platform & Protocol Companions (19 packages)

| Package | Targets | Purpose |
| --- | --- | --- |
| [CoreXml.XPath](../src/CoreXml.XPath/README.md) | `net10.0`, `net11.0` | Bounded W3C XPath 1.0 compiler & evaluator over `XmlDocument` and `XmlElementNode` |
| [CoreXml.Schematron](../src/CoreXml.Schematron/README.md) | `net10.0`, `net11.0` | ISO Schematron rule compiler and validator |
| [CoreXml.RelaxNg](../src/CoreXml.RelaxNg/README.md) | `net10.0`, `net11.0` | Streaming ISO/IEC 19757-2 RELAX NG (XML & Compact syntax) validator and Part 4 NVDL dispatcher |
| [CoreXml.DtdInfoset](../src/CoreXml.DtdInfoset/README.md) | `net10.0`, `net11.0` | Opt-in catalog-jailed DTD Infoset adapter (DITA defaults, NDATA/NOTATION, allowlisted MathML/JATS entities) |
| [CoreXml.Catalogs](../src/CoreXml.Catalogs/README.md) | `net10.0`, `net11.0` | Offline directory-jailed OASIS XML Catalogs 1.1 resolver |
| [CoreXml.Linking](../src/CoreXml.Linking/README.md) | `net10.0`, `net11.0` | Bounded, SSRF-safe W3C XLink 1.0/1.1 and XPointer fragment-ID graph resolver |
| [CoreXml.Trivia](../src/CoreXml.Trivia/README.md) | `net10.0`, `net11.0` | Lossless, trivia-preserving UTF-8 XML syntax tree and minimal-diff span patcher |
| [CoreXml.Svg.Sanitizer](../src/CoreXml.Svg.Sanitizer/README.md) | `net10.0`, `net11.0` | Streaming, fail-closed allowlist SVG 1.1/2 sanitizer with XSS, SSRF, DTD, and `<use>` DAG guards |
| [CoreXml.Packaging.Zip](../src/CoreXml.Packaging.Zip/README.md) | `net10.0`, `net11.0` | Bounded ZIP and ECMA-376 OPC/OOXML/OCF/KMZ container reader and streaming writer |
| [CoreXml.Packaging.Asic](../src/CoreXml.Packaging.Asic/README.md) | `net10.0`, `net11.0` | ETSI EN 319 162-1 ASiC-S and ASiC-E signed container writer and verifier |
| [CoreXml.Compression](../src/CoreXml.Compression/README.md) | `net11.0` | Zstandard `PipeReader`/`PipeWriter` framing, HTTP dictionary negotiation, and reusable precompressed directory frames |
| [CoreXml.Json.AspNetCore](../src/CoreXml.Json.AspNetCore/README.md) | `net10.0`, `net11.0` | Streaming ASP.NET Core HTTP bridge for FHIR R4 XML↔JSON directory messages |
| [CoreXml.Cryptography.Legacy](../src/CoreXml.Cryptography.Legacy/README.md) | `net10.0`, `net11.0` | Explicit opt-in legacy XML cryptography compatibility tier (kept isolated from strict defaults) |
| [CoreXml.Cryptography.XAdES](../src/CoreXml.Cryptography.XAdES/README.md) | `net10.0`, `net11.0` | ETSI EN 319 132-1 XAdES baseline signatures and verification over `CoreXml.Cryptography` |
| [CoreXml.CoreWCF.Security](../src/CoreXml.CoreWCF.Security/README.md) | `net10.0`, `net11.0` | Pre-dispatch SOAP middleware for IHE XUA SAML 2.0 (Bearer/HoK/Sender-Vouches), WS-Security 1.1.1, WS-Trust 1.3/1.4, and SwA/MTOM attachments |
| [CoreXml.Saml2](../src/CoreXml.Saml2/README.md) | `net10.0`, `net11.0` | Standalone AOT-compatible OASIS SAML 2.0 WebSSO, metadata, bindings, and `EncryptedAssertion` support |
| [CoreXml.As4](../src/CoreXml.As4/README.md) | `net10.0`, `net11.0` | Bounded OASIS ebMS 3.0 / eDelivery AS4 (1.15 & 2.0) messaging, GZip framing, and NRR receipt builder/validator |
| [CoreXml.Wsdl](../src/CoreXml.Wsdl/README.md) | `net10.0`, `net11.0` | Offline catalog-restricted WSDL 1.1/2.0 parser and AOT-friendly `XmlSerializerContext` DTO/client stub generator |
| [CoreXml.ReliableMessaging](../src/CoreXml.ReliableMessaging/README.md) | `net10.0`, `net11.0` | WS-ReliableMessaging 1.1/1.2 streaming UTF-8 header codec and bounded sequence lifecycle state machine |

## Preview Domain Vertical Companions (22 packages)

### Finance, Government, Legal & Tax

| Package | Targets | Purpose |
| --- | --- | --- |
| [CoreXml.Iso20022](../src/CoreXml.Iso20022/README.md) | `net10.0`, `net11.0` | ISO 20022 Business Application Header, envelope, signing, and catalog-backed schema helpers |
| [CoreXml.Xbrl](../src/CoreXml.Xbrl/README.md) | `net10.0`, `net11.0` | XBRL 2.1, Taxonomy Package 1.0, DTS, Dimensions 1.0, Inline XBRL 1.1, OIM 1.0, and Formula/Table Linkbase helpers |
| [CoreXml.Fpml](../src/CoreXml.Fpml/README.md) | `net10.0`, `net11.0` | FpML derivatives XML messaging validation and streaming helpers |
| [CoreXml.EInvoicing](../src/CoreXml.EInvoicing/README.md) | `net10.0`, `net11.0` | EN 16931 / UBL / CII e-invoicing profile validation and streaming helpers |
| [CoreXml.TaxFiling](../src/CoreXml.TaxFiling/README.md) | `net10.0`, `net11.0` | Streaming validators for CRS v3.0, FATCA v2.0.1, CbC v2.0, SAF-T 2.0, and IRS MeF envelopes/packages |
| [CoreXml.LegalDocML](../src/CoreXml.LegalDocML/README.md) | `net10.0`, `net11.0` | Akoma Ntoso / LegalDocML parsing, patching, and validation helpers |
| [CoreXml.Niem](../src/CoreXml.Niem/README.md) | `net10.0`, `net11.0` | Offline NIEM 5.2/6.0 IEPD ZIP/directory reader and CTAS validator |
| [CoreXml.CodeLists](../src/CoreXml.CodeLists/README.md) | `net10.0`, `net11.0` | OASIS genericode / Context Value Association (CVA) code list validation helpers |

### Publishing, Technical Documentation & Manufacturing

| Package | Targets | Purpose |
| --- | --- | --- |
| [CoreXml.Epub](../src/CoreXml.Epub/README.md) | `net10.0`, `net11.0` | EPUB 3.3 package validation, accessibility checks, and font de-obfuscation |
| [CoreXml.Publishing](../src/CoreXml.Publishing/README.md) | `net10.0`, `net11.0` | DITA 1.3/2.0, DocBook 5.1/5.2, ONIX 3.0/3.1, and JATS 1.4 / BITS 2.2 / Crossref 5.5.0 / DataCite 4.6 helpers |
| [CoreXml.S1000D](../src/CoreXml.S1000D/README.md) | `net10.0`, `net11.0` | Air-gapped S1000D (4.1–6.0) DMC/PMC/ICN parsing, BREX validation, applicability, and CSDB package reader |
| [CoreXml.Manufacturing](../src/CoreXml.Manufacturing/README.md) | `net10.0`, `net11.0` | Manufacturing and industrial XML exchange validation and streaming helpers |

### Geospatial, Media & Developer Tooling

| Package | Targets | Purpose |
| --- | --- | --- |
| [CoreXml.Geospatial.Gpx](../src/CoreXml.Geospatial.Gpx/README.md) | `net10.0`, `net11.0` | Streaming GPX 1.1 reader/writer |
| [CoreXml.Geospatial.Kml](../src/CoreXml.Geospatial.Kml/README.md) | `net10.0`, `net11.0` | Bounded KML/KMZ reader/writer |
| [CoreXml.Geospatial.Gml](../src/CoreXml.Geospatial.Gml/README.md) | `net10.0`, `net11.0` | Bounded GML geometry and CRS-aware parsing helpers |
| [CoreXml.Geospatial.Metadata](../src/CoreXml.Geospatial.Metadata/README.md) | `net10.0`, `net11.0` | ISO 19115/19139 geospatial metadata helpers |
| [CoreXml.Media.TimedText](../src/CoreXml.Media.TimedText/README.md) | `net10.0`, `net11.0` | UTF-8 TTML parser, rational SMPTE timecode math, and IMSC 1.1/1.2 / EBU-TT-D validators |
| [CoreXml.Media.Dash](../src/CoreXml.Media.Dash/README.md) | `net10.0`, `net11.0` | MPEG-DASH MPD streaming parser and validation helpers |
| [CoreXml.Media.Imf](../src/CoreXml.Media.Imf/README.md) | `net10.0`, `net11.0` | SMPTE IMF CPL/ASSETMAP/PKL reader and asset digest verifier |
| [CoreXml.Media.Broadcast](../src/CoreXml.Media.Broadcast/README.md) | `net10.0`, `net11.0` | Broadcast exchange XML metadata helpers |
| [CoreXml.BuildTools](../src/CoreXml.BuildTools/README.md) | `net10.0`, `net11.0` | MSBuild/NuGet/project XML inspection and span-patching helpers |
| [CoreXml.Localization](../src/CoreXml.Localization/README.md) | `net10.0`, `net11.0` | XLIFF / localization XML parsing and span-patching helpers |
