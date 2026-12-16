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

Across 38 workloads on .NET 11.0.1, source generation used **62.12% fewer managed bytes
per request** than native XML and handled **2.66× as many requests per second**.
It allocated less on 38 workloads and ran faster on 35.

In the [paired comparison with `64c98c8`](docs/PERFORMANCE.md#comparing-the-xml-processing-changes),
source generation on .NET 11 changed by **+0.26% in managed bytes per request**
and **+2.34% in requests per second**. The native XML ratios already
include earlier improvements.

The client and Kestrel server shared a process on a Ryzen 9 5900X running
Linux x64. We added a two-second minimum to the warmup counts used
in the [earlier README](https://github.com/ChaseDRedmon/System.Text.Xml/blob/64c98c8164bcd4dd5fc103ddf0e0f1b85cf4e488/README.md#measured-performance).
[See the method and run the benchmarks](docs/PERFORMANCE.md#reproducing-the-pipeline-comparison).

| Runtime | Mode | Fewer B/request | Higher req/s | B/request vs native | Rate vs native |
| --- | --- | ---: | ---: | ---: | ---: |
| .NET 11.0.1 | Reflection | 31/38 | 31/38 | 0.535× | 1.911× |
| .NET 11.0.1 | Source generation | 38/38 | 35/38 | 0.379× | 2.661× |
| .NET 10.0.8 | Reflection | 30/38 | 31/38 | 0.574× | 1.830× |
| .NET 10.0.8 | Source generation | 38/38 | 35/38 | 0.418× | 2.682× |

Counts compare each mode's median with the native XML median. Ratios are geometric
means with equal weight per workload. An allocation ratio of 0.40× means 60% fewer managed bytes.

The following groups include the healthcare cases. Each compares source generation with native XML.

| Pipeline | Cases | .NET 11 B/request | .NET 11 rate | .NET 10 B/request | .NET 10 rate |
| --- | ---: | ---: | ---: | ---: | ---: |
| ASP.NET Core MVC | 25 | −72.12% | 3.74× | −67.50% | 3.82× |
| CoreWCF SOAP 1.1 | 5 | −14.04% | 1.47× | −14.24% | 1.28× |
| CoreWCF SOAP 1.2 | 7 | −39.97% | 1.29× | −40.02% | 1.37× |
| FHIR HTTP client | 1 | −46.44% | 1.70× | −50.81% | 1.73× |

### Earlier milestones on the original requests

These earlier runs end at [#664](https://github.com/ChaseDRedmon/System.Text.Xml/pull/664). Each cell shows **change in managed B/request / change in requests/s** between successive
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

### Serializer microbenchmarks

The [BenchmarkDotNet `DefaultJob`](benchmarks/System.Text.Xml.Benchmarks/README.md)
results below compare `64c98c8` with the updated library, excluding HTTP and SOAP
transport. Times are observed means. The 69-byte tests use source generation.
Native control drift exceeded 5% on both runtimes. See the
[three slower reads and the separate four-pair results](docs/PERFORMANCE.md#comparing-the-xml-processing-changes).

| Runtime | Operation | XML bytes | Prior ns/op | New ns/op | Prior B/op | New B/op |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| .NET 11.0.1 | Write to `byte[]` | 69 | 79.3 | 68.0 | 96 | 96 |
| .NET 11.0.1 | Read from `byte[]` | 69 | 286.8 | 263.0 | 72 | 72 |
| .NET 11.0.1 | Async text read | 22,017 | 638,726.3 | 89,668.4 | 137,418 | 26,896 |
| .NET 11.0.1 | Async text write | 27,542 | 51,731.8 | 23,669.0 | 928 | 840 |
| .NET 10.0.8 | Write to `byte[]` | 69 | 81.1 | 67.9 | 96 | 96 |
| .NET 10.0.8 | Read from `byte[]` | 69 | 272.1 | 265.6 | 72 | 72 |
| .NET 10.0.8 | Async text read | 22,017 | 1,519,818.2 | 95,166.0 | 137,579 | 27,040 |
| .NET 10.0.8 | Async text write | 27,542 | 47,598.3 | 21,681.0 | 1,000 | 912 |

<details>
<summary>Earlier native, reflection and source generation results, including borrowed streams</summary>

These [previous measurements](https://github.com/ChaseDRedmon/System.Text.Xml/blob/64c98c8164bcd4dd5fc103ddf0e0f1b85cf4e488/README.md#serializer-microbenchmarks)
show **mean ns/op / allocated B/op** for a 69-byte document.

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

</details>

### Kestrel, ASP.NET Core and CoreWCF SOAP

Each cell shows **requests/s / managed B per request** using the median of four runs
per metric. The number after × gives client concurrency. SOAP uses SOAP 1.1.
SOAP12 uses SOAP 1.2 and WS-Addressing. FHIR `sync-50` includes client deserialization.
All healthcare data are synthetic.

#### .NET 11.0.1

| Pipeline | Operation × concurrency | Native | Reflection | Source generation |
| --- | --- | ---: | ---: | ---: |
| MVC | `flat` POST ×1 | 5,167.9 / 38,249 | 21,687.0 / 6,602 | 21,721.8 / 6,786 |
| MVC | `flat` POST ×4 | 19,559.7 / 38,241 | 69,751.9 / 6,601 | 66,011.4 / 6,785 |
| MVC | `order-10` POST ×1 | 10,593.6 / 46,128 | 18,470.7 / 8,946 | 19,538.4 / 8,718 |
| MVC | `order-10` GET ×1 | 22,555.5 / 21,762 | 24,182.5 / 6,036 | 25,469.9 / 5,994 |
| MVC | `order-256` POST ×1 | 571.0 / 242,651 | 2,509.1 / 76,928 | 2,729.8 / 76,682 |
| MVC | `order-256` GET ×1 | 3,940.6 / 33,059 | 10,343.6 / 6,374 | 12,604.0 / 6,236 |
| MVC | `order-1mb` POST ×1 | 24.1 / 5,503,547 | 107.2 / 2,065,886 | 115.5 / 2,065,964 |
| MVC | `order-1mb` GET ×1 | 256.4 / 266,078 | 771.5 / 11,723 | 848.6 / 13,182 |
| MVC | `order-10mb` GET ×1 | 26.7 / 2,451,632 | 85.5 / 62,146 | 93.9 / 59,698 |
| MVC | `order-10mb` POST ×1 | 2.3 / 55,347,904 | 9.6 / 21,373,938 | 10.0 / 21,362,977 |
| CoreWCF | `flat` SOAP ×1 | 5,046.8 / 18,562 | 17,052.0 / 14,796 | 17,134.7 / 14,593 |
| CoreWCF | `flat` SOAP ×4 | 19,909.5 / 18,562 | 45,355.1 / 14,819 | 48,801.0 / 14,602 |
| CoreWCF | `order-10` SOAP ×1 | 12,843.0 / 25,302 | 11,995.5 / 22,441 | 12,607.4 / 21,318 |
| CoreWCF | `order-256` SOAP ×1 | 2,324.8 / 266,506 | 1,997.6 / 272,876 | 2,100.0 / 250,003 |
| CoreWCF | `order-1mb` SOAP ×1 | 93.3 / 9,687,187 | 76.5 / 9,966,771 | 85.6 / 9,300,947 |

<details>
<summary>All 23 healthcare cases on .NET 11.0.1</summary>

| Pipeline | Operation × concurrency | Native | Reflection | Source generation |
| --- | --- | ---: | ---: | ---: |
| TEFCA MVC | `iti55-pd` POST ×1 | 5,531.8 / 50,034 | 12,936.4 / 11,562 | 14,212.4 / 11,363 |
| TEFCA MVC | `iti38-50` POST ×1 | 1,226.1 / 48,948 | 661.8 / 53,868 | 5,454.6 / 10,858 |
| TEFCA MVC | `iti39-30k` POST ×1 | 4,518.9 / 39,673 | 9,347.0 / 90,206 | 15,719.0 / 7,452 |
| TEFCA MVC | `iti39-250k` POST ×1 | 1,232.3 / 40,725 | 2,954.2 / 684,867 | 6,303.6 / 11,858 |
| TEFCA MVC | `iti80-250k` POST ×1 | 830.0 / 3,016,810 | 4,022.1 / 272,670 | 4,570.7 / 270,330 |
| TEFCA CoreWCF | `iti55-pd` SOAP12 ×1 | 8,208.0 / 35,191 | 8,005.1 / 25,314 | 8,347.4 / 25,120 |
| TEFCA CoreWCF | `iti38-50` SOAP12 ×1 | 1,697.3 / 35,044 | 1,130.3 / 60,190 | 2,461.2 / 21,346 |
| TEFCA CoreWCF | `iti39-250k` SOAP12 ×1 | 2,900.5 / 557,927 | 2,985.8 / 544,310 | 3,203.4 / 544,098 |
| TEFCA CoreWCF | `iti80-250k` SOAP12 ×1 | 978.5 / 2,189,805 | 1,482.0 / 814,796 | 1,651.5 / 816,566 |
| Carequality MVC | `ccda-30k` POST ×1 | 1,081.8 / 151,088 | 2,253.5 / 84,448 | 2,748.8 / 83,915 |
| Carequality MVC | `ccda-250k` POST ×1 | 133.9 / 741,883 | 403.1 / 632,204 | 477.9 / 631,730 |
| Carequality MVC | `ccda-1.5mb` POST ×1 | 21.9 / 4,289,252 | 70.0 / 3,938,896 | 83.5 / 3,936,548 |
| Carequality MVC | `iti39-unwrap-ccda250k` POST ×1 | 257.4 / 1,249,812 | 519.0 / 890,238 | 632.6 / 871,490 |
| Carequality CoreWCF | `xua-iti55` SOAP12 ×1 | 4,059.3 / 119,280 | 5,077.9 / 53,278 | 4,957.6 / 54,882 |
| Carequality CoreWCF | `xua-iti38-50` SOAP12 ×1 | 1,357.0 / 118,465 | 1,038.8 / 88,326 | 2,125.6 / 51,118 |
| Carequality CoreWCF | `xua-iti39-ccda250k` SOAP12 ×1 | 2,279.8 / 645,986 | 2,559.9 / 577,570 | 2,644.2 / 578,250 |
| FHIR MVC | `bundle-50` GET ×1 | 782.2 / 29,413 | 1,430.5 / 11,090 | 4,793.6 / 8,554 |
| FHIR MVC | `bundle-500` GET ×1 | 92.0 / 49,092 | 167.8 / 43,547 | 773.1 / 14,324 |
| FHIR MVC | `bundle-5000` GET ×1 | 9.3 / 259,408 | 17.0 / 373,530 | 85.6 / 63,250 |
| FHIR MVC | `bundle-50` POST ×1 | 214.6 / 534,372 | 511.5 / 405,402 | 754.2 / 399,306 |
| FHIR MVC | `bundle-500` POST ×1 | 23.0 / 4,745,688 | 57.8 / 3,971,468 | 86.3 / 3,912,410 |
| FHIR MVC | `bundle-5000` POST ×1 | 2.1 / 46,921,414 | 4.7 / 39,682,150 | 6.6 / 39,104,642 |
| FHIR client | `sync-50` GET+DESER ×1 | 458.6 / 744,972 | 710.4 / 404,459 | 779.2 / 398,976 |

</details>

<details>
<summary>All 38 pipeline cases on .NET 10.0.8</summary>

| Pipeline | Operation × concurrency | Native | Reflection | Source generation |
| --- | --- | ---: | ---: | ---: |
| MVC | `flat` POST ×1 | 6,064.1 / 38,528 | 23,564.9 / 6,873 | 22,799.4 / 7,058 |
| MVC | `flat` POST ×4 | 27,977.7 / 38,529 | 71,235.6 / 6,873 | 68,822.9 / 7,057 |
| MVC | `order-10` POST ×1 | 14,947.1 / 46,393 | 19,892.9 / 9,218 | 20,455.7 / 8,986 |
| MVC | `order-10` GET ×1 | 26,895.0 / 21,913 | 27,567.7 / 6,225 | 29,138.3 / 6,185 |
| MVC | `order-256` POST ×1 | 584.2 / 241,950 | 2,634.0 / 77,666 | 2,840.4 / 77,164 |
| MVC | `order-256` GET ×1 | 4,375.7 / 32,245 | 12,339.6 / 6,801 | 14,367.5 / 6,540 |
| MVC | `order-1mb` POST ×1 | 24.0 / 5,507,524 | 109.5 / 2,080,483 | 115.5 / 2,079,526 |
| MVC | `order-1mb` GET ×1 | 251.9 / 268,144 | 817.7 / 25,867 | 1,000.2 / 25,384 |
| MVC | `order-10mb` GET ×1 | 26.3 / 2,455,811 | 84.8 / 205,920 | 103.4 / 202,844 |
| MVC | `order-10mb` POST ×1 | 2.3 / 55,364,864 | 9.6 / 21,510,639 | 10.2 / 21,504,161 |
| CoreWCF | `flat` SOAP ×1 | 6,818.3 / 18,700 | 18,996.7 / 15,087 | 20,325.4 / 14,764 |
| CoreWCF | `flat` SOAP ×4 | 34,369.1 / 18,618 | 51,943.9 / 14,863 | 52,512.8 / 14,660 |
| CoreWCF | `order-10` SOAP ×1 | 14,875.5 / 25,858 | 13,753.9 / 23,004 | 14,107.5 / 22,240 |
| CoreWCF | `order-256` SOAP ×1 | 2,379.4 / 276,777 | 1,989.8 / 282,972 | 2,107.4 / 250,223 |
| CoreWCF | `order-1mb` SOAP ×1 | 94.5 / 9,691,600 | 74.3 / 9,966,924 | 84.0 / 9,300,038 |
| TEFCA MVC | `iti55-pd` POST ×1 | 5,867.4 / 50,304 | 12,111.6 / 11,834 | 14,150.4 / 11,636 |
| TEFCA MVC | `iti38-50` POST ×1 | 1,280.6 / 48,674 | 558.1 / 54,841 | 7,144.7 / 10,983 |
| TEFCA MVC | `iti39-30k` POST ×1 | 5,205.6 / 38,998 | 9,837.5 / 90,344 | 15,833.3 / 7,724 |
| TEFCA MVC | `iti39-250k` POST ×1 | 1,301.5 / 40,530 | 2,998.8 / 683,758 | 6,952.0 / 10,980 |
| TEFCA MVC | `iti80-250k` POST ×1 | 671.0 / 3,016,188 | 4,683.1 / 274,071 | 4,815.6 / 271,092 |
| TEFCA CoreWCF | `iti55-pd` SOAP12 ×1 | 8,713.0 / 35,844 | 8,620.0 / 25,854 | 9,948.7 / 25,136 |
| TEFCA CoreWCF | `iti38-50` SOAP12 ×1 | 1,795.7 / 35,134 | 1,167.2 / 60,671 | 2,704.2 / 21,154 |
| TEFCA CoreWCF | `iti39-250k` SOAP12 ×1 | 3,050.3 / 557,864 | 3,101.2 / 544,210 | 3,242.6 / 543,990 |
| TEFCA CoreWCF | `iti80-250k` SOAP12 ×1 | 853.2 / 2,192,192 | 1,602.5 / 821,046 | 1,754.4 / 821,108 |
| Carequality MVC | `ccda-30k` POST ×1 | 1,134.3 / 150,581 | 2,334.2 / 84,813 | 2,878.2 / 84,185 |
| Carequality MVC | `ccda-250k` POST ×1 | 132.7 / 742,461 | 414.9 / 635,082 | 487.0 / 632,079 |
| Carequality MVC | `ccda-1.5mb` POST ×1 | 21.9 / 4,289,416 | 70.5 / 3,955,067 | 84.4 / 3,935,942 |
| Carequality MVC | `iti39-unwrap-ccda250k` POST ×1 | 256.4 / 1,250,055 | 502.4 / 893,204 | 618.3 / 871,968 |
| Carequality CoreWCF | `xua-iti55` SOAP12 ×1 | 4,291.5 / 123,240 | 4,998.6 / 57,450 | 5,121.1 / 57,874 |
| Carequality CoreWCF | `xua-iti38-50` SOAP12 ×1 | 1,310.9 / 121,648 | 1,069.5 / 90,672 | 2,259.6 / 52,409 |
| Carequality CoreWCF | `xua-iti39-ccda250k` SOAP12 ×1 | 2,228.1 / 646,514 | 2,503.8 / 578,229 | 2,587.9 / 578,618 |
| FHIR MVC | `bundle-50` GET ×1 | 777.2 / 28,634 | 1,254.6 / 11,734 | 6,063.8 / 8,774 |
| FHIR MVC | `bundle-500` GET ×1 | 87.9 / 51,584 | 138.8 / 53,118 | 879.3 / 26,598 |
| FHIR MVC | `bundle-5000` GET ×1 | 8.9 / 294,133 | 14.2 / 464,310 | 92.4 / 211,966 |
| FHIR MVC | `bundle-50` POST ×1 | 212.9 / 533,706 | 496.8 / 408,548 | 778.3 / 402,843 |
| FHIR MVC | `bundle-500` POST ×1 | 22.7 / 4,746,854 | 54.3 / 4,004,376 | 88.9 / 3,951,189 |
| FHIR MVC | `bundle-5000` POST ×1 | 2.1 / 46,952,659 | 4.4 / 40,013,324 | 6.7 / 39,496,781 |
| FHIR client | `sync-50` GET+DESER ×1 | 456.3 / 816,108 | 714.7 / 406,386 | 788.8 / 401,477 |

</details>

On .NET 11.0.1, sending the 1 MiB order through CoreWCF allocated 8.87 MiB
per round trip with source generation and 9.24 MiB with native XML. In a separate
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
