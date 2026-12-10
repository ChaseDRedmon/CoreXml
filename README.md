# System.Text.Xml

High-performance, UTF-8-first XML 1.0 (Fourth & Fifth Edition) serialization library for .NET — designed in the spirit of `System.Text.Json`, with zero runtime dependency on `System.Xml`.

> **Pre-release (`0.1.0-preview.1`):** Active development; not yet published to public NuGet.org. Licensed under the [MIT License](LICENSE).

## Highlights

- **Zero `System.Xml` dependency** in `System.Text.Xml` and `System.Text.Xml.SourceGeneration`, with zero runtime NuGet dependencies.
- **Two-tier buffered & streaming execution architecture:**
  - **Buffered fast paths:** Stack-only UTF-8 pull reader (`Utf8XmlTokenReader`), SIMD escaping/decoding, direct UTF-8 `ReflectionFastWrite`/`ReflectionFastRead` with lazy JIT `DynamicMethod` delegates, and zero-allocation pooled UTF-8 buffers.
  - **Incremental async streaming:** Resumable chunked `XmlSerializer.DeserializeAsync(PipeReader/Stream)` and incremental `XmlSerializer.SerializeAsync(PipeWriter/Stream)` with backpressure.
- **Roslyn Source Generator (`[XmlSerializable]`):** Compile-time `XmlSerializerContext` metadata and direct UTF-8 fast paths for AOT/trimmed scenarios and low startup latency.
- **XML 1.0 Fourth & Fifth Edition compliance:** Selectable `Xml10Edition.Fourth` / `Xml10Edition.Fifth`, secure defaults (`AllowDtd = false`, external DTD/entity refusal, depth and entity-expansion quotas), and strict UTF-8 / UTF-16 validation.
- **First-class framework & HTTP integrations:**
  - [`System.Net.Http.Xml`](src/System.Net.Http.Xml/README.md) — `XmlContent`, `HttpClientXmlExtensions`, and `HttpContentXmlExtensions` (`GetFromXmlAsync`, `PostAsXmlAsync`, `PutAsXmlAsync`, `PatchAsXmlAsync`, `ReadFromXmlAsync`, `GetFromXmlAsAsyncEnumerable`).
  - [`System.Text.Xml.AspNetCore`](src/System.Text.Xml.AspNetCore/README.md) — MVC input/output formatters over Kestrel `Request.BodyReader` / `Response.BodyWriter` (`AllowSynchronousIO = false`).
  - [`System.Text.Xml.CoreWCF`](src/System.Text.Xml.CoreWCF/README.md) — Opt-in `[UseSystemTextXml]` SOAP operation serialization for CoreWCF (`net10.0;net11.0`) with reflection and source-generated contexts.

## Quick Start

### 1. Define a contract & serialize

```csharp
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Serializer = System.Text.Xml.XmlSerializer;

[XmlRoot("order", Namespace = "urn:orders")]
public sealed class Order
{
    [XmlAttribute("id")]
    public int Id { get; set; }

    [XmlElement("product", Namespace = "urn:orders")]
    public string Product { get; set; } = string.Empty;
}

string xml = Serializer.Serialize(new Order { Id = 42, Product = "Tea & coffee" });
Order? order = Serializer.Deserialize<Order>(xml);
byte[] utf8 = Serializer.SerializeToUtf8Bytes(order);
```

### 2. Source generation (`[XmlSerializable]`)

```csharp
[XmlSerializable(typeof(Order))]
public sealed partial class OrderContext : XmlSerializerContext;

string xml = Serializer.Serialize(new Order { Id = 42, Product = "Tea & coffee" }, OrderContext.Default);
Order? order = Serializer.Deserialize<Order>(xml, OrderContext.Default);
```

### 3. Streaming with `PipeReader` / `PipeWriter`

```csharp
await Serializer.SerializeAsync(pipeWriter, order, OrderContext.Default, cancellationToken);
Order? streamed = await Serializer.DeserializeAsync<Order>(pipeReader, OrderContext.Default, cancellationToken);
```

### 4. ASP.NET Core MVC

```csharp
using System.Text.Xml.AspNetCore;

builder.Services
    .AddControllers()
    .AddSystemTextXmlFormatters(OrderContext.Default); // or AddSystemTextXmlFormatters() for reflection
```

### 5. CoreWCF SOAP

```csharp
using System.Text.Xml.CoreWCF;

[ServiceContract, XmlSerializerFormat]
public interface IOrderService
{
    [OperationContract]
    [UseSystemTextXml(typeof(OrderContext))] // or [UseSystemTextXml] for reflection
    Order Echo(Order order);
}
```

## Measured Performance (`docs/PERFORMANCE.md`)

Release `.NET 10.0.8` (`X64 RyuJIT`, `TieredPGO`), compared against native `System.Xml.Serialization.XmlSerializer`:

| Workload | STX Reflection vs. Native | STX Source-Gen vs. Native |
| --- | --- | --- |
| Micro: Flat write (`byte[]`) | `0.15×` alloc | **`76.5 ns` / `96 B`** (`8.1×` faster, `86×` less alloc) |
| Micro: Flat write (`Stream`) | `0.11×` alloc | **`78.8 ns` / `0 B`** (`7.6×` faster, `0 B` alloc) |
| Micro: Flat read (`byte[]`) | Direct UTF-8 JIT | **`314.1 ns` / `384 B`** (`4.7×` faster, `11×` less alloc) |
| E2E ASP.NET Core `flat` POST (`c=4`) | **`41,986 req/s`** (`3.01×`, `0.18×` alloc) | **`52,283 req/s`** (`3.75×`, `0.18×` alloc) |
| E2E ASP.NET Core `order-10` POST | **`9,092 req/s`** (`3.15×`, `0.20×` alloc) | **`10,662 req/s`** (`3.69×`, `0.21×` alloc) |
| E2E ASP.NET Core `order-256` POST | **`483 req/s`** (`1.88×`) | **`918 req/s`** (`3.58×`) |
| E2E ASP.NET Core `1 MiB` GET | **`577 req/s`** (`3.08×`, `623 MiB/s`, `0.10×` alloc) | **`363 req/s`** (`1.94×`, `392 MiB/s`) |
| E2E ASP.NET Core `10 MiB` GET | **`58.4 req/s`** (`2.82×`, `634 MiB/s`, `0.08×` alloc) | **`43.2 req/s`** (`2.08×`, `469 MiB/s`) |
| E2E ASP.NET Core `10 MiB` POST | **`1.76×`** faster, `~11.6 MiB` lower Peak RSS | **`2.24×`** faster, `~10.3 MiB` lower Peak RSS |
| E2E CoreWCF `flat` SOAP (`c=4`) | **`40,870 req/s`** (`1.41×`, `0.81×` alloc) | **`45,979 req/s`** (`1.58×`, `0.81×` alloc) |
| E2E CoreWCF `order-10` SOAP | **`7,589 req/s`** (`1.09×`, `0.86×` alloc) | **`8,854 req/s`** (`1.27×`, `0.84×` alloc) |

See [docs/PERFORMANCE.md](docs/PERFORMANCE.md) for full BenchmarkDotNet (`DefaultJob`) and E2E CSV datasets, methodology, and open optimization hotspots.

## Capabilities at a Glance

| Area | Status |
| --- | --- |
| String, UTF-8 span/`byte[]`, `Stream`, and `PipeReader`/`PipeWriter` serialization & deserialization | Implemented |
| Primitives & BCL scalars (`Int128`/`UInt128`, `Half`, `Version`, `DateOnly`/`TimeOnly`, `DateTimeOffset`, `TimeSpan`, `Guid`, Base64 `byte[]`/`Memory<byte>`) | Implemented |
| Attributes, namespaces, text-only contracts, custom `XmlConverter<T>`, `WriteIndented` layout, frozen options | Implemented |
| Arrays, lists, linked lists, sets, queues, stacks, concurrent collections, string-key dictionaries | Implemented |
| Roslyn Source Generator (`[XmlSerializable]`, `XmlSerializerContext`) with direct UTF-8 fast paths | Implemented |
| Owned XML 1.0 Fourth & Fifth Edition reader/writer + UTF-8 token APIs (`Utf8XmlTokenReader`, `Utf8XmlWriter`) | Implemented |
| HTTP client extensions (`System.Net.Http.Xml`), ASP.NET Core MVC formatters (`System.Text.Xml.AspNetCore`) & CoreWCF SOAP adapter (`System.Text.Xml.CoreWCF`) | Implemented (preview) |
| XML 1.1 (`#304`), XSD export, reference preservation, `.NET 11` P7 runtime-async, public NuGet release | Tracked in [GitHub Issues](https://github.com/ChaseDRedmon/System.Text.Xml/issues) |

## Packages

| Package | Target(s) | Purpose |
| --- | --- | --- |
| `System.Text.Xml` | `net10.0` | Core serializer, owned XML 1.0 4e/5e reader/writer, UTF-8 token APIs |
| `System.Text.Xml.SourceGeneration` | `net10.0` (Roslyn Analyzer) | Compile-time `[XmlSerializable]` source generator |
| `System.Net.Http.Xml` | `net10.0` | `XmlContent` and `HttpClient`/`HttpContent` XML extension methods |
| `System.Text.Xml.AspNetCore` | `net10.0` | ASP.NET Core MVC `PipeReader`/`PipeWriter` input & output formatters |
| `System.Text.Xml.CoreWCF` | `net10.0;net11.0` | Opt-in `[UseSystemTextXml]` CoreWCF SOAP operation formatter |

## Documentation

- [Getting Started](docs/GETTING-STARTED.md) — contracts, options, and source generation walkthrough
- [Feature Guide](docs/FEATURE-GUIDE.md) — collections, namespaces, null/nil handling, layout, and scalars
- [UTF-8 Token APIs](docs/UTF8-TOKENS.md) — low-level `Utf8XmlWriter` and `Utf8XmlReader`/`Utf8XmlTokenReader`
- [Performance](docs/PERFORMANCE.md) — BenchmarkDotNet and E2E ASP.NET Core / CoreWCF baselines
- [Conformance](docs/CONFORMANCE.md) — XML 1.0 Fourth & Fifth Edition conformance and W3C corpus policy
- [Contributing](CONTRIBUTING.md) · [Security](SECURITY.md) · [Changelog](CHANGELOG.md) · [Third-Party Notices](THIRD-PARTY-NOTICES.md)

## Build & Test

`global.json` pins SDK `10.0.300` for `System.Text.Xml.slnx`:

```sh
dotnet build System.Text.Xml.slnx -c Release
dotnet test tests/System.Text.Xml.Conformance.Tests/System.Text.Xml.Conformance.Tests.csproj -c Release
dotnet test tests/System.Text.Xml.Integration.Tests/System.Text.Xml.Integration.Tests.csproj -c Release
dotnet test tests/System.Text.Xml.AspNetCore.Tests/System.Text.Xml.AspNetCore.Tests.csproj -c Release
dotnet test tests/System.Text.Xml.Tests/System.Text.Xml.Tests.csproj -c Release --filter "Category!=Corpus"
```

For full W3C 20130923 corpus testing locally (or CoreWCF `net10.0;net11.0` testing), see [CONTRIBUTING.md](CONTRIBUTING.md).

## License

Licensed under the [MIT License](LICENSE). See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for third-party attributions.
