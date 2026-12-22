# System.Text.Xml

`System.Text.Xml` is a high-performance, secure-by-default XML stack for modern .NET (`net10.0` and `net11.0`). It provides reflection and Roslyn source-generated serialization (`XmlSerializerContext`), SIMD-accelerated UTF-8 token APIs (`Utf8XmlReader` / `Utf8XmlWriter`), streaming `PipeReader` / `PipeWriter` I/O, read-only, editable, and lossless trivia DOMs, query and validation engines (XPath 1.0/2.0, XSD 1.0, ISO Schematron, RELAX NG/NVDL, opt-in catalog-jailed DTD Infoset, OASIS Catalogs, XLink/XPointer), XML Cryptography (including Post-Quantum ML-DSA/ML-KEM profiles, XAdES/ASiC, opt-in legacy compat, standalone SAML 2.0, AS4), web/SOAP adapters (HTTP, ASP.NET Core, CoreWCF SOAP 1.1/1.2 + MTOM, WS-Security/IHE XUA, WSDL, WS-RM), Zstandard pipe compression, XML↔JSON / FHIR R4 transcoding, SVG sanitization, ZIP/OPC containers, and industry-vertical packages across finance, government, legal, tax, publishing, aerospace/manufacturing, geospatial, media/broadcast, build tooling, and localization.

**Pre-release** · `0.1.0-preview.1` · [Documentation Hub](docs/README.md) · [Getting Started](docs/GETTING-STARTED.md) · [MIT](LICENSE)

## Highlights

