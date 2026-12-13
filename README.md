# System.Text.Xml

High-performance, UTF-8-first XML 1.0 (Fourth & Fifth Edition) serialization library for .NET — designed in the spirit of `System.Text.Json`, with zero runtime dependency on `System.Xml`.

> **Pre-release (`0.1.0-preview.1`):** Active development; not yet published to public NuGet.org. Licensed under the [MIT License](LICENSE).

## Highlights

- **Zero `System.Xml` dependency** in `System.Text.Xml`, `System.Text.Xml.SourceGeneration`, and `System.Net.Http.Xml`, with zero runtime NuGet dependencies.
- **Two-tier buffered & streaming execution architecture:**
  - **Buffered fast paths:** Stack-only UTF-8 pull reader (`Utf8XmlReader`), SIMD escaping/decoding/Base64, direct UTF-8 `ReflectionFastWrite`/`ReflectionFastRead` with lazy JIT `DynamicMethod` delegates, and zero-allocation pooled UTF-8 buffers.
  - **Incremental async streaming:** Resumable chunked `XmlSerializer.DeserializeAsync(PipeReader/Stream)` (`StreamingDeserializer` + multi-segment SIMD `Utf8XmlReader`) and incremental `XmlSerializer.SerializeAsync(PipeWriter/Stream)` with backpressure.
- **Roslyn Source Generator (`[XmlSerializable]`):** Compile-time `XmlSerializerContext` metadata, direct UTF-8 fast paths, and direct `CoreXmlWriter`/`CoreXmlReader` bridges for CoreWCF and low-latency / trimmed scenarios.
- **XML 1.0 Fourth & Fifth Edition compliance:** Selectable `Xml10Edition.Fourth` / `Xml10Edition.Fifth`, secure defaults (`AllowDtd = false`, external DTD/entity refusal, depth and entity-expansion quotas), and strict UTF-8 / UTF-16 validation.
- **First-class framework & HTTP integrations:**
  - [`System.Net.Http.Xml`](src/System.Net.Http.Xml/README.md) — `XmlContent`, `HttpClientXmlExtensions`, and `HttpContentXmlExtensions` (`GetFromXmlAsync`, `PostAsXmlAsync`, `PutAsXmlAsync`, `PatchAsXmlAsync`, `ReadFromXmlAsync`, `GetFromXmlAsAsyncEnumerable`) with bounded contiguous fast paths.
  - [`System.Text.Xml.AspNetCore`](src/System.Text.Xml.AspNetCore/README.md) — MVC input/output formatters over Kestrel `Request.BodyReader` / `Response.BodyWriter` (`AllowSynchronousIO = false`).
  - [`System.Text.Xml.CoreWCF`](src/System.Text.Xml.CoreWCF/README.md) — Opt-in `[UseSystemTextXml]` SOAP 1.1 / 1.2 operation serialization for CoreWCF (`net10.0;net11.0`) with direct pooled `XmlDictionaryWriter`/`XmlDictionaryReader` bridging and `XmlDictionaryString` atom caching.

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

Release `.NET 10.0.8` (`X64 RyuJIT`, `TieredPGO`), compared against native `System.Xml.Serialization.XmlSerializer`. Across all **38 E2E workloads** (core ASP.NET Core, core CoreWCF, and TEFCA / Carequality / Sequoia FHIR R4 healthcare interoperability, commit `3813ef9`), **STX Source-Gen beats Native on 38/38 workloads (100%)** and **STX Reflection beats Native on 37/38 workloads (97.4%)**:

| Workload | STX Reflection vs. Native | STX Source-Gen vs. Native |
| --- | --- | --- |
| Micro: Flat write (`byte[]`, `0fb3f61`) | `0.15×` alloc | **`76.5 ns` / `96 B`** (`8.1×` faster, `86×` less alloc) |
| Micro: Flat write (`Stream`, `0fb3f61`) | `0.11×` alloc | **`78.8 ns` / `0 B`** (`7.6×` faster, `0 B` alloc) |
| Micro: Flat read (`byte[]`, `0fb3f61`) | Direct UTF-8 JIT (post-`0fb3f61`) | **`314.1 ns` / `384 B`** (`4.7×` faster, `11×` less alloc) |
| E2E ASP.NET Core `flat` POST (`c=4`) | **`52,793 req/s`** (`3.15×`, `0.18×` alloc) | **`69,300 req/s`** (`4.13×`, `0.18×` alloc) |
| E2E ASP.NET Core `order-256` POST | **`878 req/s`** (`2.96×`, `0.40×` alloc) | **`2,171 req/s`** (`7.31×`, `0.46×` alloc) |
| E2E ASP.NET Core `1 MiB` POST / GET | **`4.34×`** / **`2.90×`** (`0.45×` / `0.11×` alloc) | **`4.16×`** / **`2.24×`** (`0.53×` alloc on POST) |
| E2E ASP.NET Core `10 MiB` POST / GET | **`3.89×`** / **`2.83×`** (`0.46×` / `0.08×` alloc) | **`3.71×`** / **`2.20×`** (`0.54×` alloc on POST) |
| E2E CoreWCF `flat` SOAP (`c=4`) | **`30,051 req/s`** (`1.54×`, `0.79×` alloc) | **`48,885 req/s`** (`2.50×`, `0.79×` alloc) |
| E2E CoreWCF `order-256` / `order-1mb` SOAP | **`2.28×`** / **`1.08×`** (`134.5 MiB` vs `137.4 MiB` RSS) | **`2.27×`** / **`2.44×`** (`132.0 MiB` vs `137.4 MiB` RSS) |
| Healthcare TEFCA `iti39-250k` / `iti80-250k` (ASP.NET Core) | **`8.33×`** (`953 MiB/s`) / **`5.13×`** (`0.09×` alloc) | **`8.94×`** (`1,023 MiB/s`) / **`4.83×`** (`0.09×` alloc) |
| Healthcare Carequality `ccda-250k` POST / `xua-iti38-50` SOAP 1.2 | **`5.01×`** (`0.86×` alloc) / **`1.69×`** (`0.34×` alloc) | **`5.14×`** (`0.86×` alloc) / **`2.08×`** (`0.32×` alloc) |
| Healthcare Sequoia FHIR `bundle-500` GET / POST & `sync-50` HttpClient | **`2.67×`** / **`2.77×`** / **`1.45×`** (`0.51×` alloc) | **`3.37×`** / **`3.09×`** / **`1.62×`** (`0.51×` alloc) |

