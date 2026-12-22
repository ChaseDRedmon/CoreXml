# System.Text.Xml Package Catalog

52 `src/*` projects produce **51 packable NuGet packages** (`System.Text.Xml.Analyzers.csproj` is `IsPackable=false`, while `System.Text.Xml.CodeFixes.csproj` packs under `PackageId=System.Text.Xml.Analyzers`). **50** packages apply on `net10.0`, and all **51** (including `net11.0`-only `System.Text.Xml.Compression`) apply on `net11.0`. The core `System.Text.Xml` package auto-bundles `System.Text.Xml.Analyzers`.

## Core & Tooling

| Package | Targets | Purpose |
| --- | --- | --- |
| [System.Text.Xml](../src/System.Text.Xml/README.md) | `net10.0`, `net11.0` | Core reflection & async XML serializer, `Utf8XmlReader`/`Utf8XmlWriter`, `XmlDocument` DOM, `XmlElementNode`, `DataContract`, MTOM/XOP, XML 1.0/1.1 & XInclude (auto-bundles `System.Text.Xml.Analyzers`) |
| [System.Text.Xml.SourceGeneration](../src/System.Text.Xml.SourceGeneration/README.md) | `net10.0` analyzer | Roslyn compile-time serializer & AOT-ready metadata generator (`STXG001`–`STXG011`) |
| [System.Text.Xml.Analyzers](../src/System.Text.Xml.CodeFixes/README.md) | `netstandard2.0` analyzer | 143 Roslyn diagnostics (`STX1001`–`STX8203`, `STX9001`–`STX9009`) & 86 code fixes (`81` `STX*`, `5` `STXG*`) for correctness, security, AOT fast paths & `System.Xml` migration (auto-bundled + standalone) |

## Web, HTTP, SOAP & Messaging

| Package | Targets | Purpose |
| --- | --- | --- |
| [System.Net.Http.Xml](../src/System.Net.Http.Xml/README.md) | `net10.0`, `net11.0` | `XmlContent`, `HttpClient`, and `HttpContent` streaming XML extensions |
| [System.Text.Xml.AspNetCore](../src/System.Text.Xml.AspNetCore/README.md) | `net10.0`, `net11.0` | `PipeReader`/`PipeWriter` ASP.NET Core MVC input and output formatters |
| [System.Text.Xml.CoreWCF](../src/System.Text.Xml.CoreWCF/README.md) | `net10.0`, `net11.0` | Opt-in CoreWCF SOAP 1.1/1.2 formatter (`XmlSerializer` & `DataContract`), streaming MTOM/XOP, WS-Addressing 1.0, and typed SOAP faults |
| [System.Text.Xml.Wsdl](../src/System.Text.Xml.Wsdl/README.md) | `net10.0`, `net11.0` | Offline catalog-restricted WSDL 1.1/2.0 parser and AOT-friendly `XmlSerializerContext` DTO/client stub generator |
| [System.Text.Xml.ReliableMessaging](../src/System.Text.Xml.ReliableMessaging/README.md) | `net10.0`, `net11.0` | WS-ReliableMessaging 1.1/1.2 streaming UTF-8 header codec and bounded sequence lifecycle state machine |
| [System.Text.Xml.As4](../src/System.Text.Xml.As4/README.md) | `net10.0`, `net11.0` | Bounded OASIS ebMS 3.0 / eDelivery AS4 (1.15 & 2.0) messaging, GZip framing, and NRR receipt builder/validator |

## Security, Cryptography & Trust

| Package | Targets | Purpose |
| --- | --- | --- |
| [System.Text.Xml.Cryptography](../src/System.Text.Xml.Cryptography/README.md) | `net10.0`, `net11.0` | Streaming Exc-C14N / C14N 1.0 / C14N 1.1, XPath Filter 2.0, XMLDSig 1.1, XML Encryption 1.1, and Post-Quantum ML-DSA/ML-KEM profiles |
| [System.Text.Xml.Cryptography.Legacy](../src/System.Text.Xml.Cryptography.Legacy/README.md) | `net10.0`, `net11.0` | Explicit opt-in legacy XML cryptography compatibility tier (kept isolated from strict defaults) |
| [System.Text.Xml.Cryptography.XAdES](../src/System.Text.Xml.Cryptography.XAdES/README.md) | `net10.0`, `net11.0` | ETSI EN 319 132-1 XAdES baseline signatures and verification over `System.Text.Xml.Cryptography` |
| [System.Text.Xml.CoreWCF.Security](../src/System.Text.Xml.CoreWCF.Security/README.md) | `net10.0`, `net11.0` | Pre-dispatch SOAP middleware for IHE XUA SAML 2.0 (Bearer/HoK/Sender-Vouches), WS-Security 1.1.1, WS-Trust 1.3/1.4, and SwA/MTOM attachments |
| [System.Text.Xml.Saml2](../src/System.Text.Xml.Saml2/README.md) | `net10.0`, `net11.0` | Standalone AOT-compatible OASIS SAML 2.0 WebSSO, metadata, bindings, and `EncryptedAssertion` support |

