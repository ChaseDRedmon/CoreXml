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

On .NET 11.0.1 (`2fd45ae0`, post-P22 SIMD qualification), source generation allocated **60.34% fewer managed bytes per request**
than native XML across 38 workloads and handled **3.28× as many requests per second**, winning **38/38** workloads in both throughput and managed allocation.

We ran each workload with native XML, reflection and source generation on a Ryzen 9 5900X
running Linux x64 (AVX2). Results include the client and Kestrel server in the same process.
[See the full post-P22 evidence report (E2E, DOM, Core, and Cryptography)](docs/evidence/p22/p22-simd-qualification.md) or
[reproduce the pipeline comparison](docs/PERFORMANCE.md#reproducing-the-pipeline-comparison).

| Runtime | Mode | Fewer B/request | Higher req/s | B/request vs native | Rate vs native |
| --- | --- | ---: | ---: | ---: | ---: |
| .NET 11.0.1 | Reflection | 31/38 | 33/38 | 0.552× | 1.966× |
| .NET 11.0.1 | Source generation | 38/38 | 38/38 | 0.397× | 3.282× |
| .NET 10.0.8 | Reflection | 31/38 | 33/38 | 0.575× | 1.865× |
| .NET 10.0.8 | Source generation | 38/38 | 36/38 | 0.417× | 3.111× |

Counts compare observed rates and managed allocations with the matching native XML control on commit `2fd45ae0`. Ratios are geometric means with equal weight per workload. For example, 0.40× allocation means 60% fewer managed bytes per request. On `.NET 10.0.8`, the two slower single-trial cases were warmup-sensitive TEFCA SOAP 1.2 queries ([warmup sensitivity notes](docs/PERFORMANCE.md#checking-http-warmup-sensitivity)).

The table below groups the same post-P22 source generation results by pipeline, including the healthcare cases.

| Pipeline | Cases | .NET 11 B/request | .NET 11 rate | .NET 10 B/request | .NET 10 rate |
| --- | ---: | ---: | ---: | ---: | ---: |
| ASP.NET Core MVC | 25 | -69.94% | 4.38× | -67.53% | 4.33× |
| CoreWCF SOAP 1.1 | 5 | -14.20% | 3.04× | -14.15% | 2.84× |
| CoreWCF SOAP 1.2 | 7 | -39.54% | 1.37× | -39.92% | 1.13× |
| FHIR HTTP client | 1 | -55.55% | 1.64× | -52.83% | 1.59× |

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

### Serializer microbenchmarks (baseline `42e0f4a`)

Cells show **mean ns/op / allocated B/op** for a 69-byte document, using
[BenchmarkDotNet `DefaultJob`](benchmarks/System.Text.Xml.Benchmarks/README.md)
on the earlier pre-P22 baseline revision (`42e0f4a`). For post-P22 (`2fd45ae0`) DOM (`XmlDomBench`), `LongTextBench`, token, and core serializer probes, see [docs/evidence/p22/p22-simd-qualification.md](docs/evidence/p22/p22-simd-qualification.md). These operations isolate
the serializer from HTTP and SOAP transport costs.

| Runtime | Operation | Native | Reflection | Source generation |
| --- | --- | ---: | ---: | ---: |
| .NET 11.0.1 | Write to `byte[]` | 582.6 / 8,296 | 159.1 / 96 | 80.0 / 96 |
| .NET 11.0.1 | Write to borrowed `Stream` | 570.8 / 7,856 | 171.6 / 0 | 81.3 / 0 |
| .NET 11.0.1 | Read from `byte[]` | 1,512.1 / 4,376 | 323.6 / 72 | 283.3 / 72 |
| .NET 11.0.1 | Read from borrowed `Stream` | 1,546.2 / 4,288 | 343.7 / 72 | 285.4 / 72 |
| .NET 10.0.8 | Write to `byte[]` | 610.4 / 8,296 | 157.8 / 96 | 87.0 / 96 |
| .NET 10.0.8 | Write to borrowed `Stream` | 591.4 / 7,856 | 153.6 / 0 | 75.5 / 0 |
| .NET 10.0.8 | Read from `byte[]` | 1,539.0 / 4,368 | 312.1 / 72 | 269.9 / 72 |
| .NET 10.0.8 | Read from borrowed `Stream` | 1,592.1 / 4,280 | 329.8 / 72 | 285.0 / 72 |

### Kestrel, ASP.NET Core and CoreWCF SOAP (3-run median baseline `42e0f4a`)

Each cell shows **requests/s / managed B per request** for the updated fixtures on the pre-P22 3-run median baseline (`42e0f4a`; see [docs/evidence/p22/p22-simd-qualification.md](docs/evidence/p22/p22-simd-qualification.md) for the raw post-P22 `2fd45ae0` CSVs underlying the headline summary tables above). The label after × gives client concurrency. SOAP uses SOAP 1.1. SOAP12 uses SOAP 1.2 and WS-Addressing. FHIR `sync-50` includes client deserialization. All healthcare data are synthetic.

These runs use the original warmup counts. The healthcare inputs here include
[fixture changes](docs/PERFORMANCE.md#changes-on-the-original-requests), so use the
matched comparisons above to evaluate performance over time.

#### .NET 11.0.1

| Pipeline | Operation × concurrency | Native | Reflection | Source generation |
| --- | --- | ---: | ---: | ---: |
| MVC | `flat` POST ×1 | 5,484.2 / 38,249 | 14,127.9 / 6,609 | 18,278.3 / 6,793 |
| MVC | `flat` POST ×4 | 17,644.0 / 38,294 | 53,605.4 / 6,614 | 62,867.9 / 6,794 |
| MVC | `order-10` POST ×1 | 3,412.7 / 46,283 | 13,392.5 / 8,953 | 14,301.4 / 8,722 |
| MVC | `order-10` GET ×1 | 6,116.7 / 21,889 | 17,279.5 / 6,042 | 22,294.9 / 6,002 |
| MVC | `order-256` POST ×1 | 267.3 / 242,900 | 910.1 / 77,173 | 2,293.7 / 76,923 |
| MVC | `order-256` GET ×1 | 1,220.8 / 33,235 | 6,506.6 / 6,669 | 9,116.3 / 6,390 |
| MVC | `order-1mb` POST ×1 | 22.0 / 5,504,411 | 91.3 / 2,074,202 | 105.9 / 2,073,478 |
| MVC | `order-1mb` GET ×1 | 250.6 / 269,187 | 693.9 / 18,306 | 759.1 / 18,082 |
| MVC | `order-10mb` GET ×1 | 26.5 / 2,462,162 | 71.3 / 128,206 | 83.4 / 127,082 |
| MVC | `order-10mb` POST ×1 | 2.3 / 55,359,779 | 8.9 / 21,432,094 | 9.5 / 21,438,731 |
| CoreWCF | `flat` SOAP ×1 | 5,798.0 / 18,596 | 5,772.6 / 14,849 | 14,570.9 / 14,656 |
| CoreWCF | `flat` SOAP ×4 | 21,611.6 / 18,690 | 24,481.9 / 14,914 | 46,266.3 / 14,690 |
| CoreWCF | `order-10` SOAP ×1 | 4,456.0 / 25,431 | 5,812.6 / 22,581 | 9,743.9 / 21,434 |
| CoreWCF | `order-256` SOAP ×1 | 421.5 / 207,791 | 1,241.2 / 212,027 | 1,913.2 / 189,725 |
| CoreWCF | `order-1mb` SOAP ×1 | 36.9 / 10,083,232 | 34.0 / 10,648,728 | 82.5 / 9,984,296 |

<details>
<summary>All 23 healthcare cases on .NET 11.0.1</summary>

| Pipeline | Operation × concurrency | Native | Reflection | Source generation |
| --- | --- | ---: | ---: | ---: |
| TEFCA MVC | `iti55-pd` POST ×1 | 4,738.6 / 50,050 | 5,815.0 / 11,650 | 6,995.6 / 11,434 |
| TEFCA MVC | `iti38-50` POST ×1 | 1,038.1 / 49,292 | 298.2 / 54,020 | 3,317.0 / 10,504 |
| TEFCA MVC | `iti39-30k` POST ×1 | 2,059.3 / 39,699 | 5,558.3 / 90,181 | 8,277.7 / 7,524 |
| TEFCA MVC | `iti39-250k` POST ×1 | 393.9 / 40,863 | 2,334.6 / 682,093 | 4,678.6 / 11,941 |
| TEFCA MVC | `iti80-250k` POST ×1 | 616.7 / 3,016,584 | 3,588.9 / 273,511 | 3,864.1 / 270,733 |
| TEFCA CoreWCF | `iti55-pd` SOAP12 ×1 | 4,352.3 / 36,348 | 4,508.1 / 25,499 | 5,180.5 / 25,391 |
| TEFCA CoreWCF | `iti38-50` SOAP12 ×1 | 1,173.0 / 35,050 | 649.0 / 60,141 | 713.7 / 21,525 |
| TEFCA CoreWCF | `iti39-250k` SOAP12 ×1 | 2,271.2 / 557,045 | 2,500.0 / 545,192 | 2,275.2 / 544,991 |
| TEFCA CoreWCF | `iti80-250k` SOAP12 ×1 | 433.3 / 2,207,388 | 521.6 / 833,119 | 1,311.4 / 830,323 |
| Carequality MVC | `ccda-30k` POST ×1 | 1,018.3 / 151,084 | 2,143.6 / 84,516 | 2,350.0 / 84,170 |
| Carequality MVC | `ccda-250k` POST ×1 | 123.7 / 742,384 | 356.7 / 633,416 | 383.9 / 631,306 |
| Carequality MVC | `ccda-1.5mb` POST ×1 | 21.5 / 4,300,484 | 65.2 / 3,945,379 | 68.9 / 3,937,302 |
| Carequality MVC | `iti39-unwrap-ccda250k` POST ×1 | 248.9 / 1,250,178 | 299.1 / 887,540 | 540.6 / 871,988 |
| Carequality CoreWCF | `xua-iti55` SOAP12 ×1 | 3,317.8 / 119,194 | 3,258.0 / 53,315 | 3,341.5 / 54,705 |
| Carequality CoreWCF | `xua-iti38-50` SOAP12 ×1 | 1,023.5 / 118,472 | 746.2 / 88,188 | 1,711.7 / 51,314 |
| Carequality CoreWCF | `xua-iti39-ccda250k` SOAP12 ×1 | 1,280.1 / 642,980 | 2,130.1 / 571,212 | 2,545.4 / 575,288 |
| FHIR MVC | `bundle-50` GET ×1 | 759.4 / 29,378 | 1,323.3 / 10,633 | 5,067.8 / 7,995 |
| FHIR MVC | `bundle-500` GET ×1 | 91.0 / 52,243 | 155.0 / 43,447 | 725.8 / 19,471 |
| FHIR MVC | `bundle-5000` GET ×1 | 9.3 / 275,956 | 15.8 / 372,170 | 76.5 / 133,093 |
| FHIR MVC | `bundle-50` POST ×1 | 211.3 / 534,434 | 510.6 / 404,801 | 788.9 / 399,446 |
| FHIR MVC | `bundle-500` POST ×1 | 23.0 / 4,749,085 | 57.0 / 3,970,778 | 88.1 / 3,920,143 |
| FHIR MVC | `bundle-5000` POST ×1 | 2.1 / 46,929,611 | 4.8 / 39,677,416 | 6.7 / 39,173,692 |
| FHIR client | `sync-50` GET+DESER ×1 | 467.7 / 890,244 | 703.0 / 403,771 | 817.4 / 398,879 |

</details>

<details>
<summary>All 38 pipeline cases on .NET 10.0.8</summary>

| Pipeline | Operation × concurrency | Native | Reflection | Source generation |
| --- | --- | ---: | ---: | ---: |
| MVC | `flat` POST ×1 | 4,946.6 / 38,596 | 14,617.1 / 6,890 | 18,848.2 / 7,057 |
| MVC | `flat` POST ×4 | 17,865.0 / 38,545 | 50,522.0 / 6,881 | 66,820.6 / 7,057 |
| MVC | `order-10` POST ×1 | 3,732.4 / 46,564 | 11,400.3 / 9,217 | 15,166.1 / 8,987 |
| MVC | `order-10` GET ×1 | 5,994.7 / 22,041 | 19,751.8 / 6,226 | 24,695.6 / 6,185 |
| MVC | `order-256` POST ×1 | 302.1 / 241,915 | 953.0 / 77,553 | 2,333.8 / 77,321 |
| MVC | `order-256` GET ×1 | 1,525.1 / 32,395 | 9,304.9 / 6,881 | 8,416.5 / 6,840 |
| MVC | `order-1mb` POST ×1 | 23.7 / 5,504,882 | 100.4 / 2,081,742 | 111.6 / 2,079,675 |
| MVC | `order-1mb` GET ×1 | 247.5 / 270,169 | 716.2 / 26,073 | 804.4 / 25,719 |
| MVC | `order-10mb` GET ×1 | 25.7 / 2,478,019 | 75.1 / 205,909 | 83.7 / 204,494 |
| MVC | `order-10mb` POST ×1 | 2.3 / 55,368,058 | 9.2 / 21,509,096 | 9.6 / 21,510,488 |
| CoreWCF | `flat` SOAP ×1 | 5,942.3 / 18,620 | 7,667.7 / 14,907 | 18,399.8 / 14,645 |
| CoreWCF | `flat` SOAP ×4 | 19,530.8 / 18,715 | 30,648.4 / 14,997 | 57,221.4 / 14,770 |
| CoreWCF | `order-10` SOAP ×1 | 4,217.3 / 25,553 | 6,734.7 / 22,628 | 13,188.9 / 21,484 |
| CoreWCF | `order-256` SOAP ×1 | 573.8 / 204,643 | 1,164.6 / 211,265 | 1,930.3 / 188,879 |
| CoreWCF | `order-1mb` SOAP ×1 | 41.2 / 9,982,220 | 52.7 / 10,356,287 | 80.9 / 9,674,478 |
| TEFCA MVC | `iti55-pd` POST ×1 | 4,699.6 / 50,304 | 5,578.3 / 11,886 | 7,448.6 / 11,682 |
| TEFCA MVC | `iti38-50` POST ×1 | 1,059.8 / 48,700 | 251.4 / 54,906 | 3,512.7 / 11,254 |
| TEFCA MVC | `iti39-30k` POST ×1 | 2,047.0 / 39,131 | 5,479.1 / 90,483 | 8,413.4 / 7,786 |
| TEFCA MVC | `iti39-250k` POST ×1 | 387.6 / 41,107 | 2,333.8 / 681,438 | 4,551.6 / 14,597 |
| TEFCA MVC | `iti80-250k` POST ×1 | 535.5 / 3,016,117 | 3,309.5 / 274,625 | 3,548.0 / 269,971 |
| TEFCA CoreWCF | `iti55-pd` SOAP12 ×1 | 4,473.0 / 35,490 | 4,679.9 / 25,684 | 5,191.7 / 25,571 |
| TEFCA CoreWCF | `iti38-50` SOAP12 ×1 | 1,151.5 / 34,937 | 637.6 / 60,078 | 1,246.2 / 21,271 |
| TEFCA CoreWCF | `iti39-250k` SOAP12 ×1 | 2,293.9 / 558,720 | 2,551.3 / 545,071 | 2,435.1 / 544,873 |
| TEFCA CoreWCF | `iti80-250k` SOAP12 ×1 | 372.6 / 2,209,229 | 514.3 / 828,633 | 1,376.8 / 829,495 |
| Carequality MVC | `ccda-30k` POST ×1 | 1,051.2 / 150,668 | 1,958.2 / 84,828 | 2,323.2 / 84,483 |
| Carequality MVC | `ccda-250k` POST ×1 | 126.8 / 742,503 | 356.2 / 635,138 | 394.1 / 632,002 |
| Carequality MVC | `ccda-1.5mb` POST ×1 | 21.7 / 4,303,182 | 64.5 / 3,955,013 | 74.5 / 3,935,228 |
| Carequality MVC | `iti39-unwrap-ccda250k` POST ×1 | 247.0 / 1,249,742 | 299.1 / 889,568 | 558.7 / 872,069 |
| Carequality CoreWCF | `xua-iti55` SOAP12 ×1 | 3,269.0 / 119,087 | 3,125.4 / 53,293 | 4,487.2 / 54,740 |
| Carequality CoreWCF | `xua-iti38-50` SOAP12 ×1 | 1,081.1 / 118,173 | 770.1 / 88,396 | 1,931.8 / 51,811 |
| Carequality CoreWCF | `xua-iti39-ccda250k` SOAP12 ×1 | 1,248.3 / 648,965 | 2,294.9 / 578,367 | 2,471.7 / 583,354 |
| FHIR MVC | `bundle-50` GET ×1 | 759.0 / 28,586 | 1,173.3 / 11,711 | 5,478.9 / 8,795 |
| FHIR MVC | `bundle-500` GET ×1 | 88.0 / 53,317 | 129.4 / 52,677 | 781.7 / 27,404 |
| FHIR MVC | `bundle-5000` GET ×1 | 8.9 / 296,129 | 13.3 / 465,767 | 82.0 / 212,670 |
| FHIR MVC | `bundle-50` POST ×1 | 213.6 / 533,414 | 474.6 / 408,359 | 771.8 / 402,649 |
| FHIR MVC | `bundle-500` POST ×1 | 23.0 / 4,747,507 | 52.2 / 4,003,361 | 84.9 / 3,951,344 |
| FHIR MVC | `bundle-5000` POST ×1 | 2.1 / 46,944,384 | 4.5 / 40,004,733 | 6.5 / 39,490,639 |
| FHIR client | `sync-50` GET+DESER ×1 | 456.1 / 835,697 | 678.2 / 406,422 | 751.3 / 401,419 |

</details>

On .NET 11.0.1, sending the 1 MiB order through CoreWCF still allocated 9.52 MiB
per round trip with source generation and 9.62 MiB with native XML. In a separate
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
