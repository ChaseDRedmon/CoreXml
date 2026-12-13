# Encoding, healthcare and streaming measurements

Read these tables by workload. Keep rates and allocation counts separate across drivers. The focused runs use `fc8ac49` (combined). We also repeated the four healthcare services on `42e0f4a` (latest), after the SOAP, Task and streaming changes. The independent client comparison adds an XCPD sample fix. Every message is synthetic.

[Project results](../README.md) · [Character sets](encodings.md) · [Full HTTP tables](../stream/http/latency.md) · [Reproduction](../method.md) · [Focused run receipts](results/receipts.json)

## Character encoding and container pressure

In the [HTTP write comparison](results/write.csv), **192/192** non-UTF-8 cases allocated less and **94/192** took longer. For UTF-8, **32/32** cases allocated the same or less. The [tables for seven encodings](encodings.md) include UTF-8, UTF-16 with and without byte order marks, Windows-1252, Latin-1 and US-ASCII. The writer uses the 50- and 500-entry Directory from `b070f45` on both sides. All [before](results/write-base.csv) and [after](results/write-candidate.csv) byte counts and SHA-256 hashes match. The expanded Directory in the FHIR service measurements is a different message.

The [HTTP reader](results/read.csv) includes the cost of the returned objects. The decoder-only rows let you separate staging from that cost. The [stream and pipe reads](results/core.csv) use core XML APIs, while [MVC](results/mvc.csv) goes through Kestrel, formatter selection and a response. These counters cover different work.

For [one processor and a 64 MiB managed heap limit](results/pressure.csv), the following rows compare `00b42f1` to `fc8ac49` on .NET 11 with source generation and 1 MiB of input. Each side covers 5,120 warm operations. Even when warm allocation falls, the number of Gen 2 collections can rise. See the [memory study](../../p15/segments/README.md) for the first large read, GC pause accounting and limitations of the heap snapshots.

| Path | First large B | Warm B/op | µs/op | Gen 2 | GC pause µs/op |
| --- | ---: | ---: | ---: | ---: | ---: |
| plain | 5,246,120 → 2,097,192 | 2,098,228 → 2,097,689 | 500.1 → 515.6 | 588 → 518 | 31.9 → 34.2 |
| escaped | 7,343,632 → 2,097,168 | 2,098,564 → 2,097,467 | 2,207.0 → 710.1 | 881 → 485 | 38.4 → 23.6 |
| partial | 5,246,096 → 2,097,248 | 2,098,004 → 2,097,620 | 445.7 → 599.1 | 486 → 524 | 29.3 → 41.9 |
| kestrel | 5,829,492 → 3,222,632 | 2,113,440 → 2,113,363 | 1,466.5 → 1,532.5 | 929 → 1,386 | 38.1 → 50.2 |

## Healthcare SOAP services

The two HTTP exchanges in a deferred ITI-55 discovery include a callback. The driver sends two discoveries per pair. The p95 below is for the **pair**. Bytes and rate are per discovery. All figures are medians of three trials, each in a fresh process with 256 warmup pairs and 512 measured pairs. Each revision completed 18,432 discoveries and 36,864 HTTP exchanges. The three modes rotate between trials. We ran the two revisions separately, so the timing differences also reflect changes in host conditions.

Arrows run from [combined](health/deferred.csv) to [latest](health-current/deferred.csv). Stock is the built-in formatter. A deferred discovery includes extra work compared with a single synchronous request. Compare modes within a row group, keeping the message sequence fixed.