## Query, Validation & Document Foundations

| Package | Targets | Purpose |
| --- | --- | --- |
| [System.Text.Xml.XPath](../src/System.Text.Xml.XPath/README.md) | `net10.0`, `net11.0` | Bounded W3C XPath 1.0 compiler & evaluator over `XmlDocument` and `XmlElementNode` |
| [System.Text.Xml.XPath2](../src/System.Text.Xml.XPath2/README.md) | `net10.0`, `net11.0` | Bounded W3C XPath 2.0 (opt-in XPath 3.1 subset) evaluator and ISO Schematron `xpath2`/`xpath3` binding |
| [System.Text.Xml.Schema](../src/System.Text.Xml.Schema/README.md) | `net10.0`, `net11.0` | Bounded W3C XSD 1.0 schema compiler and streaming document validator (XSD 1.0 only; no XSD 1.1 support) |
| [System.Text.Xml.Schematron](../src/System.Text.Xml.Schematron/README.md) | `net10.0`, `net11.0` | ISO Schematron rule compiler and validator |
| [System.Text.Xml.RelaxNg](../src/System.Text.Xml.RelaxNg/README.md) | `net10.0`, `net11.0` | Streaming ISO/IEC 19757-2 RELAX NG (XML & Compact syntax) validator and Part 4 NVDL dispatcher |
| [System.Text.Xml.DtdInfoset](../src/System.Text.Xml.DtdInfoset/README.md) | `net10.0`, `net11.0` | Opt-in catalog-jailed DTD Infoset adapter (DITA defaults, NDATA/NOTATION, allowlisted MathML/JATS entities) |
| [System.Text.Xml.Catalogs](../src/System.Text.Xml.Catalogs/README.md) | `net10.0`, `net11.0` | Offline directory-jailed OASIS XML Catalogs 1.1 resolver |
| [System.Text.Xml.Linking](../src/System.Text.Xml.Linking/README.md) | `net10.0`, `net11.0` | Bounded, SSRF-safe W3C XLink 1.0/1.1 and XPointer fragment-ID graph resolver |
| [System.Text.Xml.Trivia](../src/System.Text.Xml.Trivia/README.md) | `net10.0`, `net11.0` | Lossless, trivia-preserving UTF-8 XML syntax tree and minimal-diff span patcher |
| [System.Text.Xml.Svg.Sanitizer](../src/System.Text.Xml.Svg.Sanitizer/README.md) | `net10.0`, `net11.0` | Streaming, fail-closed allowlist SVG 1.1/2 sanitizer with XSS, SSRF, DTD, and `<use>` DAG guards |

## Containers, Compression & JSON/FHIR Interop

| Package | Targets | Purpose |
| --- | --- | --- |
| [System.Text.Xml.Packaging.Zip](../src/System.Text.Xml.Packaging.Zip/README.md) | `net10.0`, `net11.0` | Bounded ZIP and ECMA-376 OPC/OOXML/OCF/KMZ container reader and streaming writer |
| [System.Text.Xml.Packaging.Asic](../src/System.Text.Xml.Packaging.Asic/README.md) | `net10.0`, `net11.0` | ETSI EN 319 162-1 ASiC-S and ASiC-E signed container writer and verifier |
| [System.Text.Xml.Compression](../src/System.Text.Xml.Compression/README.md) | `net11.0` | Zstandard `PipeReader`/`PipeWriter` framing, HTTP dictionary negotiation, and reusable precompressed directory frames |
| [System.Text.Xml.Json](../src/System.Text.Xml.Json/README.md) | `net10.0`, `net11.0` | Bounded streaming XML↔JSON transcoder (convention, schema, and FHIR R4 directory profiles) |
| [System.Text.Xml.Json.AspNetCore](../src/System.Text.Xml.Json.AspNetCore/README.md) | `net10.0`, `net11.0` | Streaming ASP.NET Core HTTP bridge for FHIR R4 XML↔JSON directory messages |

## Finance, Government, Legal & Tax

