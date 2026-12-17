# System.Text.Xml

System.Text.Xml serializes .NET objects to XML with reflection or a source-generated
`XmlSerializerContext`. Use the synchronous serializer for in-memory documents,
streams and pipes for incremental I/O, and the optional HTTP, MVC and CoreWCF adapters
for services.

**Pre-release** · `0.1.0-preview.1` · [Build from source](docs/GETTING-STARTED.md) · [MIT](LICENSE)

## Highlights

- Map elements, attributes, namespaces, collections and polymorphic contracts with [XML annotations](docs/FEATURE-GUIDE.md).
- Serialize UTF-8 directly to a buffer, stream or `PipeWriter`. Read XML from a span, stream or `PipeReader`.
- Choose XML 1.0 Fourth or Fifth Edition rules. Review [tested behavior and limits](docs/CONFORMANCE.md) before relying on a particular feature.
- Use [HTTP content extensions](src/System.Net.Http.Xml/README.md), [ASP.NET Core MVC formatters](src/System.Text.Xml.AspNetCore/README.md) or [CoreWCF SOAP operations](src/System.Text.Xml.CoreWCF/README.md).
- Add [Zstandard compression](src/System.Text.Xml.Compression/README.md) or [XML and JSON conversion](src/System.Text.Xml.Json/README.md) as separate packages.

## Quick Start

### 1. Define a contract and round-trip an order