| Runtime and formatter | B/discovery | Discoveries/s | p95 pair ms |
| --- | ---: | ---: | ---: |
| 11.0.1 stock | 388,819 → 388,723 | 512.7 → 532.0 | 4.65 → 4.57 |
| 11.0.1 reflection | 434,454 → 434,746 | 348.5 → 326.6 | 6.72 → 6.98 |
| 11.0.1 generated | 441,885 → 434,748 | 368.1 → 378.4 | 6.46 → 6.21 |
| 10.0.8 stock | 389,108 → 389,064 | 600.3 → 609.5 | 3.79 → 3.84 |
| 10.0.8 reflection | 436,617 → 435,392 | 384.5 → 394.4 | 6.03 → 5.68 |
| 10.0.8 generated | 441,291 → 436,071 | 412.7 → 399.9 | 5.60 → 5.81 |

The synchronous studies use 1,024 requests per case in each of three trials. For each runtime the table summarizes the generated service. The bytes column is the median across scenario medians. Counts compare the latest generated result against the latest stock result for the same scenario. Each scenario has equal weight. Follow the links for each mode, latency and collection counts.

| Workload | Managed B/request | Fewer bytes than stock | Faster than stock |
| --- | ---: | ---: | ---: |
| 11.0.1 ITI-55 [combined](health/xcpd.csv) · [latest](health-current/xcpd.csv) | 50,918 → 48,609 | 4/4 | 0/4 |
| 10.0.8 ITI-55 [combined](health/xcpd.csv) · [latest](health-current/xcpd.csv) | 50,847 → 48,672 | 3/4 | 0/4 |
| 11.0.1 XUA [combined](health/xua.csv) · [latest](health-current/xua.csv) | 87,552 → 82,385 | 3/3 | 0/3 |
| 10.0.8 XUA [combined](health/xua.csv) · [latest](health-current/xua.csv) | 87,361 → 82,201 | 3/3 | 0/3 |
| 11.0.1 Metadata [combined](health/metadata.csv) · [latest](health-current/metadata.csv) | 206,790 → 190,629 | 8/8 | 7/8 |
| 10.0.8 Metadata [combined](health/metadata.csv) · [latest](health-current/metadata.csv) | 206,023 → 192,436 | 8/8 | 8/8 |

The [MHD consumer](results/mhd.csv) makes a different pair of requests. It searches two document references, retrieves a synthetic C-CDA or PDF and checks the returned bytes. The counter includes client and server in the same process. For each trial we divide total bytes and elapsed time by the 4,096 operations, excluding 512 warmups. The table gives medians across three trials. See the [fixture and validation steps](../../../../tools/MhdRetrieval/README.md).

| Search and retrieve | Reflection B/op | µs/op | Generated B/op | µs/op |
| --- | ---: | ---: | ---: | ---: |
| 11.0.1 CCD | 67,241 | 129.0 | 67,241 | 125.9 |
| 10.0.8 CCD | 67,073 | 124.1 | 67,073 | 121.0 |
| 11.0.1 PDF | 67,217 | 119.1 | 67,217 | 116.2 |
| 10.0.8 PDF | 67,049 | 103.0 | 67,049 | 99.6 |

## What changed when the deferred client and gateway varied independently?

The original driver changes **both ends**. In [the test client](../../../../tests/System.Text.Xml.CoreWCF.Tests/XcpdWire.cs), the stock serializer writes directly to a stream and reads acknowledgements through an XML reader. The two library modes first create an encoded array and copy it to a stream. To check each acknowledgement they call `XElement.ToString` and encode the result as a new UTF-8 byte array. Those conversions are choices made by the test client.

We varied the gateway formatter and test client independently on `13b6090`, after [fixing the empty-name handoff](name/README.md). Each cell is the median process-wide B/discovery in three fresh launches. Read across a row to change only the service setting. Read down a column to change only the client setting. The two directions can change wire sizes and the work at the other end of the exchange. The [raw results](deferred/observations.jsonl) also include rate, p95 and GC counts.