| Package | Targets | Purpose |
| --- | --- | --- |
| [System.Text.Xml.Iso20022](../src/System.Text.Xml.Iso20022/README.md) | `net10.0`, `net11.0` | ISO 20022 Business Application Header, envelope, signing, and catalog-backed schema helpers |
| [System.Text.Xml.Xbrl](../src/System.Text.Xml.Xbrl/README.md) | `net10.0`, `net11.0` | XBRL 2.1, Taxonomy Package 1.0, DTS, Dimensions 1.0, Inline XBRL 1.1, OIM 1.0, and Formula/Table Linkbase helpers |
| [System.Text.Xml.Fpml](../src/System.Text.Xml.Fpml/README.md) | `net10.0`, `net11.0` | FpML derivatives XML messaging validation and streaming helpers |
| [System.Text.Xml.EInvoicing](../src/System.Text.Xml.EInvoicing/README.md) | `net10.0`, `net11.0` | EN 16931 / UBL / CII e-invoicing profile validation and streaming helpers |
| [System.Text.Xml.TaxFiling](../src/System.Text.Xml.TaxFiling/README.md) | `net10.0`, `net11.0` | Streaming validators for CRS v3.0, FATCA v2.0.1, CbC v2.0, SAF-T 2.0, and IRS MeF envelopes/packages |
| [System.Text.Xml.LegalDocML](../src/System.Text.Xml.LegalDocML/README.md) | `net10.0`, `net11.0` | Akoma Ntoso / LegalDocML parsing, patching, and validation helpers |
| [System.Text.Xml.Niem](../src/System.Text.Xml.Niem/README.md) | `net10.0`, `net11.0` | Offline NIEM 5.2/6.0 IEPD ZIP/directory reader and CTAS validator |
| [System.Text.Xml.CodeLists](../src/System.Text.Xml.CodeLists/README.md) | `net10.0`, `net11.0` | OASIS genericode / Context Value Association (CVA) code list validation helpers |

## Publishing, Technical Documentation & Manufacturing

| Package | Targets | Purpose |
| --- | --- | --- |
| [System.Text.Xml.Epub](../src/System.Text.Xml.Epub/README.md) | `net10.0`, `net11.0` | EPUB 3.3 package validation, accessibility checks, and font de-obfuscation |
| [System.Text.Xml.Publishing](../src/System.Text.Xml.Publishing/README.md) | `net10.0`, `net11.0` | DITA 1.3/2.0, DocBook 5.1/5.2, ONIX 3.0/3.1, and JATS 1.4 / BITS 2.2 / Crossref 5.5.0 / DataCite 4.6 helpers |
| [System.Text.Xml.S1000D](../src/System.Text.Xml.S1000D/README.md) | `net10.0`, `net11.0` | Air-gapped S1000D (4.1–6.0) DMC/PMC/ICN parsing, BREX validation, applicability, and CSDB package reader |
| [System.Text.Xml.Manufacturing](../src/System.Text.Xml.Manufacturing/README.md) | `net10.0`, `net11.0` | Manufacturing and industrial XML exchange validation and streaming helpers |

## Geospatial, Media & Developer Tooling

| Package | Targets | Purpose |
| --- | --- | --- |
| [System.Text.Xml.Geospatial.Gpx](../src/System.Text.Xml.Geospatial.Gpx/README.md) | `net10.0`, `net11.0` | Streaming GPX 1.1 reader/writer |
| [System.Text.Xml.Geospatial.Kml](../src/System.Text.Xml.Geospatial.Kml/README.md) | `net10.0`, `net11.0` | Bounded KML/KMZ reader/writer |
| [System.Text.Xml.Geospatial.Gml](../src/System.Text.Xml.Geospatial.Gml/README.md) | `net10.0`, `net11.0` | Bounded GML geometry and CRS-aware parsing helpers |
| [System.Text.Xml.Geospatial.Metadata](../src/System.Text.Xml.Geospatial.Metadata/README.md) | `net10.0`, `net11.0` | ISO 19115/19139 geospatial metadata helpers |
| [System.Text.Xml.Media.TimedText](../src/System.Text.Xml.Media.TimedText/README.md) | `net10.0`, `net11.0` | UTF-8 TTML parser, rational SMPTE timecode math, and IMSC 1.1/1.2 / EBU-TT-D validators |
| [System.Text.Xml.Media.Dash](../src/System.Text.Xml.Media.Dash/README.md) | `net10.0`, `net11.0` | MPEG-DASH MPD streaming parser and validation helpers |
| [System.Text.Xml.Media.Imf](../src/System.Text.Xml.Media.Imf/README.md) | `net10.0`, `net11.0` | SMPTE IMF CPL/ASSETMAP/PKL reader and asset digest verifier |
| [System.Text.Xml.Media.Broadcast](../src/System.Text.Xml.Media.Broadcast/README.md) | `net10.0`, `net11.0` | Broadcast exchange XML metadata helpers |
| [System.Text.Xml.BuildTools](../src/System.Text.Xml.BuildTools/README.md) | `net10.0`, `net11.0` | MSBuild/NuGet/project XML inspection and span-patching helpers |
| [System.Text.Xml.Localization](../src/System.Text.Xml.Localization/README.md) | `net10.0`, `net11.0` | XLIFF / localization XML parsing and span-patching helpers |