See [docs/PERFORMANCE.md](docs/PERFORMANCE.md) for the complete BenchmarkDotNet (`DefaultJob`) and Milestone P8/P9 E2E CSV datasets, SHA-256 receipts, and before/after deltas.

## Capabilities at a Glance

| Area | Status |
| --- | --- |
| String, UTF-8 span/`byte[]`, `Stream`, and `PipeReader`/`PipeWriter` serialization & deserialization | Implemented |
| Primitives & BCL scalars (`Int128`/`UInt128`, `Half`, `Version`, `DateOnly`/`TimeOnly`, `DateTimeOffset`, `TimeSpan`, `Guid`, Base64 `byte[]`/`Memory<byte>`) | Implemented |
| Attributes, namespaces, text-only contracts, custom `XmlConverter<T>`, `WriteIndented` layout, frozen options | Implemented |
| Arrays, lists, linked lists, sets, queues, stacks, concurrent collections, string-key dictionaries | Implemented |
| Roslyn Source Generator (`[XmlSerializable]`, `XmlSerializerContext`) with direct UTF-8 fast paths & NativeAOT compatibility (`IsAotCompatible`) | Implemented |
| Owned XML 1.0 Fourth & Fifth Edition reader/writer + UTF-8 token APIs (`Utf8XmlReader`, `Utf8XmlWriter`) | Implemented |
| HTTP client extensions (`System.Net.Http.Xml`), ASP.NET Core MVC formatters (`System.Text.Xml.AspNetCore`) & CoreWCF SOAP adapter (`System.Text.Xml.CoreWCF`) | Implemented (preview) |
| `XmlDocument`/`XmlNode` DOM (`#519`), nested polymorphism & `ReferenceHandler.Preserve` (`#520`), XML 1.1 (`#304`), custom encodings (`#250`), Exc-C14N (`#305`), `.NET 11` P7 (`#130`–`#138`) | Tracked in [GitHub Issues](https://github.com/ChaseDRedmon/System.Text.Xml/issues) |

## Packages

| Package | Target(s) | Purpose |
| --- | --- | --- |
| `System.Text.Xml` | `net10.0;net11.0` (`runtime-async=on` on `net11.0`) | Core serializer, owned XML 1.0 4e/5e reader/writer, UTF-8 token APIs |
| `System.Text.Xml.SourceGeneration` | `net10.0` (Roslyn Analyzer, `.NET 10` & `.NET 11` SDKs) | Compile-time `[XmlSerializable]` source generator |
| `System.Net.Http.Xml` | `net10.0;net11.0` (`runtime-async=on` on `net11.0`) | `XmlContent` and `HttpClient`/`HttpContent` XML extension methods |
| `System.Text.Xml.AspNetCore` | `net10.0;net11.0` (`runtime-async=on` on `net11.0`) | ASP.NET Core MVC `PipeReader`/`PipeWriter` input & output formatters |
| `System.Text.Xml.CoreWCF` | `net10.0;net11.0` (`runtime-async=on` on `net11.0`) | Opt-in `[UseSystemTextXml]` CoreWCF SOAP operation formatter |

## Documentation

- [Getting Started](docs/GETTING-STARTED.md) — contracts, options, and source generation walkthrough
- [Feature Guide](docs/FEATURE-GUIDE.md) — collections, namespaces, null/nil handling, layout, and scalars
- [Feature Map](docs/FEATURES.md) — `System.Text.Json` → `System.Text.Xml` capability and parity matrix
- [UTF-8 Token APIs](docs/UTF8-TOKENS.md) — low-level `Utf8XmlWriter` and `Utf8XmlReader`
- [Performance](docs/PERFORMANCE.md) — BenchmarkDotNet and E2E ASP.NET Core / CoreWCF baselines
- [Conformance](docs/CONFORMANCE.md) — XML 1.0 Fourth & Fifth Edition conformance and W3C corpus policy
- [Contributing](CONTRIBUTING.md) · [Security](SECURITY.md) · [Changelog](CHANGELOG.md) · [Third-Party Notices](THIRD-PARTY-NOTICES.md)

## Build & Test

`global.json` pins SDK `11.0.101` for `System.Text.Xml.slnx` (building and testing both `net10.0` and `net11.0`):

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