| Runtime and client | Stock service | Reflection service | Generated service |
| --- | ---: | ---: | ---: |
| 11.0.1 stock | 389,137 | 388,698 | 389,488 |
| 11.0.1 reflection | 434,490 | 434,578 | 434,955 |
| 11.0.1 generated | 434,202 | 434,432 | 434,607 |
| 10.0.8 stock | 388,492 | 390,284 | 388,945 |
| 10.0.8 reflection | 434,251 | 434,062 | 435,617 |
| 10.0.8 generated | 434,218 | 433,902 | 434,098 |

**The allocation difference followed the client.** Both paths through the table below begin with stock at both ends and finish with source generation at both ends. The first two changes switch the service first. The last two switch the client first. Each change is the difference of the two cell medians in B/discovery, rounded after subtraction.

| Runtime | Service first | Then client | Total change | Client first | Then service |
| --- | ---: | ---: | ---: | ---: | ---: |
| 11.0.1 | +351 | +45,119 | +45,470 | +45,064 | +406 |
| 10.0.8 | +453 | +45,153 | +45,606 | +45,726 | -120 |

The gateway still affected throughput. With a stock client on .NET 11, the stock and generated gateways handled 518.1 and 421.7 discoveries/s respectively. These results describe the synthetic callback pair, including the in-process client. They cannot isolate server CPU time.

Separate [client measurements](deferred/components.csv) on the same workload count bytes allocated on the calling thread during the two synchronous body writes and two acknowledgement reads per discovery. The table below holds the gateway at generated. **Staging** includes the memory stream copy during writes and the string and UTF-8 conversions during reads. The array column includes all allocations inside both `SerializeToUtf8Bytes` calls. These costs are **already included** in the write and read totals. A zero means the test client did not use the measured step. Other work includes loading the XML tree, processing SOAP envelopes, running assertions and servicing two HTTP calls.

| Runtime and client | Writes B | Reads B | Array calls B | Write staging B | Read staging B | Request B | Reply B |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 11.0.1 stock | 119,719 | 19,772 | 0 | 0 | 0 | 10,777 | 2,884 |
| 11.0.1 reflection | 139,592 | 46,736 | 45,896 | 9,720 | 40,992 | 10,741 | 2,884 |
| 11.0.1 generated | 139,592 | 46,691 | 45,896 | 9,720 | 40,992 | 10,741 | 2,884 |
| 10.0.8 stock | 119,649 | 19,774 | 0 | 0 | 0 | 10,777 | 2,884 |
| 10.0.8 reflection | 139,387 | 46,736 | 45,896 | 9,720 | 40,992 | 10,741 | 2,884 |
| 10.0.8 generated | 139,385 | 46,700 | 45,896 | 9,720 | 40,992 | 10,741 | 2,884 |

Against the same generated gateway on .NET 11, changing the test client from stock to generated added 19,873 B in writes and 26,919 B in reads. Creating a string and UTF-8 array for each acknowledgement accounted for 40,992 B across both reads. The two copies into a stream allocated 9,720 B. These gross costs exceed the net difference because the stock client also allocates. The separate thread counters exclude other threads, so their deltas need not equal the process-wide change.

