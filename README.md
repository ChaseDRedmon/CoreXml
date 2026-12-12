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

## Measured performance

On a Ryzen 9 5900X running Linux x64, we measured 38 end-to-end workloads on each runtime. The [P7/P12 candidate](docs/evidence/p7-p12/README.md) is identified by Git tree `93d1f06bb862`. Each workload ran with the native XML serializer, System.Text.Xml reflection and source generation.

| Release runtime | Mode | Higher req/s than native | Fewer B/request than native | Rate vs native | B/request vs native |
|---|---|---:|---:|---:|---:|
| .NET 11.0.1 | Reflection | 36/38 | 35/38 | 2.31× | 0.44× |
| .NET 11.0.1 | Source generation | 38/38 | 37/38 | 3.39× | 0.40× |
| .NET 10.0.8 | Reflection | 35/38 | 35/38 | 2.27× | 0.45× |
| .NET 10.0.8 | Source generation | 38/38 | 38/38 | 3.22× | 0.42× |

Ratios are geometric means of the 38 per-workload ratios. Counts compare observed medians. The [full comparison](docs/evidence/p7-p12/pipelines.md) includes the published P9 run, the code before #584, the merged #587 baseline and the P7/P12 candidate. See the [method and raw measurements](docs/evidence/p7-p12/README.md) for timing variation, GC and memory limits.