- **Reflection & AOT-ready source generation:** Map elements, attributes, namespaces, `[XmlArray]`/`[XmlArrayItem]`, XSD choices (`[XmlChoiceIdentifier]`), `[XmlEnum]`, `[DefaultValue]`, mixed content, wildcards (`[XmlAnyElement]`/`[XmlAnyAttribute]`), unions (C# 15 & F# DUs), closed-hierarchy & open-generic polymorphism, `XmlReferenceHandler.Preserve`, `DataContract` contracts, and opt-in `IXmlSerializable` ([Feature Guide](docs/FEATURE-GUIDE.md)).
- **Streaming UTF-8 & async pipelines:** Serialize directly to `IBufferWriter<byte>`, `Stream`, or `PipeWriter`; read from `ReadOnlySpan<byte>`, `ReadOnlySequence<byte>`, `Stream`, or `PipeReader`, including `SerializeAsyncEnumerable` / `DeserializeAsyncEnumerable` (`WrappedDocument` and `0x1E` `FramedDocuments`), zero-copy streaming MTOM/XOP (`XmlMultipartReader`), and `XmlPooledBufferWriter` / `XmlPrefixedReadStream`.
- **Low-level UTF-8 tokens & SIMD fast paths:** Zero-allocation `Utf8XmlReader` / `Utf8XmlStartTag` / `Utf8XmlWriter` / `Utf8XmlStreamWriter` with `FragmentMode`, `AddInheritedNamespace*`, `MaxNamespaceDeclarations`, `XmlWhitespace.*SearchValues`, `XmlEncoding.CountUtf16Chars`, and self-contained per-width SIMD kernels with zero `#if NET*` directives or `System.Xml`/`SignedXml` runtime delegations ([UTF-8 Token APIs](docs/UTF8-TOKENS.md)).
- **Secure-by-default standards profiles:** XML 1.0 Fourth & Fifth Editions, XML 1.1 & Namespaces 1.1, `AllowDtd = false` by default, typed `Dom.XmlDocument` quota exceptions (`XmlProcessingException` / `XmlProcessingFailureKind`), bounded depth/character/entity quotas, opt-in bounded `ExternalDtdResolver`, `EncodingProvider` support, and `xml:id` / `xml:base` / opt-in XInclude 1.0 & 1.1 ([Conformance](docs/CONFORMANCE.md), [Security Policy](SECURITY.md)).
- **Document models, query & validation:** Zero-copy read-only `System.Text.Xml.Dom.XmlDocument`, mutable `System.Text.Xml.Nodes.XmlElementNode`, lossless trivia-preserving syntax tree & patcher ([Trivia](src/System.Text.Xml.Trivia/README.md)), plus companion packages for [XPath 1.0](src/System.Text.Xml.XPath/README.md), [XPath 2.0](src/System.Text.Xml.XPath2/README.md), [W3C XSD 1.0](src/System.Text.Xml.Schema/README.md) (XSD 1.0 only; no XSD 1.1 support), [ISO Schematron](src/System.Text.Xml.Schematron/README.md), [RELAX NG / NVDL](src/System.Text.Xml.RelaxNg/README.md), opt-in catalog-jailed [DTD Infoset](src/System.Text.Xml.DtdInfoset/README.md), [OASIS XML Catalogs](src/System.Text.Xml.Catalogs/README.md), [XLink / XPointer](src/System.Text.Xml.Linking/README.md), and [SVG Sanitizer](src/System.Text.Xml.Svg.Sanitizer/README.md).
- **Web, SOAP, security, containers & industry verticals:** Optional packages for [HttpClient](src/System.Net.Http.Xml/README.md), [ASP.NET Core MVC](src/System.Text.Xml.AspNetCore/README.md), [CoreWCF SOAP 1.1/1.2 + MTOM + WS-Addressing](src/System.Text.Xml.CoreWCF/README.md), [WSDL](src/System.Text.Xml.Wsdl/README.md), [WS-ReliableMessaging](src/System.Text.Xml.ReliableMessaging/README.md), [ebMS 3.0 / AS4](src/System.Text.Xml.As4/README.md), [XML Cryptography](docs/CRYPTOGRAPHY.md) (including Post-Quantum ML-DSA/ML-KEM profiles, [XAdES](src/System.Text.Xml.Cryptography.XAdES/README.md), [ASiC](src/System.Text.Xml.Packaging.Asic/README.md), opt-in [Legacy Compat](src/System.Text.Xml.Cryptography.Legacy/README.md), standalone [SAML 2.0](src/System.Text.Xml.Saml2/README.md), and [CoreWCF Security / IHE XUA](src/System.Text.Xml.CoreWCF.Security/README.md)), [ZIP/OPC](src/System.Text.Xml.Packaging.Zip/README.md), [Zstandard pipes](src/System.Text.Xml.Compression/README.md), [XML↔JSON / FHIR R4](src/System.Text.Xml.Json/README.md), and domain packages across finance, gov/legal/tax, publishing, aerospace/manufacturing, geospatial, media/broadcast, build tooling, and localization (see [Packages](#packages)).
- **Roslyn analyzers, code fixes & `System.Xml` migration:** 112 analyzer diagnostics (`STX1001`–`STX7016`, `STX9001`–`STX9006`), 11 source-generator diagnostics (`STXG001`–`STXG011`), and 73 automated IDE / `dotnet format` code fixes (68 for `STX*`, 5 for `STXG*`) covering correctness, security, cryptographic lifecycle governance, AOT/UTF-8 fast paths, and guided migration from `System.Xml.*`, `DataContractSerializer`, `SignedXml`, and stock CoreWCF—bundled automatically in `System.Text.Xml` and available standalone via `System.Text.Xml.Analyzers` ([Analyzer & Migration Guide](docs/analyzers/README.md)).

## Quick Start

### 1. Define a contract and round-trip an order

[Reference the library](docs/GETTING-STARTED.md#1-reference-the-library) and add the following to `Program.cs`.

```csharp
using System.Text.Xml.Serialization;
using Serializer = System.Text.Xml.XmlSerializer;

var order = new Order { Id = 42, Product = "Tea & coffee" };
string xml = Serializer.Serialize(order);
Order? copy = Serializer.Deserialize<Order>(xml);
byte[] utf8 = Serializer.SerializeToUtf8Bytes(order);

[XmlRoot("order", Namespace = "urn:orders")]
public sealed class Order
{
    [XmlAttribute("id")]
    public int Id { get; set; }

    [XmlElement("product", Namespace = "urn:orders")]
    public string Product { get; set; } = string.Empty;
}
```

### 2. Use source generation

Reference `System.Text.Xml.SourceGeneration` as an analyzer and declare a context:

```csharp
using System.Text.Xml.Serialization;

[XmlSerializable(typeof(Order))]
public sealed partial class OrderContext : XmlSerializerContext;
```

Pass the generated context to the serializer:

```csharp
string xml = Serializer.Serialize(order, OrderContext.Default);
Order? copy = Serializer.Deserialize<Order>(xml, OrderContext.Default);
```

### 3. Streaming with `PipeReader` / `PipeWriter`

```csharp
await Serializer.SerializeAsync(pipeWriter, order, OrderContext.Default, cancellationToken);
Order? streamed = await Serializer.DeserializeAsync<Order>(pipeReader, OrderContext.Default, cancellationToken);
```

### 4. ASP.NET Core MVC & CoreWCF SOAP

```csharp
// ASP.NET Core MVC
builder.Services
    .AddControllers()
    .AddSystemTextXmlFormatters(OrderContext.Default); // or AddSystemTextXmlFormatters() for reflection

// CoreWCF SOAP 1.1 / 1.2 (XmlSerializerFormat or DataContractFormat)
[ServiceContract, XmlSerializerFormat]
public interface IOrderService
{
    [OperationContract]
    [UseSystemTextXml(typeof(OrderContext))] // or [UseSystemTextXml] for reflection
    Order Echo(Order order);
}
```

## Performance at a Glance

Measured on `.NET 11.0.1` and `.NET 10.0.16` (Linux x64, AMD Ryzen 9 5900X, AVX2; earlier E2E baseline rows retained with their original `.NET 10.0.8` runtime labels in [docs/PERFORMANCE.md](docs/PERFORMANCE.md)). All figures below link directly to raw benchmark outputs and reproduction steps.

### Cross-Language PubMed XML Benchmark (`198.79 MB`, `.NET 10.0.16` / `.NET 11.0.1`)

Evaluated on an authentic `198.79 MB` NIH PubMed/MEDLINE 2026 baseline file (`pubmed26n0653.xml`, 30,000 articles, 3,662,800 elements, 1,454,880 attributes) with 100% verified count/FNV-1a parity across C#, Rust, C++, and C ([full PubMed & attribute-dense report](benchmarks/System.Text.Xml.PubMedBenchmarks/results/summary.md)):

| Tier / Workload | `System.Text.Xml` (`Utf8XmlReader`) | Comparisons |
| --- | --- | --- |
| **Tier 1: Full streaming scan (1T)** | `net11.0` JIT: **347.19 ms** (`0.533 GiB/s` / `0.573 GB/s`, `0 B` alloc)<br>`net11.0-aot`: **482.46 ms** (`0.384 GiB/s`, `0 B` alloc, `201.6 MiB` RSS) | **1.72×** faster than `System.Xml.XmlReader` (`597.74 ms`, `340.8 MiB` alloc); **1.21×** faster than Rust `quick-xml` (`420.51 ms`); **3.31×** faster than C `libxml2` (`1,150.66 ms`) |
| **Tier 2: Selective queries Q1–Q3 (1T)** | `net10.0` / `net11.0` JIT: **327.95–343.25 ms** (`0 B` alloc, `226.4–228.5 MiB` RSS) | Beats `System.Xml` (`418.48–467.45 ms`), C++ `pugixml` DOM (`503.82–550.93 ms`, `1,111.4 MiB` RSS), and `libxml2` (`1,020.76–1,306.99 ms`); matches/beats `quick-xml` (`335.46–342.26 ms`); ~**3.1× less RAM** than Rust `simdxml` (`696.3 MiB` RSS; `simdxml` leads 1T total wall time at `150.77–171.66 ms` via structural-only indexing without end-tag or UTF-8 validation) |
| **Tier 3: Multi-threaded scan (12C / 24T)** | `net11.0` JIT: **3.676 GiB/s** (12C) · **5.082 GiB/s / 5.457 GB/s** (24T)<br>`net11.0-aot`: **4.046 GiB/s** (24T) | Matches Rust `quick-xml` (`5.078 GiB/s` at 24T) and outpaces `simdxml::parallel` (`1.266 GiB/s` at 24T) |

See also the [Attribute-Dense 10 MB Stress Report](benchmarks/System.Text.Xml.PubMedBenchmarks/results/summary.md#secondary-stress-corpus-10-mb-attribute-dense-xml-attr-heavy-10mbxml-1t-taskset--c-0) and the CCD-isolated HTTP/Kestrel [TechEmpower Serialization Benchmark](benchmarks/System.Text.Xml.TechEmpowerBenchmarks/README.md).

### End-to-End HTTP, ASP.NET Core & CoreWCF Pipelines (38 Workloads)

Source generation outperformed native `System.Xml` on **38/38 workloads** in both throughput and managed allocations across both `.NET 11` and `.NET 10`:

| Workload Group | Mode | Throughput vs. Native | Allocation Reduction vs. Native |
| --- | --- | ---: | ---: |
| **Overall (38 workloads, geomean)** | Source generation | **3.2×–3.3× faster** | **58%–60% fewer bytes** |
| **Overall (38 workloads, geomean)** | Reflection | **1.9×–2.0× faster** | **43%–45% fewer bytes** |
| ASP.NET Core MVC (25 workloads) | Source generation | **4.3× faster** | **68%–70% fewer bytes** |
| CoreWCF SOAP 1.1 (5 workloads) | Source generation | **2.6×–2.9× faster** | **14% fewer bytes** |
| CoreWCF SOAP 1.2 (7 workloads) | Source generation | **1.4×–1.6× faster** | **40% fewer bytes** |
| FHIR HTTP Client | Source generation | **1.6×–1.7× faster** | **52%–55% fewer bytes** |

### Core Serializer, DOM & XML Cryptography

| Area | Speedup vs. Platform | Allocation Reduction vs. Platform |
| --- | ---: | ---: |
| Isolated serializer write (`byte[]` / `Stream` / `string`, source gen) | **8.0×–10.0× faster** | **99%–100% fewer bytes** |
| Isolated serializer read (`byte[]` / `Stream` / `string`, source gen) | **5.3×–6.4× faster** | **98%–99% fewer bytes** |
| Long-text read / write | **14.5×** read · **4.2×** write | **78%** read · **72%** write fewer bytes |
| Read-only `XmlDocument` DOM (1–128 elements) | **1.4×–2.6× faster** | **82%–90% fewer bytes** |
| Streaming Exc-C14N + SHA-256 (large clinical XML) | **5.5× faster** | **>99.9% fewer GC allocs** (~**51%** lower RSS) |
| Enveloped XMLDSig verification (large clinical XML) | **3.8× faster** | **>99.9% fewer GC allocs** (~**57%** lower RSS) |

### Cryptography, CoreWCF.Security & SIMD Stage Improvements (`2020cc54` vs. `65414b54`)

Following single-pass cryptography scans, zero-alloc preflight/C14N primitives, and SIMD vectorization (measured via `--stages-only` and `--simd-bdn` on Linux x64 Ryzen 9 5900X AVX2, `.NET SDK 11.0.101`; distinct from the E2E 38-workload comparisons above):

| Benchmark / Stage | Speedup / Time Delta | Allocation / Control Comparison |
| --- | ---: | ---: |
| `xua-saml-envelope / stx-enveloped-verify` | **-50.3% time** (`1,306.4 → 649.7 µs`) | **-72.4% alloc** (`23,763 → 6,563 B/op`) |
| `clinical-64k / stx-utf8-preflight` | **-82.4% time** (`1,952.9 → 344.3 µs`) | **-51.4% alloc** (`4,704 → 2,288 B/op`) |
| `clinical-64k / stx-exc-c14n-sha256` | **-66.3% time** (`4,765.0 → 1,607.8 µs`) | **-90.7% alloc** (`2,848 → 264 B/op`) |
| `xmlenc-element-1mb / stx-xmlenc11-encrypt` | **-46.1% time** (`11,522.5 → 6,212.5 µs`) | **-69.5% alloc** (`9.52 MB → 2.90 MB/op`) |
| `mtom-2doc-2mb-signed-diskspill / stx-att-protect` | **-14.2% time** (`3,454.7 → 2,965.7 µs`) | **-97.9% alloc** (`2,105,804 → 44,895 B/op`) |
| `Encoding_CountUtf16Chars_Simd` (`64 B` / `4 KiB`, `HostDefault`) | **24.6×** / **25.9×** faster vs. BCL | `2.116 ns` / `138.800 ns` vs. `Encoding.UTF8.GetCharCount` |
| `Base64_RemoveSpacing_Simd` (`64 B` / `4 KiB`, `Vector128`) | **-31.7%** / **-36.9%** vs. `65414b54` | `3.62×` / `3.99×` vs. scalar (`HostDefault`) |

For detailed tables, methodology, transport tuning, and reproduction scripts, see [docs/PERFORMANCE.md](docs/PERFORMANCE.md).

## Packages

52 `src/*` projects produce **51 packable NuGet packages** (`System.Text.Xml.Analyzers.csproj` is `IsPackable=false`, while `System.Text.Xml.CodeFixes.csproj` packs under `PackageId=System.Text.Xml.Analyzers`; **50** apply on `net10.0`, and all **51** including `net11.0`-only `System.Text.Xml.Compression` apply on `net11.0`):

### Core & Tooling

| Package | Targets | Purpose |
| --- | --- | --- |
| [System.Text.Xml](src/System.Text.Xml/README.md) | `net10.0`, `net11.0` | Core reflection & async XML serializer, `Utf8XmlReader`/`Utf8XmlWriter`, `XmlDocument` DOM, `XmlElementNode`, `DataContract`, MTOM/XOP, XML 1.0/1.1 & XInclude (auto-bundles `System.Text.Xml.Analyzers`) |
| [System.Text.Xml.SourceGeneration](src/System.Text.Xml.SourceGeneration/README.md) | `net10.0` analyzer | Roslyn compile-time serializer & AOT-ready metadata generator (`STXG001`–`STXG011`) |
| [System.Text.Xml.Analyzers](src/System.Text.Xml.CodeFixes/README.md) | `netstandard2.0` analyzer | 112 Roslyn diagnostics (`STX1001`–`STX7016`, `STX9001`–`STX9006`) & 73 code fixes (`68` `STX*`, `5` `STXG*`) for correctness, security, AOT fast paths & `System.Xml` migration (auto-bundled + standalone) |

### Web, HTTP, SOAP & Messaging

| Package | Targets | Purpose |
| --- | --- | --- |
| [System.Net.Http.Xml](src/System.Net.Http.Xml/README.md) | `net10.0`, `net11.0` | `XmlContent`, `HttpClient`, and `HttpContent` streaming XML extensions |
| [System.Text.Xml.AspNetCore](src/System.Text.Xml.AspNetCore/README.md) | `net10.0`, `net11.0` | `PipeReader`/`PipeWriter` ASP.NET Core MVC input and output formatters |
| [System.Text.Xml.CoreWCF](src/System.Text.Xml.CoreWCF/README.md) | `net10.0`, `net11.0` | Opt-in CoreWCF SOAP 1.1/1.2 formatter (`XmlSerializer` & `DataContract`), streaming MTOM/XOP, WS-Addressing 1.0, and typed SOAP faults |
| [System.Text.Xml.Wsdl](src/System.Text.Xml.Wsdl/README.md) | `net10.0`, `net11.0` | Offline catalog-restricted WSDL 1.1/2.0 parser and AOT-friendly `XmlSerializerContext` DTO/client stub generator |
| [System.Text.Xml.ReliableMessaging](src/System.Text.Xml.ReliableMessaging/README.md) | `net10.0`, `net11.0` | WS-ReliableMessaging 1.1/1.2 streaming UTF-8 header codec and bounded sequence lifecycle state machine |
| [System.Text.Xml.As4](src/System.Text.Xml.As4/README.md) | `net10.0`, `net11.0` | Bounded OASIS ebMS 3.0 / eDelivery AS4 (1.15 & 2.0) messaging, GZip framing, and NRR receipt builder/validator |

### Security, Cryptography & Trust

| Package | Targets | Purpose |
| --- | --- | --- |
| [System.Text.Xml.Cryptography](src/System.Text.Xml.Cryptography/README.md) | `net10.0`, `net11.0` | Streaming Exc-C14N / C14N 1.0 / C14N 1.1, XPath Filter 2.0, XMLDSig 1.1, XML Encryption 1.1, and Post-Quantum ML-DSA/ML-KEM profiles |
| [System.Text.Xml.Cryptography.Legacy](src/System.Text.Xml.Cryptography.Legacy/README.md) | `net10.0`, `net11.0` | Explicit opt-in legacy XML cryptography compatibility tier (kept isolated from strict defaults) |
| [System.Text.Xml.Cryptography.XAdES](src/System.Text.Xml.Cryptography.XAdES/README.md) | `net10.0`, `net11.0` | ETSI EN 319 132-1 XAdES baseline signatures and verification over `System.Text.Xml.Cryptography` |
| [System.Text.Xml.CoreWCF.Security](src/System.Text.Xml.CoreWCF.Security/README.md) | `net10.0`, `net11.0` | Pre-dispatch SOAP middleware for IHE XUA SAML 2.0 (Bearer/HoK/Sender-Vouches), WS-Security 1.1.1, WS-Trust 1.3/1.4, and SwA/MTOM attachments |
| [System.Text.Xml.Saml2](src/System.Text.Xml.Saml2/README.md) | `net10.0`, `net11.0` | Standalone AOT-compatible OASIS SAML 2.0 WebSSO, metadata, bindings, and `EncryptedAssertion` support |

### Query, Validation & Document Foundations

| Package | Targets | Purpose |
| --- | --- | --- |
| [System.Text.Xml.XPath](src/System.Text.Xml.XPath/README.md) | `net10.0`, `net11.0` | Bounded W3C XPath 1.0 compiler & evaluator over `XmlDocument` and `XmlElementNode` |
| [System.Text.Xml.XPath2](src/System.Text.Xml.XPath2/README.md) | `net10.0`, `net11.0` | Bounded W3C XPath 2.0 (opt-in XPath 3.1 subset) evaluator and ISO Schematron `xpath2`/`xpath3` binding |
| [System.Text.Xml.Schema](src/System.Text.Xml.Schema/README.md) | `net10.0`, `net11.0` | Bounded W3C XSD 1.0 schema compiler and streaming document validator (XSD 1.0 only; no XSD 1.1 support) |
| [System.Text.Xml.Schematron](src/System.Text.Xml.Schematron/README.md) | `net10.0`, `net11.0` | ISO Schematron rule compiler and validator |
| [System.Text.Xml.RelaxNg](src/System.Text.Xml.RelaxNg/README.md) | `net10.0`, `net11.0` | Streaming ISO/IEC 19757-2 RELAX NG (XML & Compact syntax) validator and Part 4 NVDL dispatcher |
| [System.Text.Xml.DtdInfoset](src/System.Text.Xml.DtdInfoset/README.md) | `net10.0`, `net11.0` | Opt-in catalog-jailed DTD Infoset adapter (DITA defaults, NDATA/NOTATION, allowlisted MathML/JATS entities) |
| [System.Text.Xml.Catalogs](src/System.Text.Xml.Catalogs/README.md) | `net10.0`, `net11.0` | Offline directory-jailed OASIS XML Catalogs 1.1 resolver |
| [System.Text.Xml.Linking](src/System.Text.Xml.Linking/README.md) | `net10.0`, `net11.0` | Bounded, SSRF-safe W3C XLink 1.0/1.1 and XPointer fragment-ID graph resolver |
| [System.Text.Xml.Trivia](src/System.Text.Xml.Trivia/README.md) | `net10.0`, `net11.0` | Lossless, trivia-preserving UTF-8 XML syntax tree and minimal-diff span patcher |
| [System.Text.Xml.Svg.Sanitizer](src/System.Text.Xml.Svg.Sanitizer/README.md) | `net10.0`, `net11.0` | Streaming, fail-closed allowlist SVG 1.1/2 sanitizer with XSS, SSRF, DTD, and `<use>` DAG guards |

### Containers, Compression & JSON/FHIR Interop

| Package | Targets | Purpose |
| --- | --- | --- |
| [System.Text.Xml.Packaging.Zip](src/System.Text.Xml.Packaging.Zip/README.md) | `net10.0`, `net11.0` | Bounded ZIP and ECMA-376 OPC/OOXML/OCF/KMZ container reader and streaming writer |
| [System.Text.Xml.Packaging.Asic](src/System.Text.Xml.Packaging.Asic/README.md) | `net10.0`, `net11.0` | ETSI EN 319 162-1 ASiC-S and ASiC-E signed container writer and verifier |
| [System.Text.Xml.Compression](src/System.Text.Xml.Compression/README.md) | `net11.0` | Zstandard `PipeReader`/`PipeWriter` framing, HTTP dictionary negotiation, and reusable precompressed directory frames |
| [System.Text.Xml.Json](src/System.Text.Xml.Json/README.md) | `net10.0`, `net11.0` | Bounded streaming XML↔JSON transcoder (convention, schema, and FHIR R4 directory profiles) |
| [System.Text.Xml.Json.AspNetCore](src/System.Text.Xml.Json.AspNetCore/README.md) | `net10.0`, `net11.0` | Streaming ASP.NET Core HTTP bridge for FHIR R4 XML↔JSON directory messages |

### Finance, Government, Legal & Tax

| Package | Targets | Purpose |
| --- | --- | --- |
| [System.Text.Xml.Iso20022](src/System.Text.Xml.Iso20022/README.md) | `net10.0`, `net11.0` | ISO 20022 Business Application Header, envelope, signing, and catalog-backed schema helpers |
| [System.Text.Xml.Xbrl](src/System.Text.Xml.Xbrl/README.md) | `net10.0`, `net11.0` | XBRL 2.1, Taxonomy Package 1.0, DTS, Dimensions 1.0, Inline XBRL 1.1, OIM 1.0, and Formula/Table Linkbase helpers |
| [System.Text.Xml.Fpml](src/System.Text.Xml.Fpml/README.md) | `net10.0`, `net11.0` | FpML derivatives XML messaging validation and streaming helpers |
| [System.Text.Xml.EInvoicing](src/System.Text.Xml.EInvoicing/README.md) | `net10.0`, `net11.0` | EN 16931 / UBL / CII e-invoicing profile validation and streaming helpers |
| [System.Text.Xml.TaxFiling](src/System.Text.Xml.TaxFiling/README.md) | `net10.0`, `net11.0` | Streaming validators for CRS v3.0, FATCA v2.0.1, CbC v2.0, SAF-T 2.0, and IRS MeF envelopes/packages |
| [System.Text.Xml.LegalDocML](src/System.Text.Xml.LegalDocML/README.md) | `net10.0`, `net11.0` | Akoma Ntoso / LegalDocML parsing, patching, and validation helpers |
| [System.Text.Xml.Niem](src/System.Text.Xml.Niem/README.md) | `net10.0`, `net11.0` | Offline NIEM 5.2/6.0 IEPD ZIP/directory reader and CTAS validator |
| [System.Text.Xml.CodeLists](src/System.Text.Xml.CodeLists/README.md) | `net10.0`, `net11.0` | OASIS genericode / Context Value Association (CVA) code list validation helpers |

### Publishing, Technical Documentation & Manufacturing

| Package | Targets | Purpose |
| --- | --- | --- |
| [System.Text.Xml.Epub](src/System.Text.Xml.Epub/README.md) | `net10.0`, `net11.0` | EPUB 3.3 package validation, accessibility checks, and font de-obfuscation |
| [System.Text.Xml.Publishing](src/System.Text.Xml.Publishing/README.md) | `net10.0`, `net11.0` | DITA 1.3/2.0, DocBook 5.1/5.2, ONIX 3.0/3.1, and JATS 1.4 / BITS 2.2 / Crossref 5.5.0 / DataCite 4.6 helpers |
| [System.Text.Xml.S1000D](src/System.Text.Xml.S1000D/README.md) | `net10.0`, `net11.0` | Air-gapped S1000D (4.1–6.0) DMC/PMC/ICN parsing, BREX validation, applicability, and CSDB package reader |
| [System.Text.Xml.Manufacturing](src/System.Text.Xml.Manufacturing/README.md) | `net10.0`, `net11.0` | Manufacturing and industrial XML exchange validation and streaming helpers |

### Geospatial, Media & Developer Tooling

| Package | Targets | Purpose |
| --- | --- | --- |
| [System.Text.Xml.Geospatial.Gpx](src/System.Text.Xml.Geospatial.Gpx/README.md) | `net10.0`, `net11.0` | Streaming GPX 1.1 reader/writer |
| [System.Text.Xml.Geospatial.Kml](src/System.Text.Xml.Geospatial.Kml/README.md) | `net10.0`, `net11.0` | Bounded KML/KMZ reader/writer |
| [System.Text.Xml.Geospatial.Gml](src/System.Text.Xml.Geospatial.Gml/README.md) | `net10.0`, `net11.0` | Bounded GML geometry and CRS-aware parsing helpers |
| [System.Text.Xml.Geospatial.Metadata](src/System.Text.Xml.Geospatial.Metadata/README.md) | `net10.0`, `net11.0` | ISO 19115/19139 geospatial metadata helpers |
| [System.Text.Xml.Media.TimedText](src/System.Text.Xml.Media.TimedText/README.md) | `net10.0`, `net11.0` | UTF-8 TTML parser, rational SMPTE timecode math, and IMSC 1.1/1.2 / EBU-TT-D validators |
| [System.Text.Xml.Media.Dash](src/System.Text.Xml.Media.Dash/README.md) | `net10.0`, `net11.0` | MPEG-DASH MPD streaming parser and validation helpers |
| [System.Text.Xml.Media.Imf](src/System.Text.Xml.Media.Imf/README.md) | `net10.0`, `net11.0` | SMPTE IMF CPL/ASSETMAP/PKL reader and asset digest verifier |
| [System.Text.Xml.Media.Broadcast](src/System.Text.Xml.Media.Broadcast/README.md) | `net10.0`, `net11.0` | Broadcast exchange XML metadata helpers |
| [System.Text.Xml.BuildTools](src/System.Text.Xml.BuildTools/README.md) | `net10.0`, `net11.0` | MSBuild/NuGet/project XML inspection and span-patching helpers |
| [System.Text.Xml.Localization](src/System.Text.Xml.Localization/README.md) | `net10.0`, `net11.0` | XLIFF / localization XML parsing and span-patching helpers |

## Documentation

Browse the full [Documentation Hub (`docs/README.md`)](docs/README.md), or jump directly to:

- **Guides:** [Getting Started](docs/GETTING-STARTED.md) · [Feature Guide](docs/FEATURE-GUIDE.md) · [Feature Map](docs/FEATURES.md) · [UTF-8 Token APIs](docs/UTF8-TOKENS.md) · [Cryptography & SOAP Security](docs/CRYPTOGRAPHY.md) · [Roslyn Analyzers & Migration](docs/analyzers/README.md)
- **Standards & Quality:** [Conformance](docs/CONFORMANCE.md) · [Fuzzing & Security Audit](docs/FUZZING-AND-SECURITY-AUDIT.md) · [BCL Parity Triage](docs/BCL-PARITY-TRIAGE.md) · [Performance & Benchmarks](docs/PERFORMANCE.md) · [Engineering Workflow](docs/ENGINEERING.md)
- **Project:** [Backlog & Next Steps](docs/BACKLOG-AND-NEXT-STEPS.md) · [Provenance](docs/PROVENANCE.md) · [Contributing](CONTRIBUTING.md) · [Security Policy](SECURITY.md) · [Changelog](CHANGELOG.md) · [Third-Party Notices](THIRD-PARTY-NOTICES.md)

## Build & Test

`global.json` pins SDK `11.0.101` (`latestPatch` roll-forward), building and testing both `net10.0` and `net11.0` across `System.Text.Xml.slnx` (**130 evaluated MSBuild projects** / 127 explicit entries) and `System.Text.Xml.CoreWCF.slnx` (**22 evaluated MSBuild projects** / 18 explicit entries). Across **55 active test suites**, unfiltered `System.Text.Xml.Tests` passed **10,633/10,633** (`net10.0`) and **10,675/10,675** (`net11.0`) with the pinned W3C 20130923 corpus, and all **54 remaining companion, conformance, analyzer, F#, fuzz, parity, and vertical suites** passed with zero warnings:

```sh
# Core solutions
dotnet build System.Text.Xml.slnx -c Release
dotnet build System.Text.Xml.CoreWCF.slnx -c Release

# Spec conformance, integration, fuzz regressions, and isolated BCL parity
dotnet test tests/System.Text.Xml.Conformance.Tests/System.Text.Xml.Conformance.Tests.csproj -c Release
dotnet test tests/System.Text.Xml.Integration.Tests/System.Text.Xml.Integration.Tests.csproj -c Release
dotnet test tests/System.Text.Xml.FuzzRegressions/System.Text.Xml.FuzzRegressions.csproj -c Release
dotnet test tests/System.Text.Xml.BclParity.Tests/System.Text.Xml.BclParity.Tests.csproj -c Release
dotnet test tests/System.Text.Xml.Tests/System.Text.Xml.Tests.csproj -c Release --filter "Category!=Corpus"
```

See [CONTRIBUTING.md](CONTRIBUTING.md) for W3C 20130923 corpus setup and commands for all 55 active test suites.

## License

Licensed under the [MIT License](LICENSE). See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for third-party attributions.