The [54 uninstrumented processes](deferred/summary.csv) and 18 diagnostic processes used the same assertion and correlation checks. The request and reply columns show total entity bytes per discovery. The process-wide allocation comparison and rates exclude the diagnostic probes. See the [method](../method.md#separating-the-deferred-client-and-service) for the independent settings and process order.

## SOAP documents and backpressure

For these buffered calls, ITI-41 sends document data in the request. ITI-43 returns it in the response. Each arrow compares **text → MTOM** for the same generated contract. Entity size includes the XML or multipart envelope in the document direction. Process-wide allocation includes both endpoints. The [144 observations](results/documents.csv) include stock and reflection, with three trials for each combination and 9,216 requests in total.

| Generated service | Entity B | Managed B/op | Requests/s |
| --- | ---: | ---: | ---: |
| 11.0.1 ITI-41, 64 KiB | 89,006 → 67,687 | 87,615 → 108,160 | 2,615.1 → 2,842.1 |
| 11.0.1 ITI-43, 64 KiB | 88,239 → 66,953 | 17,352 → 100,046 | 3,453.7 → 3,335.4 |
| 11.0.1 ITI-41, 1,024 KiB | 1,399,726 → 1,050,727 | 3,215,830 → 3,215,608 | 352.6 → 565.0 |
| 11.0.1 ITI-43, 1,024 KiB | 1,398,959 → 1,049,993 | 2,131,337 → 3,187,770 | 741.6 → 1,131.6 |
| 10.0.8 ITI-41, 64 KiB | 89,006 → 67,687 | 87,492 → 108,006 | 3,045.2 → 3,007.6 |
| 10.0.8 ITI-43, 64 KiB | 88,239 → 66,953 | 16,994 → 99,719 | 3,794.7 → 3,371.1 |
| 10.0.8 ITI-41, 1,024 KiB | 1,399,726 → 1,050,727 | 3,208,608 → 3,243,860 | 381.5 → 566.8 |
| 10.0.8 ITI-43, 1,024 KiB | 1,398,959 → 1,049,993 | 2,130,858 → 3,186,992 | 608.8 → 1,036.6 |

The [slow-consumer study](results/stream.csv) separates the client and server. All 24 single-stream cases delivered a prefix before the source finished. All 12 large streamed cases passed the [memory and producer lead limits](../../p13/streaming/README.md). CoreWCF dispatches these SOAP 1.1 operations through its stream formatter. The outer formatter setting does not identify a binary serializer for these calls.

The buffered SOAP 1.2 controls contained a byte array. They used XOP too, and still required the full document. The table shows the 64 MiB cases with the generated formatter selected. The server columns distinguish cumulative allocation from the change in live managed memory during a pause.

| Operation | Body B produced by end of pause | Server B allocated | Server live Δ B |
| --- | ---: | ---: | ---: |
| Stream, text upload | 4,292,608 | 14,565,896 | 1,189,816 |
| Stream, text download | 5,144,576 | 1,095,248 | 116,464 |
| Stream, XOP upload | 5,488,640 | 6,113,904 | 802,664 |
| Stream, XOP download | 3,080,192 | 750,752 | 51,856 |
| Array, XOP upload | 67,108,864 | 271,676,088 | 268,243,016 |
| Array, XOP download | 67,108,864 | 358,358,320 | 204,478,296 |

The [64 formatter comparisons](results/interop.csv) also cover SOAP 1.1 and 1.2 in both launch orders. See the [original contract checks](../../p15/interop/README.md).

## FHIR R4 and XML to JSON conversion

The [HTTP conversion](../../p11/fhir/README.md) uses a supported Directory profile. The same server receives either a 50- or 500-entry document. The arrows compare **object conversion → inline conversion** on identical inputs, with each metric taken at the median of three trials. The [preflight](../../../../benchmarks/System.Text.Xml.IntegrationBenchmarks/FhirTranscodeBenchmarks.cs) requires identical JSON bytes. For XML it compares expanded names, values and structure after dropping namespace declarations and sorting attributes. The 500-entry input uses 1,342,205 bytes of XML or 1,075,089 of JSON. The inline XML response uses 1,322,898 bytes compared with 1,342,205 via objects. The [.NET 10](results/bridge-10.csv) and [.NET 11](results/bridge-11.csv) trials also report the first read and tail latency.

| Runtime, entries and direction | Managed B/request | Requests/s | p95 ms |
| --- | ---: | ---: | ---: |
| 11.0.1 50 xml-to-json | 458,795 → 28,491 | 659.3 → 1,014.1 | 1.79 → 1.16 |
| 11.0.1 50 json-to-xml | 487,809 → 13,949 | 1,085.9 → 1,162.3 | 1.18 → 1.19 |
| 11.0.1 500 xml-to-json | 4,498,900 → 89,479 | 71.2 → 116.6 | 16.89 → 9.19 |
| 11.0.1 500 json-to-xml | 4,789,191 → 51,572 | 114.7 → 142.2 | 11.31 → 7.86 |
| 10.0.8 50 xml-to-json | 459,603 → 26,715 | 667.4 → 946.4 | 1.77 → 1.22 |
| 10.0.8 50 json-to-xml | 486,147 → 12,850 | 1,131.9 → 1,196.1 | 1.13 → 0.96 |
| 10.0.8 500 xml-to-json | 4,512,644 → 73,291 | 71.2 → 99.7 | 16.86 → 11.03 |
| 10.0.8 500 json-to-xml | 4,779,604 → 51,509 | 111.8 → 134.4 | 11.56 → 8.36 |

A separate [in-memory benchmark](json-summary.csv) exercises the XML/JSON token converter. It reports bytes per operation for each direction. The object round trip is cheaper for one record in this sample. Direct conversion avoids the growing object graph on larger inputs.

| Records | XML to JSON B/op | JSON to XML B/op |
| --- | ---: | ---: |
| 1 | 448 → 1,952 | 808 → 1,344 |
| 50 | 10,888 → 1,952 | 11,912 → 1,344 |
| 500 | 108,088 → 1,952 | 112,752 → 1,344 |
| 5,000 | 1,080,091 → 1,952 | 1,171,728 → 1,344 |

## Zstandard directory responses

All six routes serve the same XML at each size. The [wire checks](results/zstd.txt) validate the decoded payloads. Each row below is the median of three .NET 11 trials with 50,000 entries. Wire bytes count the response body. Slab and dictionary sizes are storage costs paid outside the request counter. The [54 trials](results/zstd.csv) include 500 and 5,000 entries, CPU, working set and GC counts.

| Route | Wire B | Slab B | Dictionary B | Managed B/request | CPU ms/request | Requests/s |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| live | 134,719,427 | 0 | 0 | 706,316 | 408.82 | 7.47 |
| identity | 134,719,427 | 40,960,000 | 0 | 1,625,327 | 539.72 | 4.18 |
| stream | 2,046,903 | 0 | 0 | 751,316 | 520.54 | 5.93 |
| frames | 40,459,674 | 40,960,000 | 0 | 68,083 | 52.75 | 53.64 |
| trained | 6,815,135 | 6,881,280 | 32,768 | 28,225 | 13.76 | 199.42 |
| dcz | 6,373,392 | 6,422,528 | 32,768 | 25,514 | 11.94 | 225.62 |

The [frame-copy and decode controls](results/frames.csv) reported zero managed allocation in all 24 cases with a reusable destination. See the [isolated experiment](../../p10/FrameCost/README.md) for what this leaves out. The [60 pipe trials](results/pipes.csv) measure end-to-end compression and decompression under backpressure. The stream and materialized graph take different paths. See the [package comparison](../../p10/pipes/README.md).

## Direct comparisons with the P7/P12 build

The [same four probes](direct/README.md) run against `df6ece1` and `fc8ac49`. For the text and direct rows, counts below classify the change in allocated bytes per operation. The separate [MVC POST](direct/tables/mvc.csv) includes Kestrel. The [.NET 11 SOAP body](direct/tables/soap.csv) uses a reusable stream and a 64 KiB payload.

| Runtime and probe | Lower | Equal | Higher | Largest saving (Δ B/op) |
| --- | ---: | ---: | ---: | ---: |
| 11.0.1 [direct](direct/tables/direct.csv) | 15 | 18 | 0 | DTOPipe (-3,608) |
| 11.0.1 [text](direct/tables/text.csv) | 4 | 26 | 0 | DictionaryCold (-6,192) |
| 10.0.8 [direct](direct/tables/direct.csv) | 15 | 18 | 0 | DTOPipe (-3,608) |
| 10.0.8 [text](direct/tables/text.csv) | 4 | 26 | 0 | DictionaryCold (-6,192) |
