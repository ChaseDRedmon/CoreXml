# CoreXml

`CoreXml` is a high-performance XML stack for modern .NET (`net10.0` and `net11.0`) with a security-focused posture. It combines reflection and Roslyn source-generated serialization, SIMD-accelerated UTF-8 token APIs, streaming `PipeReader`/`PipeWriter` I/O, and modular companion packages for query, validation, SOAP/HTTP, XML cryptography, and industry standards.

**Pre-1.0** · `0.2.0` · [Getting Started](docs/GETTING-STARTED.md) · [Packages](docs/PACKAGES.md) · [Benchmarks](docs/BENCHMARKS.md) · [Docs Hub](docs/README.md) · [MIT](LICENSE)

## Highlights

- **AOT-ready serialization:** Reflection and Roslyn source generation (`XmlSerializerContext`) with `DataContract`, unions, polymorphism, and reference preservation ([Feature Map & Guide](docs/FEATURES.md)).
- **Zero-allocation UTF-8 & streaming I/O:** SIMD-accelerated `Utf8XmlReader`/`Utf8XmlWriter` plus `Stream`, `PipeReader`/`PipeWriter`, `IAsyncEnumerable`, and MTOM/XOP ([UTF-8 Tokens](docs/FEATURES.md#utf-8-token-and-buffer-apis)).
- **Security-focused defaults:** `AllowDtd = false`, bounded depth/size/entity quotas, XML 1.0 (4e/5e) & XML 1.1, and fail-closed profiles ([Conformance](docs/CONFORMANCE.md), [Security](SECURITY.md)).
- **DOM, query & validation:** Read-only `XmlDocument`, mutable `XmlElementNode`, lossless `Trivia`, plus XPath 1.0/2.0, XSD 1.0, ISO Schematron, and RELAX NG/NVDL.
- **Modular ecosystem:** 51 NuGet packages covering HTTP, ASP.NET Core, CoreWCF SOAP, XML Cryptography (classical & post-quantum ML-DSA/ML-KEM), SAML 2.0, AS4, Zstandard, JSON/FHIR, and industry formats ([Package Catalog](docs/PACKAGES.md)).
- **Migration tooling:** 145 Roslyn diagnostics (`CXML*`), 11 generator rules (`CXMLG*`), and 86 automated code fixes for `System.Xml` migration and AOT fast paths ([Analyzer Guide](docs/analyzers/README.md)).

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
| **PubMed 198.79 MB scan (1T / 24T)** | `0.533 GiB/s` (`0 B` alloc; **1.72×** vs `System.Xml`, **1.21×** vs Rust `quick-xml`, **3.31×** vs `libxml2`); scales to **`5.082 GiB/s`** at 24T |
| **E2E HTTP, MVC & CoreWCF (38 workloads)** | **3.2×–3.3× faster**, **58%–60%** fewer allocated bytes (source gen vs native `System.Xml`) |
| **Isolated serializer & DOM** | **5.3×–10.0× faster** with **98%–100%** fewer bytes; read-only `XmlDocument` **1.4×–2.6× faster** |
| **Streaming Exc-C14N & XMLDSig** | **3.8×–5.5× faster**, **>99.9%** fewer GC allocations on large clinical XML |

See [Benchmarks Overview](docs/BENCHMARKS.md), [PubMed Cross-Language Report](benchmarks/CoreXml.PubMedBenchmarks/results/summary.md), and [TechEmpower Benchmark](benchmarks/CoreXml.TechEmpowerBenchmarks/README.md).

## Packages

52 `src/*` projects produce **51 packable NuGet packages** (`50` on `net10.0`, all `51` including `net11.0`-only `CoreXml.Compression` on `net11.0`). The core `CoreXml` package auto-bundles `CoreXml.Analyzers`.

Browse the full list by domain in the **[Package Catalog (`docs/PACKAGES.md`)](docs/PACKAGES.md)**.

## Build & Test

`global.json` pins SDK `11.0.101` (`net10.0` + `net11.0`, **55 active test suites** across `CoreXml.slnx` and `CoreXml.CoreWCF.slnx`):

```sh
dotnet build CoreXml.Libraries.slnx -c Release          # libraries only (or: dotnet build CoreXml.slnx -c LibrariesRelease)
dotnet build CoreXml.slnx -c Release
dotnet build CoreXml.CoreWCF.slnx -c Release
dotnet test --project tests/CoreXml.Tests/CoreXml.Tests.csproj -c Release
```

See [CONTRIBUTING.md](CONTRIBUTING.md) for W3C 20130923 corpus setup and full test suite commands.

## Documentation & License

[Documentation Hub](docs/README.md) · [Engineering Workflow](docs/ENGINEERING.md) · [Security Policy](SECURITY.md) · [Changelog](CHANGELOG.md) · [MIT License](LICENSE) · [Third-Party Notices](THIRD-PARTY-NOTICES.md) · [Tributes](TRIBUTES.md)
