# Document delivery through CoreWCF 1.9.2

**A single streamed body part delivered document bytes before the source finished in all 24 prefix experiments.** The buffered ITI-41 and ITI-43 controls also carried MTOM attachments. They required complete arrays. A MIME attachment alone says nothing about when the service can use the bytes.

## What ran

Commit `76b37c4224e1a07bd2b308260e4eec6be4296e27`, .NET 11.0.1, SDK 11.0.101, Linux x64 Ryzen 9 5900X, CPU affinity 2–5, one client and one server in separate processes per case. No external network. A single 256 KiB transfer warms each channel before a collected baseline. The 1 MiB and 64 MiB sizes refer to decoded document bytes.

The harness requests workstation GC with `DOTNET_gcServer=0`. The Web SDK runtime configuration sets `System.GC.Server=true`. [.NET 9 and later prioritize the environment value](https://learn.microsoft.com/dotnet/core/runtime-config/). In a separate check using the same Release runtime configuration, host, CPU affinity and processor count, `GCSettings.IsServerGC` returned false with the override and true without it. The individual transfer records do not log that property.

| Shape | Request or reply | Server | Client | Document bytes |
| --- | --- | --- | --- | --- |
| `text` | One Stream, SOAP 1.1 | CoreWCF BasicHttpBinding Streamed | System.ServiceModel.Http 8.1.2 BasicHttpBinding Streamed | Inline Base64 |
| `mtom` | One Stream, SOAP 1.1 | Same transfer mode with MTOM | Same transfer mode with MTOM | XOP binary part |
| `document` | Nested byte array, SOAP 1.2 and WS-Addressing 1.0 | [ITI-41 submission or ITI-43 retrieval](../mtom/README.md), buffered CustomBinding, MTOM | HttpClient with ResponseHeadersRead and prebuilt requests | XOP binary part |

For both directions, `stock` uses XmlSerializerOperationFormatter. The `reflection` and `generated` endpoints select StxOperationFormatter. On the raw operation [CoreWCF's OperationFormatter](https://github.com/CoreWCF/CoreWCF/blob/v1.9.2/src/CoreWCF.Primitives/src/CoreWCF/Dispatcher/OperationFormatter.cs) dispatches the Stream body to StreamFormatter before the adapter's body overrides. The upload service receives CoreWCF's MessageBodyStream and the download client reads the corresponding WCF stream. The opt-in labels on these rows describe the outer formatter. They do **not** measure a generated or reflection binary serializer. The typed controls exercise the corresponding serializers.

See the [predeclared budget and 1 MiB pilot](../../../../tools/DocumentStreaming/BUDGET.md), the [WCF shape restrictions](https://learn.microsoft.com/dotnet/framework/wcf/feature-details/large-data-and-streaming) and [harness](../../../../tools/DocumentStreaming). The dedicated loopback Stream host enables synchronous Kestrel I/O. Without that setting stock warmup returned HTTP 400 with a disallowed synchronous read. This experiment does not change any production host settings.

## Transfer and memory

The [36-row matrix](data/matrix.csv) gives exact entity sizes, first read, source progress, duration, allocation, live memory, peak RSS and 1-to-64 MiB slopes for each direction, shape and mode. [Raw observations](data/samples.ndjson) include both processes, the deterministic source and measured sink digests, status, failure types and control signals. There are 270 cases in total. The three unpaused flow runs rotate mode order. The table uses their column medians and the separate pause experiment. Values are for **64 MiB**. Time is client wall time including transport and application work. B means bytes.

| Operation | Client ms | Server allocated B | Client allocated B | Server live increase at pause B | Server allocated B per added document B |
| --- | ---: | ---: | ---: | ---: | ---: |
| Stock text upload | 295.48 | 14,569,392 | 114,032 | 961,208 | 0.197 |
| Stock text download | 175.10 | 1,059,832 | 4,454,320 | 120,632 | 0.014 |
| Stock MTOM upload | 135.73 | 6,120,568 | 119,456 | 1,257,208 | 0.068 |
| Stock MTOM download | 107.22 | 689,592 | 1,936,008 | 141,040 | 0.009 |
| Stock typed upload | 342.96 | 877,162,552 | 5,624 | 335,610,856 | 13.065 |
| Generated typed upload | 191.54 | 473,170,704 | 5,632 | 469,822,696 | 7.059 |
| Stock typed download | 127.19 | 358,550,360 | 77,064 | 204,477,552 | 5.343 |
| Generated typed download | 130.12 | 358,886,128 | 81,112 | 204,478,624 | 5.348 |

The two process meters include GC allocation from all threads between the collected baseline and completion. The server waits for the client completion signal. The intervals overlap. Never sum the two durations. A slope subtracts the 1 MiB measurement from the 64 MiB measurement and divides by 66,060,288 bytes. The non-collecting `sampled` heap reading can include dead objects. `pausedLive` samples a forced collection during the pause. The producer samples independently on a dedicated thread. The matrix gives the largest peak RSS increase across flow and pause cases, each measured against that process's own baseline high-water mark. Peak deltas near zero include two small negative pause readings on the upload client (−135,168 and −253,952 B), retained as measurement noise. RSS measures resident pages, while the GC can count the full capacity of sparsely touched managed arrays.

### Delivery and backpressure

- Wire runs parse the measured entity separately with Python. All 12 text cases have one inline document. All 24 MTOM cases resolve XOP references by Content-ID, with an exact binary length and hash match. The capture wrapper is absent from the flow runs.
- The raw prefix experiment stops a non-seekable on-demand source at 256 KiB for at most 3 seconds. The consumer updates the signal only after hashing actual document bytes. All 24 cases acknowledged before release. A value of −1 would record a timeout.
- The separate pause starts after at least 256 KiB of consumption and lasts 400 ms plus collection time. All 12 raw 64 MiB cases stayed below the 16 MiB producer lead, 8 MiB managed live increase and 16 MiB peak RSS growth limits per process. Maximum lead was 5,602,816 B. The largest live increase was 1,257,208 B. The largest peak increase was 16,433,152 B for the stock text upload server, close to the threshold. No producer reached EOF during the large pause. The small documents fit in transport buffers.
- For typed requests the upload client holds the complete MIME entity before measurement. The service first sees a complete array. For retrieval the service holds a complete DTO payload before measurement and the client reads the MIME section incrementally. Producer positions indicate logical availability. The typed rows do not qualify for the streaming budget. Their small client deltas exclude fixture construction. Comparisons with raw streams also change client, binding and application contract.

### Allocation stacks

The [36 trace summaries](data/stacks.json) retain the largest sample and stacks for sampled objects of at least 1 MiB. Each trace starts at process launch, including fixture construction and warmup. Across both ends there were 7,720 allocation ticks and no dropped events. Sampling identifies allocating methods and can miss events. It cannot assign exact fractions of live memory.

- Raw transfers had no sampled document-sized arrays or strings. The largest sampled object was 65,560 B.
- Typed uploads all show a 128 MiB CoreWCF HTTP input buffer. The stock serializer also sampled a 178,957,008 B string under `XmlMtomReader.ReadContentAsString`. Reflection and generated reads both show the pooled growth path through `CoreXmlFastHelper.ReadTextElementBase64`, including 64 MiB and 128 MiB arrays before the final 64 MiB DTO result. They used less cumulative allocation than stock and retained **more** managed memory at the service pause.
- Typed downloads show the fixture array from `Documents.Create` and separate `MtomBinaryData`, `AllocNextChunk` and `ToArray` allocations. This reproduces the deferred writer copy identified in #570. The client upload samples under `DocumentRequest.Create` include setup storage.

### Termination

The 24 quota controls reduce only the receiver's limit to 512 KiB and require rejection with HTTP 413 or a quota exception. All 24 cancellation controls abort the client channel during a sink pause and then release the consumer cooperatively. Every process terminated, with partial consumption. Only the six large download cancellations observed Kestrel's request-aborted signal. Channel abort by itself is not a guarantee of application cancellation. All 102 raw upload sources required caller disposal, all 102 raw download sources were closed by the channel, and the consumer disposed its delivered streams.

## Reproduce

On Linux with the .NET 11 SDK, Python 3, `dotnet-trace`, `unshare`, `ip`, `taskset` and user network namespaces enabled, use an unused external output path. The [script](measure.sh) follows the same sequence with independent output directories, timeouts and hash checks. The [binary manifest](assemblies.sha256) identifies the measured Release files. Trace collection is separate from all timings.

```sh
here=docs/evidence/p13/streaming
bash "$here/measure.sh" /tmp/new-streaming-run 2-5
python3 -I -B "$here/report.py" /tmp/new-streaming-report
cmp "$here/data/matrix.csv" /tmp/new-streaming-report/matrix.csv
```

This qualifies a local streaming configuration and exposes costs in the buffered one. It does not establish equivalence of the contracts, universal memory bounds, or a public attachment API.