[Reference the library](docs/GETTING-STARTED.md#1-reference-the-library) and put the following in `Program.cs`.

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

Reference the source generator as an analyzer and add `OrderContext.cs`.

```csharp
using System.Text.Xml.Serialization;

[XmlSerializable(typeof(Order))]
public sealed partial class OrderContext : XmlSerializerContext;
```

In `Program.cs`, pass the context to the serializer.

```csharp
string xml = Serializer.Serialize(order, OrderContext.Default);
Order? copy = Serializer.Deserialize<Order>(xml, OrderContext.Default);
```

### 3. Streaming with `PipeReader` / `PipeWriter`

Pass the writer for the outgoing message and the reader for the incoming message. The caller owns both pipes.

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
using CoreWCF;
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

On .NET 11.0.1 and .NET 10.0.8 (`50f1c0ac`, post-P22 SIMD qualification, 3-trial medians), source generation won **all 38/38 workloads in both throughput and managed allocation** on both runtimes:
- **`.NET 11.0.1`:** **3.21×** requests/s and **60.34% fewer managed bytes/request** (`0.397×`).
- **`.NET 10.0.8`:** **3.29×** requests/s and **58.25% fewer managed bytes/request** (`0.417×`).

We ran 3 full trials per workload with native XML, reflection and source generation on a Ryzen 9 5900X
running Linux x64 (AVX2). Results include the client and Kestrel server in the same process.
[See the full post-P22 evidence report (E2E, DOM, Core, and Cryptography)](docs/evidence/p22/p22-simd-qualification.md) or
[reproduce the pipeline comparison](docs/PERFORMANCE.md#reproducing-the-pipeline-comparison).

| Runtime | Mode | Fewer B/request | Higher req/s | B/request vs native | Rate vs native |
| --- | --- | ---: | ---: | ---: | ---: |
| .NET 11.0.1 | Reflection | 31/38 | 33/38 | 0.551× | 1.953× |
| .NET 11.0.1 | Source generation | 38/38 | 38/38 | 0.397× | 3.212× |
| .NET 10.0.8 | Reflection | 31/38 | 32/38 | 0.575× | 1.851× |
| .NET 10.0.8 | Source generation | 38/38 | 38/38 | 0.417× | 3.287× |

Counts compare 3-trial medians with the matching native XML control on commit `50f1c0ac`. Ratios are geometric means with equal weight per workload. For example, 0.40× allocation means 60% fewer managed bytes per request.

The table below groups the same post-P22 3-trial median source generation results by pipeline, including the healthcare cases.

| Pipeline | Cases | .NET 11 B/request | .NET 11 rate | .NET 10 B/request | .NET 10 rate |
| --- | ---: | ---: | ---: | ---: | ---: |
| ASP.NET Core MVC | 25 | -69.93% | 4.30× | -67.50% | 4.32× |
| CoreWCF SOAP 1.1 | 5 | -13.98% | 2.85× | -14.48% | 2.62× |
| CoreWCF SOAP 1.2 | 7 | -39.77% | 1.35× | -39.99% | 1.61× |
| FHIR HTTP client | 1 | -54.92% | 1.70× | -52.36% | 1.63× |

### Changes on the same workloads

Each cell shows **change in managed B/request / change in requests/s** between successive
builds on the original 38 inputs. Lower bytes and higher rates are improvements. The
combined build includes the first 47 PRs, followed by the CoreWCF reader, Task await
and streaming number changes.

| Runtime | Mode | Before #584 → #587 | #587 → P7/P12 | P7/P12 → combined | Combined → SOAP updates | SOAP updates → Task awaits | Task awaits → Streaming reads |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| .NET 11.0.1 | Reflection | -17.9% / +6.5% | +0.2% / -1.0% | -7.3% / -0.9% | +0.1% / -0.9% | -0.0% / -1.3% | -1.2% / +3.4% |
| .NET 11.0.1 | Source generation | -17.6% / +4.2% | -0.5% / +4.8% | +0.6% / -2.7% | -1.4% / -2.7% | +0.1% / +1.4% | -1.4% / +0.4% |
| .NET 10.0.8 | Reflection | -17.6% / +8.6% | +0.0% / -0.0% | -5.8% / -2.1% | -0.0% / -5.6% | +0.0% / +3.6% | -1.4% / +3.7% |
| .NET 10.0.8 | Source generation | -17.6% / +4.6% | +0.0% / +2.0% | +0.1% / +0.0% | -0.7% / -4.1% | +0.1% / +2.1% | -0.4% / +2.5% |

With source generation on the original 38 inputs, the .NET 10 comparison with the previous README (P9) was **-23.81% managed bytes and +18.01% requests/s**. Native XML moved -0.20% and +3.41% respectively. P9 is one historical run. The newer numbers use medians of three runs. There is no matching .NET 11 run for P9.

Compared with the build before #584, generated .NET 11 requests used **19.66% fewer bytes**
and throughput rose **5.29%**. Relative to #587 the changes were **−2.53% / +1.00%**.
Relative to P7/P12, allocation fell **2.04%** and throughput fell **3.58%**.
[See baseline comparisons and workload counts](docs/PERFORMANCE.md#changes-on-the-original-requests).

### Serializer microbenchmarks (`50f1c0ac`, post-P22 SIMD)

Cells show **mean ns/op / allocated B/op** for a 69-byte document using BenchmarkDotNet (`DefaultJob` on `.NET 10.0.8`; `InProcessEmitToolchain` on `.NET 11.0.1`) on the same post-P22 commit as the 3-trial pipeline results. These operations isolate the serializer from HTTP and SOAP transport costs.

| Runtime | Operation | Native | Reflection | Source generation |
| --- | --- | ---: | ---: | ---: |
| .NET 11.0.1 | Write to `byte[]` | 589.3 / 8,296 | 156.9 / 96 | 61.1 / 96 |
| .NET 11.0.1 | Write to borrowed `Stream` | 583.1 / 7,856 | 145.1 / 0 | 63.5 / 0 |
| .NET 11.0.1 | Write to `string` | 854.2 / 14,680 | 208.2 / 160 | 104.4 / 160 |
| .NET 11.0.1 | Read from `byte[]` | 1,436.3 / 4,376 | 331.5 / 72 | 250.7 / 72 |
| .NET 11.0.1 | Read from borrowed `Stream` | 1,498.3 / 4,288 | 303.1 / 72 | 260.2 / 72 |
| .NET 11.0.1 | Read from `string` | 1,920.0 / 12,192 | 365.0 / 72 | 309.7 / 72 |
| .NET 10.0.8 | Write to `byte[]` | 610.8 / 8,296 | 155.8 / 96 | 66.8 / 96 |
| .NET 10.0.8 | Write to borrowed `Stream` | 663.5 / 7,856 | 132.4 / 0 | 66.6 / 0 |
| .NET 10.0.8 | Write to `string` | 777.0 / 14,680 | 216.7 / 160 | 96.8 / 160 |
| .NET 10.0.8 | Read from `byte[]` | 1,561.3 / 4,368 | 299.6 / 72 | 243.5 / 72 |
| .NET 10.0.8 | Read from borrowed `Stream` | 1,526.8 / 4,280 | 311.2 / 72 | 255.6 / 72 |
| .NET 10.0.8 | Read from `string` | 1,600.1 / 12,184 | 352.4 / 72 | 300.1 / 72 |

### XML DOM, long text, and XML Cryptography (`2fd45ae0`, `.NET 11.0.1`)

Where XML processing dominates (without HTTP/SOAP framing overhead), P22's SIMD scanning, narrowing, and streaming security pipelines deliver larger gains — full `.NET 10` & `.NET 11` tables, process RSS, and streaming scratch methodology in [p22-simd-qualification.md](docs/evidence/p22/p22-simd-qualification.md) and [CRYPTOGRAPHY.md](docs/CRYPTOGRAPHY.md):

| Workload / Operation | Platform / Native | `System.Text.Xml` | Gain |
| --- | ---: | ---: | ---: |
| `LongTextBench` Plain Read / Write (BDN `ShortRun`) | `21.76 µs` / `90.65 KB` · `6.27 µs` / `35.62 KB` | **`1.50 µs` / `19.58 KB` · `1.50 µs` / `9.84 KB`** | **14.5× faster read · 4.19× faster write** |
| `XmlDomBench` 1 / 128 elements (`XmlDocument`) | `1,884 ns` / `5,720 B` · `66.59 µs` / `89,872 B` | **`800 ns` / `552 B` · `46.15 µs` / `15,792 B`** | **2.36× / 1.44× faster · 10.4× / 5.69× less alloc** |
| Streaming Exc-C14N + SHA-256 (`16.63 MiB` clinical XML) | `435.94 ms` · `674.16 MiB` (`953.3 MiB` RSS) | **`78.96 ms` · `2.81 KiB` (`0 Gen0`, `466.2 MiB` RSS)** | **5.52× faster · 245,285× less GC alloc · 2.04× lower RSS** |
| Enveloped XMLDSig Verify (`16.63 MiB` clinical XML) | `821.89 ms` · `906.90 MiB` (`948.4 MiB` RSS) | **`214.82 ms` · `18.78 KiB` (`0 Gen0`, `409.7 MiB` RSS)** | **3.83× faster · 49,446× less GC alloc · 2.31× lower RSS** |

### Kestrel, ASP.NET Core and CoreWCF SOAP (3-trial medians, `50f1c0ac`)

Each cell shows **requests/s / managed B per request** for the updated fixtures on post-P22 commit `50f1c0ac`, using the median of three runs per metric ([raw CSVs](docs/evidence/p22/p22-simd-qualification.md)). The label after × gives client concurrency. SOAP uses SOAP 1.1. SOAP12 uses SOAP 1.2 and WS-Addressing. FHIR `sync-50` includes client deserialization. All healthcare data are synthetic.

These runs use the original warmup counts. The healthcare inputs here include
[fixture changes](docs/PERFORMANCE.md#changes-on-the-original-requests), so use the
matched comparisons above to evaluate performance over time.

#### .NET 11.0.1

| Pipeline | Operation × concurrency | Native | Reflection | Source generation |
| --- | --- | ---: | ---: | ---: |
| MVC | `flat` POST ×1 | 4,995.2 / 38,259 | 14,020.5 / 6,602 | 17,733.9 / 6,786 |
| MVC | `flat` POST ×4 | 16,960.7 / 38,279 | 51,701.5 / 6,606 | 62,806.3 / 6,790 |
| MVC | `order-10` POST ×1 | 3,461.8 / 46,283 | 12,665.7 / 8,945 | 13,660.2 / 8,713 |
| MVC | `order-10` GET ×1 | 5,939.3 / 21,889 | 18,353.3 / 6,034 | 21,351.1 / 5,994 |
| MVC | `order-256` POST ×1 | 261.0 / 242,844 | 948.5 / 77,089 | 2,275.6 / 76,983 |
| MVC | `order-256` GET ×1 | 1,182.7 / 33,246 | 8,381.0 / 6,592 | 8,176.5 / 6,391 |
| MVC | `order-1mb` POST ×1 | 23.0 / 5,503,860 | 100.5 / 2,072,520 | 106.5 / 2,072,401 |
| MVC | `order-1mb` GET ×1 | 244.8 / 268,813 | 702.0 / 18,210 | 846.9 / 17,971 |
| MVC | `order-10mb` GET ×1 | 26.0 / 2,464,628 | 74.4 / 127,978 | 84.5 / 126,571 |
| MVC | `order-10mb` POST ×1 | 2.3 / 55,360,421 | 9.1 / 21,432,032 | 9.2 / 21,430,059 |
| CoreWCF | `flat` SOAP ×1 | 5,734.5 / 18,604 | 6,042.4 / 15,073 | 15,154.6 / 14,661 |
| CoreWCF | `flat` SOAP ×4 | 21,230.2 / 18,687 | 24,936.9 / 15,091 | 51,948.2 / 14,649 |
| CoreWCF | `order-10` SOAP ×1 | 4,085.3 / 25,444 | 5,060.4 / 23,732 | 11,458.8 / 21,500 |
| CoreWCF | `order-256` SOAP ×1 | 428.4 / 204,915 | 618.2 / 230,838 | 1,856.8 / 188,323 |
| CoreWCF | `order-1mb` SOAP ×1 | 34.3 / 10,177,818 | 46.2 / 11,019,701 | 82.4 / 9,992,235 |

<details>
<summary>All 23 healthcare cases on .NET 11.0.1</summary>

| Pipeline | Operation × concurrency | Native | Reflection | Source generation |
| --- | --- | ---: | ---: | ---: |
| TEFCA MVC | `iti55-pd` POST ×1 | 4,557.6 / 50,050 | 5,966.6 / 11,634 | 7,243.8 / 11,439 |
| TEFCA MVC | `iti38-50` POST ×1 | 980.5 / 49,347 | 301.7 / 53,996 | 3,294.0 / 10,491 |
| TEFCA MVC | `iti39-30k` POST ×1 | 2,024.3 / 39,711 | 5,669.5 / 90,189 | 8,512.7 / 7,524 |
| TEFCA MVC | `iti39-250k` POST ×1 | 379.9 / 40,924 | 2,254.4 / 682,941 | 4,592.5 / 12,024 |
| TEFCA MVC | `iti80-250k` POST ×1 | 355.5 / 3,016,583 | 3,270.9 / 273,887 | 3,440.8 / 270,719 |
| TEFCA CoreWCF | `iti55-pd` SOAP12 ×1 | 4,383.4 / 35,425 | 3,800.5 / 26,273 | 5,314.9 / 25,438 |
| TEFCA CoreWCF | `iti38-50` SOAP12 ×1 | 1,135.0 / 35,555 | 595.3 / 59,978 | 1,344.1 / 21,522 |
| TEFCA CoreWCF | `iti39-250k` SOAP12 ×1 | 2,091.3 / 558,842 | 2,178.0 / 545,230 | 2,242.2 / 545,124 |
| TEFCA CoreWCF | `iti80-250k` SOAP12 ×1 | 816.0 / 2,196,192 | 1,254.0 / 827,036 | 1,405.6 / 829,549 |
| Carequality MVC | `ccda-30k` POST ×1 | 1,009.7 / 150,851 | 2,105.9 / 84,484 | 2,313.3 / 84,129 |
| Carequality MVC | `ccda-250k` POST ×1 | 126.7 / 742,404 | 347.1 / 633,386 | 395.1 / 631,352 |
| Carequality MVC | `ccda-1.5mb` POST ×1 | 21.8 / 4,302,918 | 64.3 / 3,944,242 | 74.7 / 3,935,908 |
| Carequality MVC | `iti39-unwrap-ccda250k` POST ×1 | 248.7 / 1,250,372 | 483.2 / 891,745 | 583.9 / 871,823 |
| Carequality CoreWCF | `xua-iti55` SOAP12 ×1 | 2,479.1 / 119,122 | 2,306.2 / 54,055 | 3,174.1 / 54,840 |
| Carequality CoreWCF | `xua-iti38-50` SOAP12 ×1 | 910.0 / 118,480 | 640.6 / 88,515 | 1,212.1 / 51,403 |
| Carequality CoreWCF | `xua-iti39-ccda250k` SOAP12 ×1 | 1,106.5 / 642,643 | 1,165.8 / 571,218 | 2,006.0 / 577,980 |
| FHIR MVC | `bundle-50` GET ×1 | 756.9 / 29,437 | 1,385.5 / 10,798 | 5,324.9 / 7,938 |
| FHIR MVC | `bundle-500` GET ×1 | 88.7 / 52,099 | 161.0 / 43,447 | 739.8 / 19,261 |
| FHIR MVC | `bundle-5000` GET ×1 | 9.2 / 276,479 | 16.2 / 375,923 | 76.7 / 132,698 |
| FHIR MVC | `bundle-50` POST ×1 | 211.8 / 534,369 | 495.4 / 404,789 | 753.5 / 399,293 |
| FHIR MVC | `bundle-500` POST ×1 | 22.8 / 4,749,046 | 54.8 / 3,971,059 | 83.4 / 3,919,725 |
| FHIR MVC | `bundle-5000` POST ×1 | 2.1 / 46,934,644 | 4.7 / 39,674,356 | 6.4 / 39,174,304 |
| FHIR client | `sync-50` GET+DESER ×1 | 458.0 / 884,814 | 649.6 / 403,856 | 778.9 / 398,883 |

</details>

<details>
<summary>All 38 pipeline cases on .NET 10.0.8</summary>

| Pipeline | Operation × concurrency | Native | Reflection | Source generation |
| --- | --- | ---: | ---: | ---: |
| MVC | `flat` POST ×1 | 5,193.0 / 38,577 | 14,977.1 / 6,873 | 18,726.9 / 7,057 |
| MVC | `flat` POST ×4 | 18,152.4 / 38,589 | 49,707.8 / 6,878 | 63,474.8 / 7,057 |
| MVC | `order-10` POST ×1 | 3,748.6 / 46,566 | 10,714.6 / 9,217 | 13,954.3 / 8,987 |
| MVC | `order-10` GET ×1 | 6,075.0 / 22,041 | 19,479.2 / 6,225 | 22,856.9 / 6,185 |
| MVC | `order-256` POST ×1 | 302.5 / 242,017 | 873.5 / 77,498 | 2,183.6 / 77,293 |
| MVC | `order-256` GET ×1 | 1,413.2 / 32,378 | 9,154.8 / 6,899 | 9,058.2 / 6,711 |
| MVC | `order-1mb` POST ×1 | 24.2 / 5,515,837 | 99.7 / 2,080,349 | 104.3 / 2,078,621 |
| MVC | `order-1mb` GET ×1 | 239.6 / 269,668 | 729.5 / 26,027 | 980.4 / 25,603 |
| MVC | `order-10mb` GET ×1 | 25.9 / 2,477,785 | 74.5 / 205,339 | 96.1 / 203,457 |
| MVC | `order-10mb` POST ×1 | 2.4 / 55,367,728 | 9.0 / 21,508,958 | 9.5 / 21,510,880 |
| CoreWCF | `flat` SOAP ×1 | 5,760.0 / 18,741 | 7,687.5 / 15,157 | 17,267.4 / 14,648 |
| CoreWCF | `flat` SOAP ×4 | 19,277.9 / 18,684 | 29,732.7 / 15,177 | 54,968.6 / 14,691 |
| CoreWCF | `order-10` SOAP ×1 | 3,935.8 / 25,496 | 5,554.0 / 23,678 | 13,169.3 / 21,532 |
| CoreWCF | `order-256` SOAP ×1 | 629.2 / 206,724 | 515.6 / 231,862 | 1,834.6 / 189,360 |
| CoreWCF | `order-1mb` SOAP ×1 | 52.8 / 10,078,890 | 52.9 / 10,800,312 | 78.7 / 9,695,936 |
| TEFCA MVC | `iti55-pd` POST ×1 | 4,283.4 / 50,330 | 5,573.2 / 11,886 | 7,388.7 / 11,685 |
| TEFCA MVC | `iti38-50` POST ×1 | 1,026.3 / 49,216 | 264.4 / 54,898 | 3,341.6 / 11,259 |
| TEFCA MVC | `iti39-30k` POST ×1 | 2,034.8 / 39,128 | 5,663.0 / 90,512 | 8,235.4 / 7,779 |
| TEFCA MVC | `iti39-250k` POST ×1 | 386.2 / 40,636 | 2,233.4 / 682,624 | 4,496.7 / 11,167 |
| TEFCA MVC | `iti80-250k` POST ×1 | 521.3 / 3,016,119 | 3,621.6 / 273,768 | 3,702.8 / 269,758 |
| TEFCA CoreWCF | `iti55-pd` SOAP12 ×1 | 4,226.1 / 35,438 | 3,733.8 / 26,399 | 5,468.6 / 25,332 |
| TEFCA CoreWCF | `iti38-50` SOAP12 ×1 | 1,165.9 / 35,465 | 615.4 / 59,898 | 1,270.0 / 21,227 |
| TEFCA CoreWCF | `iti39-250k` SOAP12 ×1 | 2,244.0 / 560,390 | 2,512.1 / 545,015 | 2,445.8 / 544,807 |
| TEFCA CoreWCF | `iti80-250k` SOAP12 ×1 | 376.5 / 2,201,797 | 537.4 / 828,890 | 1,432.7 / 825,023 |
| Carequality MVC | `ccda-30k` POST ×1 | 1,042.4 / 150,668 | 1,853.6 / 84,854 | 2,337.0 / 84,472 |
| Carequality MVC | `ccda-250k` POST ×1 | 125.3 / 742,174 | 341.4 / 635,097 | 395.9 / 632,028 |
| Carequality MVC | `ccda-1.5mb` POST ×1 | 21.5 / 4,300,301 | 63.8 / 3,953,589 | 77.4 / 3,935,520 |
| Carequality MVC | `iti39-unwrap-ccda250k` POST ×1 | 239.4 / 1,249,734 | 497.4 / 893,085 | 615.9 / 871,988 |
| Carequality CoreWCF | `xua-iti55` SOAP12 ×1 | 3,252.3 / 119,143 | 2,575.0 / 54,087 | 4,168.3 / 54,777 |
| Carequality CoreWCF | `xua-iti38-50` SOAP12 ×1 | 1,073.8 / 118,377 | 673.0 / 88,368 | 2,003.4 / 51,599 |
| Carequality CoreWCF | `xua-iti39-ccda250k` SOAP12 ×1 | 1,224.1 / 645,089 | 1,559.3 / 576,277 | 2,461.8 / 579,131 |
| FHIR MVC | `bundle-50` GET ×1 | 745.2 / 28,703 | 1,232.0 / 11,690 | 5,851.9 / 8,655 |
| FHIR MVC | `bundle-500` GET ×1 | 86.4 / 53,542 | 139.0 / 52,969 | 868.3 / 27,102 |
| FHIR MVC | `bundle-5000` GET ×1 | 8.9 / 295,162 | 14.0 / 464,430 | 94.1 / 212,332 |
| FHIR MVC | `bundle-50` POST ×1 | 208.4 / 533,478 | 466.6 / 408,361 | 666.5 / 402,476 |
| FHIR MVC | `bundle-500` POST ×1 | 23.0 / 4,749,545 | 52.0 / 4,004,230 | 83.3 / 3,951,403 |
| FHIR MVC | `bundle-5000` POST ×1 | 2.1 / 46,943,575 | 4.4 / 40,008,571 | 6.4 / 39,487,873 |
| FHIR client | `sync-50` GET+DESER ×1 | 445.8 / 842,674 | 626.8 / 406,330 | 725.2 / 401,442 |

</details>

On .NET 11.0.1, sending the 1 MiB order through CoreWCF still allocated 9.53 MiB
per round trip with source generation and 9.71 MiB with native XML. In a separate
[transport experiment](docs/PERFORMANCE.md#corewcf-transport-buffers), a larger
server pool cut allocation by 44.97% on that order. The tradeoff depends on message
size and available memory. The library keeps the existing defaults.

[HTTP encoding costs](docs/PERFORMANCE.md#http-encoding-costs) · [Directory compression](docs/PERFORMANCE.md#directory-compression-over-kestrel) · [FHIR conversion](docs/PERFORMANCE.md#fhir-r4-directory-conversion-over-kestrel)

## Capabilities at a Glance

The [feature map](docs/FEATURES.md) lists the supported contracts and limitations.
The [token APIs](docs/UTF8-TOKENS.md) and synthetic healthcare exchanges have their
own test coverage. [Conformance results](docs/CONFORMANCE.md) and
[deployment checks](docs/ENGINEERING.md) are specific to the workloads exercised.

## Packages

| Package | Targets | Purpose |
| --- | --- | --- |
| [System.Text.Xml](docs/GETTING-STARTED.md) | `net10.0`, `net11.0` | Synchronous and asynchronous XML serialization |
| [System.Text.Xml.SourceGeneration](docs/GETTING-STARTED.md#5-source-generation-optional) | `net10.0` analyzer | Generate serializer metadata and code at build time |
| [System.Net.Http.Xml](src/System.Net.Http.Xml/README.md) | `net10.0`, `net11.0` | XML content and HTTP client extensions |
| [System.Text.Xml.AspNetCore](src/System.Text.Xml.AspNetCore/README.md) | `net10.0`, `net11.0` | MVC input and output formatters |
| [System.Text.Xml.CoreWCF](src/System.Text.Xml.CoreWCF/README.md) | `net10.0`, `net11.0` | Opt-in SOAP 1.1 and 1.2 operation formatter |
| [System.Text.Xml.Cryptography](src/System.Text.Xml.Cryptography/README.md) | `net10.0`, `net11.0` | Streaming Exc-C14N, XMLDSig 1.1, and XML Encryption 1.1 |
| [System.Text.Xml.CoreWCF.Security](src/System.Text.Xml.CoreWCF.Security/README.md) | `net10.0`, `net11.0` | IHE XUA SAML 2.0, WS-Security 1.1.1, and SwA/MTOM SOAP middleware |
| [System.Text.Xml.Compression](src/System.Text.Xml.Compression/README.md) | `net11.0` | Zstandard pipe adapters and compressed entry frames |
| [System.Text.Xml.Json](src/System.Text.Xml.Json/README.md) | `net10.0` | Bounded XML and JSON conversion |
| [System.Text.Xml.Json.AspNetCore](src/System.Text.Xml.Json.AspNetCore/README.md) | `net10.0` | HTTP bridge for FHIR R4 directory messages |

## Documentation

- [Getting Started](docs/GETTING-STARTED.md) — contracts, options, and source generation walkthrough
- [Feature Guide](docs/FEATURE-GUIDE.md) — collections, namespaces, null/nil handling, layout, and scalars
- [Feature Map](docs/FEATURES.md) — `System.Text.Json` → `System.Text.Xml` contract support and limitations
- [UTF-8 Token APIs](docs/UTF8-TOKENS.md) — low-level `Utf8XmlWriter` and `Utf8XmlReader`
- [Performance](docs/PERFORMANCE.md) — BenchmarkDotNet and E2E ASP.NET Core / CoreWCF baselines
- [Conformance](docs/CONFORMANCE.md) — XML 1.0 Fourth & Fifth Edition conformance and W3C corpus policy
- [Contributing](CONTRIBUTING.md) · [Security](SECURITY.md) · [Changelog](CHANGELOG.md) · [Third-Party Notices](THIRD-PARTY-NOTICES.md)

## Build & Test

`global.json` pins SDK `11.0.101` for `System.Text.Xml.slnx` (building and testing both `net10.0` and `net11.0`):

```sh
dotnet test tests/System.Text.Xml.Conformance.Tests/System.Text.Xml.Conformance.Tests.csproj -c Release
dotnet test tests/System.Text.Xml.Integration.Tests/System.Text.Xml.Integration.Tests.csproj -c Release
dotnet test tests/System.Text.Xml.AspNetCore.Tests/System.Text.Xml.AspNetCore.Tests.csproj -c Release
dotnet test tests/System.Text.Xml.Tests/System.Text.Xml.Tests.csproj -c Release --filter "Category!=Corpus"
dotnet build System.Text.Xml.slnx -c Release
```

For full W3C 20130923 corpus testing locally (or CoreWCF `net10.0;net11.0` testing), see [CONTRIBUTING.md](CONTRIBUTING.md).

## License

Licensed under the [MIT License](LICENSE). See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for third-party attributions.