[Compare the before and after measurements](docs/evidence/p7-p12/README.md#what-changed-between-revisions) for the three fresh product revisions, including allocations on a single advertised processor and HTTP encodings.

### Serializer microbenchmarks

Each cell shows **mean ns/op / allocated B/op** for a 69-byte document with BenchmarkDotNet `DefaultJob` on .NET 10.0.8.

| Flat operation | Native | Reflection | Source generation |
|---|---:|---:|---:|
| Write to `byte[]` | 608.8 / 8,296 | 193.9 / 96 | 76.3 / 96 |
| Write to a borrowed `Stream` | 594.3 / 7,856 | 159.0 / 0 | 75.8 / 0 |
| Read from `byte[]` | 1,471.7 / 4,368 | 322.3 / 72 | 275.2 / 72 |
| Read from a borrowed `Stream` | 1,496.1 / 4,280 | 346.2 / 72 | 293.0 / 72 |

### Kestrel, ASP.NET Core and CoreWCF SOAP

Each cell shows **requests/s / managed B per request**. These are medians from three runs of each suite, including client and server work. SOAP uses CoreWCF with SOAP 1.1. SOAP12 uses SOAP 1.2 with WS-Addressing. The FHIR client row includes deserialization. All healthcare fixtures are synthetic.

#### .NET 11.0.1

| Pipeline | Operation × concurrency | Native | Reflection | Source generation |
|---|---|---:|---:|---:|
| MVC | `flat` POST ×1 | 5,580.7 / 38,249 | 15,219.3 / 6,625 | 19,214.9 / 6,809 |
| MVC | `flat` POST ×4 | 18,676.3 / 38,279 | 52,642.7 / 6,630 | 65,276.8 / 6,810 |
| MVC | `order-10` POST ×1 | 3,599.3 / 46,321 | 13,598.1 / 8,971 | 15,025.2 / 8,739 |
| MVC | `order-10` GET ×1 | 6,190.5 / 21,889 | 18,957.7 / 6,057 | 22,784.8 / 6,018 |
| MVC | `order-256` POST ×1 | 264.1 / 242,912 | 926.1 / 95,490 | 2,431.0 / 95,291 |
| MVC | `order-256` GET ×1 | 1,149.5 / 33,250 | 9,071.6 / 6,614 | 8,194.5 / 6,462 |
| MVC | `order-1mb` POST ×1 | 22.7 / 5,504,460 | 105.5 / 2,497,311 | 110.2 / 2,495,847 |
| MVC | `order-1mb` GET ×1 | 247.9 / 269,011 | 675.0 / 18,334 | 777.5 / 18,140 |
| MVC | `order-10mb` GET ×1 | 26.2 / 2,464,313 | 72.9 / 128,389 | 82.3 / 127,989 |
| MVC | `order-10mb` POST ×1 | 2.4 / 55,359,406 | 8.8 / 25,637,392 | 9.1 / 25,638,502 |
| CoreWCF | `flat` SOAP ×1 | 5,518.0 / 18,605 | 6,300.3 / 14,851 | 14,958.9 / 14,693 |
| CoreWCF | `flat` SOAP ×4 | 18,710.2 / 18,696 | 24,697.6 / 14,890 | 48,892.4 / 14,692 |
| CoreWCF | `order-10` SOAP ×1 | 3,890.6 / 25,414 | 5,887.7 / 22,599 | 11,525.4 / 21,869 |
| CoreWCF | `order-256` SOAP ×1 | 493.2 / 205,928 | 1,305.8 / 211,248 | 2,245.9 / 198,108 |
| CoreWCF | `order-1mb` SOAP ×1 | 31.4 / 10,180,768 | 34.2 / 10,644,977 | 88.1 / 10,226,212 |

<details>
<summary>All 23 healthcare cases on .NET 11.0.1</summary>

| Pipeline | Operation × concurrency | Native | Reflection | Source generation |
|---|---|---:|---:|---:|
| TEFCA MVC | `iti55-pd` POST ×1 | 3,441.8 / 50,051 | 4,521.1 / 11,675 | 4,994.5 / 11,475 |
| TEFCA MVC | `iti38-50` POST ×1 | 318.0 / 49,365 | 1,173.5 / 11,605 | 1,884.3 / 10,614 |
| TEFCA MVC | `iti39-30k` POST ×1 | 1,739.4 / 39,917 | 5,378.6 / 7,397 | 5,299.6 / 7,569 |
| TEFCA MVC | `iti39-250k` POST ×1 | 329.1 / 42,396 | 3,080.2 / 13,502 | 3,252.9 / 12,104 |
| TEFCA MVC | `iti80-250k` POST ×1 | 300.2 / 3,016,326 | 2,699.0 / 271,251 | 2,788.1 / 271,101 |
| TEFCA CoreWCF | `iti55-pd` SOAP12 ×1 | 2,837.2 / 34,763 | 2,971.5 / 25,599 | 4,522.4 / 25,237 |
| TEFCA CoreWCF | `iti38-50` SOAP12 ×1 | 667.7 / 34,354 | 638.6 / 21,425 | 1,084.3 / 21,126 |
| TEFCA CoreWCF | `iti39-250k` SOAP12 ×1 | 1,743.5 / 558,225 | 2,078.0 / 546,822 | 2,331.3 / 544,907 |
| TEFCA CoreWCF | `iti80-250k` SOAP12 ×1 | 321.7 / 2,205,552 | 520.4 / 836,443 | 536.1 / 849,287 |
| Carequality MVC | `ccda-30k` POST ×1 | 959.1 / 151,090 | 845.8 / 88,751 | 2,458.1 / 88,436 |
| Carequality MVC | `ccda-250k` POST ×1 | 120.7 / 742,173 | 174.9 / 637,449 | 405.3 / 635,559 |
| Carequality MVC | `ccda-1.5mb` POST ×1 | 20.4 / 4,301,738 | 66.2 / 3,948,216 | 72.0 / 3,939,742 |
| Carequality MVC | `iti39-unwrap-ccda250k` POST ×1 | 150.4 / 1,249,489 | 218.6 / 891,206 | 552.5 / 877,361 |
| Carequality CoreWCF | `xua-iti55` SOAP12 ×1 | 2,336.4 / 116,635 | 3,463.5 / 42,465 | 4,710.8 / 41,026 |
| Carequality CoreWCF | `xua-iti38-50` SOAP12 ×1 | 534.0 / 116,264 | 1,024.4 / 38,541 | 1,184.6 / 37,294 |
| Carequality CoreWCF | `xua-iti39-ccda250k` SOAP12 ×1 | 1,121.7 / 640,483 | 1,337.0 / 562,572 | 1,419.1 / 564,106 |
| FHIR MVC | `bundle-50` GET ×1 | 983.5 / 29,247 | 2,487.1 / 11,309 | 6,119.8 / 7,662 |
| FHIR MVC | `bundle-500` GET ×1 | 122.1 / 50,663 | 350.8 / 44,384 | 926.7 / 15,784 |
| FHIR MVC | `bundle-5000` GET ×1 | 13.6 / 253,949 | 36.0 / 380,730 | 103.4 / 96,062 |
| FHIR MVC | `bundle-50` POST ×1 | 299.3 / 308,211 | 815.3 / 254,451 | 1,064.8 / 250,775 |
| FHIR MVC | `bundle-500` POST ×1 | 33.7 / 2,498,933 | 95.0 / 2,421,567 | 123.2 / 2,392,560 |
| FHIR MVC | `bundle-5000` POST ×1 | 3.4 / 24,480,029 | 8.7 / 24,198,952 | 11.3 / 23,911,647 |
| FHIR client | `sync-50` GET+DESER ×1 | 629.4 / 509,034 | 985.7 / 253,979 | 1,099.2 / 250,546 |

</details>

<details>
<summary>All 38 pipeline cases on .NET 10.0.8</summary>

| Pipeline | Operation × concurrency | Native | Reflection | Source generation |
|---|---|---:|---:|---:|
| MVC | `flat` POST ×1 | 5,188.7 / 38,588 | 15,714.8 / 6,897 | 19,544.2 / 7,081 |
| MVC | `flat` POST ×4 | 18,195.8 / 38,559 | 52,942.1 / 6,897 | 65,063.4 / 7,082 |
| MVC | `order-10` POST ×1 | 3,755.1 / 46,564 | 12,533.3 / 9,244 | 15,258.1 / 9,010 |
| MVC | `order-10` GET ×1 | 6,287.2 / 22,041 | 20,216.2 / 6,249 | 25,296.3 / 6,209 |
| MVC | `order-256` POST ×1 | 303.0 / 241,915 | 921.1 / 95,841 | 2,345.7 / 95,642 |
| MVC | `order-256` GET ×1 | 1,505.9 / 32,391 | 10,376.0 / 6,887 | 12,088.1 / 6,650 |
| MVC | `order-1mb` POST ×1 | 24.5 / 5,518,642 | 106.6 / 2,503,757 | 109.4 / 2,504,014 |
| MVC | `order-1mb` GET ×1 | 248.4 / 269,970 | 734.6 / 26,090 | 798.4 / 25,934 |
| MVC | `order-10mb` GET ×1 | 26.9 / 2,474,697 | 75.0 / 206,170 | 84.2 / 205,890 |
| MVC | `order-10mb` POST ×1 | 2.4 / 55,351,659 | 9.0 / 25,714,637 | 9.3 / 25,713,835 |
| CoreWCF | `flat` SOAP ×1 | 5,757.4 / 18,636 | 7,819.9 / 14,869 | 16,466.9 / 14,739 |
| CoreWCF | `flat` SOAP ×4 | 19,715.3 / 18,775 | 30,380.2 / 14,937 | 51,274.9 / 14,822 |
| CoreWCF | `order-10` SOAP ×1 | 4,125.9 / 25,464 | 6,689.8 / 22,722 | 9,814.2 / 21,836 |
| CoreWCF | `order-256` SOAP ×1 | 642.2 / 207,050 | 1,434.5 / 211,076 | 1,662.0 / 198,508 |
| CoreWCF | `order-1mb` SOAP ×1 | 48.5 / 10,146,490 | 38.3 / 10,359,521 | 86.8 / 9,911,352 |
| TEFCA MVC | `iti55-pd` POST ×1 | 3,348.5 / 50,304 | 5,025.1 / 11,911 | 5,658.2 / 11,707 |
| TEFCA MVC | `iti38-50` POST ×1 | 408.9 / 48,951 | 958.6 / 12,484 | 2,138.6 / 11,477 |
| TEFCA MVC | `iti39-30k` POST ×1 | 1,668.3 / 39,106 | 5,980.0 / 7,656 | 6,985.1 / 7,801 |
| TEFCA MVC | `iti39-250k` POST ×1 | 367.0 / 40,828 | 3,392.1 / 12,830 | 4,014.6 / 14,580 |
| TEFCA MVC | `iti80-250k` POST ×1 | 317.2 / 3,015,451 | 2,752.2 / 272,949 | 2,757.3 / 271,201 |
| TEFCA CoreWCF | `iti55-pd` SOAP12 ×1 | 3,638.7 / 34,833 | 4,638.9 / 25,658 | 5,516.1 / 25,555 |
| TEFCA CoreWCF | `iti38-50` SOAP12 ×1 | 745.2 / 34,207 | 1,174.2 / 21,215 | 1,333.1 / 20,919 |
| TEFCA CoreWCF | `iti39-250k` SOAP12 ×1 | 2,042.5 / 559,802 | 2,215.7 / 546,649 | 2,282.8 / 544,848 |
| TEFCA CoreWCF | `iti80-250k` SOAP12 ×1 | 422.9 / 2,196,375 | 1,337.8 / 828,434 | 1,425.9 / 828,216 |
| Carequality MVC | `ccda-30k` POST ×1 | 1,038.1 / 150,557 | 735.9 / 89,094 | 2,312.9 / 88,736 |
| Carequality MVC | `ccda-250k` POST ×1 | 128.0 / 742,078 | 118.5 / 639,409 | 391.2 / 636,271 |
| Carequality MVC | `ccda-1.5mb` POST ×1 | 21.0 / 4,305,931 | 61.4 / 3,958,852 | 72.9 / 3,939,591 |
| Carequality MVC | `iti39-unwrap-ccda250k` POST ×1 | 158.3 / 1,248,716 | 186.6 / 893,225 | 532.5 / 877,700 |
| Carequality CoreWCF | `xua-iti55` SOAP12 ×1 | 2,510.1 / 116,646 | 3,076.3 / 42,185 | 4,148.5 / 40,934 |
| Carequality CoreWCF | `xua-iti38-50` SOAP12 ×1 | 506.0 / 116,266 | 860.9 / 38,356 | 1,174.5 / 37,418 |
| Carequality CoreWCF | `xua-iti39-ccda250k` SOAP12 ×1 | 1,118.3 / 644,783 | 1,315.8 / 562,584 | 1,389.1 / 558,691 |
| FHIR MVC | `bundle-50` GET ×1 | 1,015.1 / 28,457 | 2,244.7 / 12,048 | 3,565.9 / 8,319 |
| FHIR MVC | `bundle-500` GET ×1 | 123.0 / 50,650 | 323.6 / 50,400 | 513.6 / 21,463 |
| FHIR MVC | `bundle-5000` GET ×1 | 13.2 / 269,014 | 33.8 / 439,747 | 75.3 / 152,163 |
| FHIR MVC | `bundle-50` POST ×1 | 297.3 / 307,244 | 800.5 / 255,342 | 995.3 / 251,431 |
| FHIR MVC | `bundle-500` POST ×1 | 33.1 / 2,499,463 | 92.6 / 2,427,749 | 124.8 / 2,398,092 |
| FHIR MVC | `bundle-5000` POST ×1 | 3.3 / 24,482,369 | 8.7 / 24,256,463 | 11.4 / 23,966,597 |
| FHIR client | `sync-50` GET+DESER ×1 | 565.1 / 498,591 | 978.1 / 254,133 | 1,092.0 / 250,698 |

</details>

The [latency, GC and memory tables](docs/evidence/p7-p12/latency.md) give p95, p99 and measured peak RSS for each available case. On .NET 11.0.1 the 1 MiB CoreWCF SOAP order peaked at 128.3 MiB with source generation and 131.9 MiB with native. It was the one generated case with a higher allocation median than native (+0.45%, overlapping trial ranges). In the synthetic TEFCA `iti39-250k` case, generated MVC delivered 1,036.13 MiB/s and generated CoreWCF SOAP 1.2 delivered 743.92 MiB/s.

[Performance history](docs/PERFORMANCE.md) includes the original P4, P8 and P9 evidence and the scope of each comparison.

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

`global.json` pins SDK `11.0.100` for `System.Text.Xml.slnx` (building and testing both `net10.0` and `net11.0`):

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
