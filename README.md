# CoreXml

`CoreXml` is a high-performance XML stack for modern .NET (`net10.0` and `net11.0`) with a security-focused posture. It combines reflection and Roslyn source-generated serialization, SIMD-accelerated UTF-8 token APIs, streaming `PipeReader`/`PipeWriter` I/O, and modular companion packages for query, validation, SOAP/HTTP, XML cryptography, and industry standards.

**Pre-1.0** · `0.5.0` (pre-release) · [Getting Started](docs/GETTING-STARTED.md) · [Packages](docs/PACKAGES.md) · [Benchmarks](docs/BENCHMARKS.md) · [Docs Hub](docs/README.md) · [MIT](LICENSE)

## Highlights

- **AOT-ready serialization:** Reflection and Roslyn source generation (`XmlSerializerContext`) with full Tier-1 UTF-8 fast-path parity across `DataContract`, polymorphism (including C# 15 `closed` hierarchies), C#/F# unions, choices, value-type `struct`/`record struct` DTOs, inline dictionaries, `XmlElementNode` & pure concrete cyclic graphs, modern BCL scalars & frozen/immutable collections, and reference preservation ([Feature Map & Guide](docs/FEATURES.md)).
- **Zero-allocation UTF-8 & streaming I/O:** SIMD-accelerated `Utf8XmlReader`/`Utf8XmlWriter` plus O(1) input route classification, Tier-1 XML 1.0 declaration prolog support, `Stream`, `PipeReader`/`PipeWriter`, `IAsyncEnumerable`, and MTOM/XOP ([UTF-8 Tokens](docs/FEATURES.md#utf-8-token-and-buffer-apis)).
- **Security-focused defaults & failure-path hardening:** `AllowDtd = false`, zero `unsafe` blocks (`<AllowUnsafeBlocks>false</AllowUnsafeBlocks>`), strong-name signed assemblies (`PublicKeyToken=cb1b1974a756f606`), `CryptographicOperations.ZeroMemory` pooled-buffer scrubbing (`ZeroingArrayPool` / `XmlZeroingMemoryPool`) with fail-closed unwind zeroing across all 51 packages (`CXMS001`–`CXMS010`), ephemeral AES-256-GCM encrypted disk spills (`XmlEncryptedTempFile`), fail-closed `X509ChainTrustPolicy` & unified async replay protection, zero-cost low-cardinality telemetry (`XmlTelemetry`, `CoreXmlAspNetCoreTelemetry`, `CoreXmlCoreWcfTelemetry`, `XmlSecurityTelemetry`), wire-value error scrubbing, bounded depth/size/entity quotas, and XML 1.0 (4e/5e) & XML 1.1 ([Conformance](docs/CONFORMANCE.md), [Security](SECURITY.md), [Regulated Hardening](docs/REGULATED-HARDENING.md)).
- **DOM, query & validation:** Read-only `XmlDocument`, mutable `XmlElementNode`, lossless `Trivia`, plus XPath 1.0/2.0, XSD 1.0, ISO Schematron, and RELAX NG/NVDL.
- **Modular ecosystem:** 51 NuGet packages organized into **10 Core Tier**, **19 Preview Platform/Protocol Companion**, and **22 Preview Domain Vertical Companion** packages covering HTTP, ASP.NET Core, CoreWCF SOAP, XML Cryptography (classical & post-quantum ML-DSA/ML-KEM), SAML 2.0, AS4, Zstandard, JSON/FHIR, and industry formats ([Package Catalog](docs/PACKAGES.md)).
- **Migration tooling:** 147 Roslyn diagnostics (`CXML*`), 12 generator rules (`CXMLG001`–`CXMLG012`, including opt-in `CXMLG012` Tier-1 bailout reporting), and 87 automated code fixes for `System.Xml` migration and AOT fast paths ([Migration Guide](docs/MIGRATION.md), [Analyzer Guide](docs/analyzers/README.md)).

## Quick Start

```csharp
using CoreXml.Serialization;
using Serializer = CoreXml.XmlSerializer;

var order = new Order { Id = 42, Product = "Tea & coffee" };
string xml = Serializer.Serialize(order, OrderContext.Default);
Order? copy = Serializer.Deserialize<Order>(xml, OrderContext.Default);

[XmlRoot("order", Namespace = "urn:orders")]
public sealed class Order
{
    [XmlAttribute("id")] public int Id { get; set; }
    [XmlElement("product", Namespace = "urn:orders")] public string Product { get; set; } = "";
}

[XmlSerializable(typeof(Order))]
public sealed partial class OrderContext : XmlSerializerContext;
```

See [Getting Started](docs/GETTING-STARTED.md) for reflection usage, `PipeReader`/`PipeWriter` streaming, ASP.NET Core MVC formatters, and CoreWCF SOAP services.

## Performance at a Glance

| Workload | Headline Result |
| --- | --- |
| **Firely FHIR R4 XML (`0.5.0`)** | `CoreXml_SourceGen` (Tier-1 `XmlElementNode` + cyclic graphs) **9.01×–11.96×** faster serialize (**97.2%–97.5%** fewer bytes) and **5.71×–9.30×** faster deserialize (**92.0%–92.5%** fewer bytes) vs. `Hl7.Fhir.R4` (`System.Xml`); `CoreXmlFirelyXmlEngine` **6.54×–9.03×** faster deserialize and **2.18×–2.51×** faster serialize (`.NET 10`) |
| **Isolated serializer & DOM (`0.3.0` / `0.4.0`)** | **9.3×–9.9×** faster writes (`99%–100%` fewer bytes) and **7.6×–8.2×** faster reads (`98%–99.4%` fewer bytes) vs. `System.Xml.XmlSerializer`; read-only `XmlDocument` **1.4×–2.6×** faster |
| **`0.3.0` Tier-1 routing & fast paths (vs. `0.2.0`)** | XML declaration prolog reads **4.3×–14.4×** faster (`-78%` to `-98%` alloc); polymorphic writes **11.6×** faster; multi-model `GeneratedDefaultRead` **-5.4% to -75.7%**; case-insensitive nested read **-81%** |
| **ASP.NET Core MVC & CoreWCF SOAP (`0.3.0`)** | ASP.NET Core MVC **4.79×** geomean faster (**77.1%** fewer bytes, up to **69,754 req/s**); CoreWCF SOAP **2.23×** geomean faster (up to **45,483 req/s**, **3.27×** on flat SOAP); overall 38-workload E2E **3.2×–3.3×** faster |
| **PubMed 198.79 MB scan (1T / 24T)** | `0.533 GiB/s` (`0 B` alloc; **1.72×** vs `System.Xml`, **1.21×** vs Rust `quick-xml`, **3.31×** vs `libxml2`); scales to **`5.082 GiB/s`** at 24T |
| **Streaming Exc-C14N & XMLDSig** | **3.8×–5.5× faster**, **>99.9%** fewer GC allocations on large clinical XML |

See [Benchmarks Overview](docs/BENCHMARKS.md), [PubMed Cross-Language Report](benchmarks/CoreXml.PubMedBenchmarks/results/summary.md), and [TechEmpower Benchmark](benchmarks/CoreXml.TechEmpowerBenchmarks/README.md).

## Which Package Should I Install?

52 `src/*` projects produce **51 packable NuGet packages** (`50` on `net10.0`, all `51` including `net11.0`-only `CoreXml.Compression` on `net11.0`). The core `CoreXml` package auto-bundles `CoreXml.Analyzers`.

| Tier | Need | Packages |
| --- | --- | --- |
| **Core Tier** (10) | Serialization, NativeAOT, analyzers, web/SOAP, crypto, JSON/FHIR, XSD 1.0, XPath 2.0 | `CoreXml`, `CoreXml.SourceGeneration`, `CoreXml.Analyzers`, `CoreXml.AspNetCore`, `CoreXml.Http`, `CoreXml.CoreWCF`, `CoreXml.Cryptography`, `CoreXml.Json`, `CoreXml.Schema`, `CoreXml.XPath2` |
| **Preview Platform & Protocol Companions** (19) | XPath 1.0, Schematron, RELAX NG, ZIP/ASiC, Zstd (`net11.0`), SAML 2.0, AS4, WS-Security/XUA, WSDL, XAdES | Opt-in companion packages built on Core Tier primitives |
| **Preview Domain Vertical Companions** (22) | Finance, gov/tax, publishing, aerospace, geospatial, media, MSBuild/XLIFF | Bounded industry-format packages verified with synthetic fixtures |

Browse tiers, support expectations, and the full table in **[Package Catalog (`docs/PACKAGES.md`)](docs/PACKAGES.md#package-tiers)**, try runnable **[samples/](samples/README.md)**, or migrate off `System.Xml` with **[docs/MIGRATION.md](docs/MIGRATION.md)**.

## Build & Test

`global.json` pins SDK `11.0.101` (`net10.0` + `net11.0`, **59 active NUnit 5 / Microsoft.Testing.Platform test suites** across `CoreXml.slnx`, `CoreXml.CoreWCF.slnx`, and `CoreXml.BclParity.Tests`, plus **6 runnable samples** in `CoreXml.Samples.slnx`):

```sh
dotnet build CoreXml.Libraries.slnx -c Release          # libraries only (or: dotnet build CoreXml.slnx -c LibrariesRelease)
dotnet build CoreXml.slnx -c Release
dotnet build CoreXml.CoreWCF.slnx -c Release
dotnet test --project tests/CoreXml.Tests/CoreXml.Tests.csproj -c Release
dotnet test --project tests/CoreXml.Serialization.Tests/CoreXml.Serialization.Tests.csproj -c Release
dotnet test --project tests/CoreXml.SourceGeneration.Tests/CoreXml.SourceGeneration.Tests.csproj -c Release
```

See [CONTRIBUTING.md](CONTRIBUTING.md) for W3C 20130923 corpus setup and full test suite commands.

## Documentation & License

[Documentation Hub](docs/README.md) · [Migration Guide](docs/MIGRATION.md) · [Samples](samples/README.md) · [Regulated Hardening](docs/REGULATED-HARDENING.md) · [Release Checklist](docs/RELEASE-CHECKLIST.md) · [Engineering Workflow](docs/ENGINEERING.md) · [Security Policy](SECURITY.md) · [Changelog](CHANGELOG.md) · [MIT License](LICENSE) · [Third-Party Notices](THIRD-PARTY-NOTICES.md) · [Tributes](TRIBUTES.md)
