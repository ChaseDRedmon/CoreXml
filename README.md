# System.Text.Xml

`System.Text.Xml` is a high-performance, secure-by-default XML stack for modern .NET (`net10.0` and `net11.0`). It provides reflection and Roslyn source-generated serialization (`XmlSerializerContext`), SIMD-accelerated UTF-8 token APIs (`Utf8XmlReader` / `Utf8XmlWriter`), streaming `PipeReader` / `PipeWriter` I/O, read-only and editable XML DOMs, XPath 1.0 / XSD / ISO Schematron, and optional packages for HTTP, ASP.NET Core, CoreWCF SOAP 1.1/1.2 + MTOM, XML Cryptography / WS-Security / IHE XUA SAML 2.0, Zstandard pipe compression, and XML↔JSON / FHIR R4 transcoding.

**Pre-release** · `0.1.0-preview.1` · [Documentation Hub](docs/README.md) · [Getting Started](docs/GETTING-STARTED.md) · [MIT](LICENSE)

## Highlights

- **Reflection & AOT-ready source generation:** Map elements, attributes, namespaces, `[XmlArray]`/`[XmlArrayItem]`, XSD choices (`[XmlChoiceIdentifier]`), `[XmlEnum]`, `[DefaultValue]`, mixed content, wildcards (`[XmlAnyElement]`/`[XmlAnyAttribute]`), unions (C# 15 & F# DUs), closed-hierarchy & open-generic polymorphism, `XmlReferenceHandler.Preserve`, `DataContract` contracts, and opt-in `IXmlSerializable` ([Feature Guide](docs/FEATURE-GUIDE.md)).
- **Streaming UTF-8 & async pipelines:** Serialize directly to `IBufferWriter<byte>`, `Stream`, or `PipeWriter`; read from `ReadOnlySpan<byte>`, `ReadOnlySequence<byte>`, `Stream`, or `PipeReader`, including `SerializeAsyncEnumerable` / `DeserializeAsyncEnumerable` (`WrappedDocument` and `0x1E` `FramedDocuments`), zero-copy streaming MTOM/XOP (`XmlMultipartReader`), and `XmlPooledBufferWriter` / `XmlPrefixedReadStream`.
- **Low-level UTF-8 tokens & SIMD fast paths:** Zero-allocation `Utf8XmlReader` / `Utf8XmlStartTag` / `Utf8XmlWriter` / `Utf8XmlStreamWriter` with `FragmentMode`, `AddInheritedNamespace*`, `MaxNamespaceDeclarations`, `XmlWhitespace.*SearchValues`, `XmlEncoding.CountUtf16Chars`, and self-contained per-width SIMD kernels with zero `#if NET*` directives or `System.Xml`/`SignedXml` runtime delegations ([UTF-8 Token APIs](docs/UTF8-TOKENS.md)).
- **Secure-by-default standards profiles:** XML 1.0 Fourth & Fifth Editions, XML 1.1 & Namespaces 1.1, `AllowDtd = false` by default, typed `Dom.XmlDocument` quota exceptions (`XmlProcessingException` / `XmlProcessingFailureKind`), bounded depth/character/entity quotas, opt-in bounded `ExternalDtdResolver`, `EncodingProvider` support, and `xml:id` / `xml:base` / opt-in XInclude 1.0 & 1.1 ([Conformance](docs/CONFORMANCE.md), [Security Policy](SECURITY.md)).
- **Document models, query & validation:** Zero-copy read-only `System.Text.Xml.Dom.XmlDocument`, mutable `System.Text.Xml.Nodes.XmlElementNode` with `System.Xml.Linq`-style helpers, plus companion packages for [XPath 1.0](src/System.Text.Xml.XPath/README.md), [W3C XSD 1.0 validation](src/System.Text.Xml.Schema/README.md) (XSD 1.0 only; no XSD 1.1 support), and [ISO Schematron](src/System.Text.Xml.Schematron/README.md).
- **Web, SOAP, security & transport adapters:** Optional packages for [HttpClient](src/System.Net.Http.Xml/README.md), [ASP.NET Core MVC](src/System.Text.Xml.AspNetCore/README.md), [CoreWCF SOAP 1.1/1.2 + MTOM + WS-Addressing](src/System.Text.Xml.CoreWCF/README.md), [XML Cryptography (Exc-C14N, C14N 1.1, XPath Filter 2.0, XMLDSig 1.1, XML Encryption 1.1)](docs/CRYPTOGRAPHY.md), [CoreWCF Security (IHE XUA SAML 2.0, WS-Security 1.1.1, WS-Trust 1.3/1.4, SwA/MTOM)](src/System.Text.Xml.CoreWCF.Security/README.md), [Zstandard pipes](src/System.Text.Xml.Compression/README.md), and [XML↔JSON / FHIR R4](src/System.Text.Xml.Json/README.md).
- **Roslyn analyzers, code fixes & `System.Xml` migration:** 106 diagnostics (`STX1001`–`STX7016`) and 69 automated IDE / `dotnet format` code fixes (including `STXG*` generator fixes) covering correctness, security, AOT/UTF-8 fast paths, and guided migration from `System.Xml.*`, `DataContractSerializer`, `SignedXml`, and stock CoreWCF—bundled automatically in `System.Text.Xml` and available standalone via `System.Text.Xml.Analyzers` ([Analyzer & Migration Guide](docs/analyzers/README.md)).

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

Measured on `.NET 11.0.1` and `.NET 10.0.8` (Linux x64, AVX2, 3-trial medians) against in-box `System.Xml` / `SignedXml`. All figures below are relative speedups and allocation reductions; see [Performance](docs/PERFORMANCE.md) and the [post-P22 qualification report](docs/evidence/p22/p22-simd-qualification.md) for full raw measurements, hardware details, and reproduction steps.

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
| Read-only `XmlDocument` DOM (1–128 elements) | **1.4×–2.4× faster** | **82%–90% fewer bytes** |
| Streaming Exc-C14N + SHA-256 (large clinical XML) | **5.5× faster** | **>99.9% fewer GC allocs** (~**51%** lower RSS) |
| Enveloped XMLDSig verification (large clinical XML) | **3.8× faster** | **>99.9% fewer GC allocs** (~**57%** lower RSS) |

### P29 Cryptography, CoreWCF.Security & SIMD Stage Improvements (`2020cc54` vs. `65414b54`)

Following P27–P29 single-pass cryptography scans, zero-alloc preflight/C14N primitives, and SIMD vectorization (measured via `--stages-only` and `--simd-bdn` on Linux x64 Ryzen 9 5900X AVX2, `.NET SDK 11.0.101`; distinct from the P22 E2E 38-workload comparisons above):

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

15 `src/*` projects produce **14 packable NuGet packages** (`System.Text.Xml.Analyzers.csproj` is `IsPackable=false`, while `System.Text.Xml.CodeFixes.csproj` packs under `PackageId=System.Text.Xml.Analyzers`; 13 packages apply on `net10.0`, and all 14 including `net11.0`-only `System.Text.Xml.Compression` apply on `net11.0`):

| Package | Targets | Purpose |
| --- | --- | --- |
| [System.Text.Xml](docs/GETTING-STARTED.md) | `net10.0`, `net11.0` | Core reflection & async XML serializer, `Utf8XmlReader`/`Utf8XmlWriter`, `XmlDocument` DOM, `XmlElementNode`, `DataContract`, MTOM/XOP, XML 1.0/1.1 & XInclude (auto-bundles `System.Text.Xml.Analyzers`) |
| [System.Text.Xml.SourceGeneration](docs/GETTING-STARTED.md#5-source-generation-optional) | `net10.0` analyzer | Roslyn compile-time serializer & AOT-ready metadata generator (`STXG001`–`STXG011`) |
| [System.Text.Xml.Analyzers](docs/analyzers/README.md) | `netstandard2.0` analyzer | 106 Roslyn diagnostics (`STX1001`–`STX7016`) & 69 code fixes for correctness, security, AOT fast paths & `System.Xml` migration (auto-bundled in `System.Text.Xml`, plus standalone package) |
| [System.Net.Http.Xml](src/System.Net.Http.Xml/README.md) | `net10.0`, `net11.0` | `XmlContent`, `HttpClient`, and `HttpContent` streaming XML extensions |
| [System.Text.Xml.AspNetCore](src/System.Text.Xml.AspNetCore/README.md) | `net10.0`, `net11.0` | `PipeReader`/`PipeWriter` ASP.NET Core MVC input and output formatters |
| [System.Text.Xml.CoreWCF](src/System.Text.Xml.CoreWCF/README.md) | `net10.0`, `net11.0` | Opt-in CoreWCF SOAP 1.1/1.2 formatter (`XmlSerializer` & `DataContract`), streaming MTOM/XOP, WS-Addressing 1.0, and typed SOAP faults |
| [System.Text.Xml.Cryptography](src/System.Text.Xml.Cryptography/README.md) | `net10.0`, `net11.0` | Streaming Exc-C14N / C14N 1.0 / C14N 1.1, XPath Filter 2.0, XMLDSig 1.1, and XML Encryption 1.1 (AES-GCM + RSA-OAEP-SHA256) |
| [System.Text.Xml.CoreWCF.Security](src/System.Text.Xml.CoreWCF.Security/README.md) | `net10.0`, `net11.0` | Pre-dispatch SOAP 1.2 middleware for IHE XUA SAML 2.0 (Bearer/HoK/Sender-Vouches), WS-Security 1.1.1, WS-Trust 1.3/1.4, and SwA/MTOM attachments |
| [System.Text.Xml.XPath](src/System.Text.Xml.XPath/README.md) | `net10.0`, `net11.0` | Bounded W3C XPath 1.0 compiler & evaluator over `XmlDocument` and `XmlElementNode` |
| [System.Text.Xml.Schema](src/System.Text.Xml.Schema/README.md) | `net10.0`, `net11.0` | Bounded W3C XSD 1.0 schema compiler and streaming document validator (XSD 1.0 only; no XSD 1.1 support) |
| [System.Text.Xml.Schematron](src/System.Text.Xml.Schematron/README.md) | `net10.0`, `net11.0` | ISO Schematron rule compiler and validator built on `System.Text.Xml.XPath` |
| [System.Text.Xml.Compression](src/System.Text.Xml.Compression/README.md) | `net11.0` | Zstandard `PipeReader`/`PipeWriter` framing, HTTP dictionary negotiation, and reusable precompressed directory frames |
| [System.Text.Xml.Json](src/System.Text.Xml.Json/README.md) | `net10.0`, `net11.0` | Bounded streaming XML↔JSON transcoder (convention, schema, and FHIR R4 directory profiles) |
| [System.Text.Xml.Json.AspNetCore](src/System.Text.Xml.Json.AspNetCore/README.md) | `net10.0`, `net11.0` | Streaming ASP.NET Core HTTP bridge for FHIR R4 XML↔JSON directory messages |

## Documentation

Browse the full [Documentation Hub (`docs/README.md`)](docs/README.md), or jump directly to:

- **Guides:** [Getting Started](docs/GETTING-STARTED.md) · [Feature Guide](docs/FEATURE-GUIDE.md) · [Feature Map](docs/FEATURES.md) · [UTF-8 Token APIs](docs/UTF8-TOKENS.md) · [Cryptography & SOAP Security](docs/CRYPTOGRAPHY.md) · [Roslyn Analyzers & Migration](docs/analyzers/README.md)
- **Standards & Quality:** [Conformance](docs/CONFORMANCE.md) · [Fuzzing & Security Audit](docs/FUZZING-AND-SECURITY-AUDIT.md) · [BCL Parity Triage](docs/BCL-PARITY-TRIAGE.md) · [Performance & Benchmarks](docs/PERFORMANCE.md) · [Engineering Workflow](docs/ENGINEERING.md)
- **Project:** [Backlog & Next Steps](docs/BACKLOG-AND-NEXT-STEPS.md) · [Provenance](docs/PROVENANCE.md) · [Contributing](CONTRIBUTING.md) · [Security Policy](SECURITY.md) · [Changelog](CHANGELOG.md) · [Third-Party Notices](THIRD-PARTY-NOTICES.md)

## Build & Test

`global.json` pins SDK `11.0.101` (`latestPatch` roll-forward), building and testing both `net10.0` and `net11.0` across `System.Text.Xml.slnx` (33 evaluated MSBuild projects) and `System.Text.Xml.CoreWCF.slnx` (22 evaluated MSBuild projects). In the P29 verification pass (`2020cc54`), unfiltered `System.Text.Xml.Tests` passed **10,349/10,349** (`net10.0`) and **10,391/10,391** (`net11.0`), and all **16 companion test suites** passed **3,665/3,665** with zero warnings:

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

See [CONTRIBUTING.md](CONTRIBUTING.md) for W3C 20130923 corpus setup and commands for all 16 companion test suites.

## License

Licensed under the [MIT License](LICENSE). See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for third-party attributions.
