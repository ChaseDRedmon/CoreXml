# Buffered SOAP document transport

The [loopback harness](../../../../benchmarks/System.Text.Xml.DocumentBenchmarks/README.md) sends ITI-41 submission and ITI-43 retrieval fixtures through Kestrel and CoreWCF 1.9.2. Stock wire checks passed at `79800b4` before enabling reflection and generated operations. No change to production binary handling was needed.

## Results

[All 48 comparisons](medians.csv) report per-cell medians of three trials and throughput ranges. The [144 observations](observations.csv) include allocation, Gen 0/1/2 counts, CPU and elapsed time over **9,216 measured requests**. This sample shows the generated route on .NET 11.0.1. Wire columns count HTTP entity bytes in the document direction, including the logical XML or multipart envelope. HTTP fields and transport framing are excluded.

| Direction | Document | Text bytes | MTOM bytes | Text B/op | MTOM B/op | Text req/s | MTOM req/s |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| ITI-41 upload | 64 KiB | 89,006 | 67,687 | 85,651 | 106,518 | 2,715 | 3,101 |
| ITI-41 upload | 1 MiB | 1,399,726 | 1,050,727 | 3,211,173 | 3,216,613 | 345 | 555 |
| ITI-43 download | 64 KiB | 88,239 | 66,953 | 17,216 | 99,908 | 3,731 | 3,512 |
| ITI-43 download | 1 MiB | 1,398,959 | 1,049,993 | 2,130,530 | 3,186,168 | 750 | 1,105 |

For 1 MiB downloads, MTOM saved 348,966 transmitted bytes and increased managed allocations by 1,055,638 B/op. At 64 KiB, the generated download median was slower with MTOM. Timing varies, especially for some stock and reflection uploads. Use the ranges when interpreting changes. These runs measure buffered operations and cannot establish a streaming memory bound.

## Allocation paths

The [sampled allocation stacks](allocation-stacks.json) come from 48 separate GC verbose traces, one per case. The trace includes startup, fixture creation, 24 warmups and the exercised requests. Frames are listed leaf first with parameters stripped. The counts are events, **not** byte totals or inferred allocation counts. The classifier uses `ObjectSize` within 128 bytes above the payload or the UTF-16 size of its Base64 spelling. Missing ticks are not proof of zero allocations.

* For stock ITI-41 the sampled paths include `ReadContentAsString` and `StringBuilder.ToString` (MTOM) or a UTF-8 `GetString` (text) under the XML serialization reader. At 1 MiB the Base64 spelling is 1,398,104 characters. The sampled string was about 2.80 MB. All eight stock upload cells produced these samples, 704 ticks overall. The reflection and generated paths had none. On .NET 11 the 1 MiB MTOM submission medians were 11,640,532 B/op stock, 3,342,694 reflection and 3,216,613 generated.
* The opt-in [binary reader](../../../../src/System.Text.Xml/Internal/FastPath/CoreXmlFastHelper.cs#L300-L350) uses a growing pooled scratch array and returns a separate exact-length owned byte array for the submitted DTO. Rents can still allocate. CoreWCF HTTP buffers also appear on these stacks. A 1 MiB payload plus framing can require a 2 MiB pooled buffer. Pool supply and reuse affect the total.
* All twelve MTOM retrieval cells have samples for `CoreWCF.Xml.MtomBinaryData..ctor` under `XmlMtomWriter.WriteBase64`. The [adapter](../../../../src/System.Text.Xml.CoreWCF/XmlDictionaryCoreXmlWriter.cs#L220-L221) forwards the binary call. The [CoreWCF encoder](https://github.com/CoreWCF/CoreWCF/blob/v1.9.2/src/CoreWCF.Primitives/src/CoreWCF/Xml/XmlMtomWriter.cs#L1364-L1369) allocates and copies a segment for deferred MIME emission. This copy also occurs on stock. The response DTO reuses the prebuilt source bytes. Borrowing its mutable array beyond the serializer call would require a separate lifetime guarantee.

## Wire evidence and scope

[.NET 10](net10.0.json) and [.NET 11](net11.0.json) each retain 72 request or response observations, including all 48 MTOM XML roots verbatim as UTF-8 strings, media types, lengths, Content-IDs and SHA-256 digests. Document bytes are generated deterministically and omitted from the report. Text SOAP controls retain lengths and hashes. The independent reader checks the actual entity and reconstructed documents before measurement. The [preflight](preflight.txt) covers the small inline control, two distinct out-of-order parts, chunked delivery, both metadata-only legs and a 32 KiB quota yielding HTTP 413 and zero invocations on each endpoint. Each successful exchange is checked against its own identifiers. Ports and generated boundaries vary. These are selected XDS transport and metadata checks, without actor certification.

## Reproduce

Measured commit `855e7118396c4011ff2812dc4ab9d18c1803ecd3`, tree `51b734c7442f7d52f86a8b6f7975fc2191f9d3a0`, [36 binary hashes](assemblies.sha256). Linux x64, Ryzen 9 5900X, performance governor, SDK 11.0.101, runtimes 10.0.8 and 11.0.1, workstation GC, tiered PGO, four advertised processors. Requires Bash, Python 3, GNU coreutils, taskset and dotnet-trace (recorded 10.0.750501). The [extractor](Trace/Program.cs) uses TraceEvent 3.1.21 and rejects lost events.

```sh
bash docs/evidence/p13/mtom/measure.sh /tmp/fresh-document-run 2-5 6-9
```

The two CPU sets select the measurement and diagnostic processes. Each measurement trial runs a fresh process per runtime and rotates endpoint order. After 24 warmups per case the harness collects before counting process-wide `GC.GetTotalAllocatedBytes(true)` over 96 operations at 64 KiB or 32 at 1 MiB. One client sends one request at a time, checks HTTP success and media type and drains the reply. The interval includes both ends of the exchange. The client creates the HTTP request message and parses its Content-Type inside the interval. Document creation, request entity construction, capture, hashing and MIME validation run outside it. Rebuilding from another path or revision can change binary hashes. See the [timing code](../../../../benchmarks/System.Text.Xml.DocumentBenchmarks/TransportCost.cs) and [report generator](report.py).
