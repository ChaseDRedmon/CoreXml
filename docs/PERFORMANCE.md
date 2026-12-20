# Performance probes

## How the XML fast paths select a vector width

The fast paths check the widths enabled by .NET and the length of the
current span. A 512-bit block holds 64 bytes or 32 UTF-16 code units. Some
operations combine two UTF-16 loads, so they need at least 64 code units.
A short field, a split buffer or a scalar boundary can change which path
runs on the same CPU. Where appropriate the code delegates to the runtime's
span searches, text encoders and Base64 conversion.

| Work | Where to look | What controls the path |
| --- | --- | --- |
| Character validity and UTF-8 quotas | `XmlCharacterScan`, `XmlByteScan` | 512-, 256-, 128- and 64-bit blocks where enabled. Partial UTF-8 and surrogate pairs require boundary checks. |
| XML markup, literals and line numbers | `XmlByteScan`, `XmlBufferedScan`, `XmlTokenScan` | XML edition, delimiter, remaining data and parser state. Physical CRLF counts once, including across buffers. Multi-segment `ReadOnlySequence<byte>` scans operate in bulk over `UnreadSpan`. |
| Escapes, encoded lengths and transcoding | `XmlEscapeScan`, `XmlAsciiWrite`, `XmlUtf8Transcoder` | Fused `Vector512`/`Vector256`/`Vector128<ushort>` validate + escape-check + ASCII narrow (`XmlAsciiWrite`, gated at `>= 16` chars) reduces plain ASCII writes to one pass; 512-bit escape shuffles require AVX-512BW. |
| Base64 with XML whitespace | `XmlBase64Whitespace`, `XmlEncoding.RemoveXmlWhitespace` | AVX-512VBMI2 permits byte compression (`Compress` / `VL.Compress`). AVX-512BW/AVX2/SSSE3/NEON use shuffle/LUT compaction across reader, `System.Text.Xml.Cryptography`, and `System.Text.Xml.CoreWCF.Security` (improving `Vector128` `RemoveSpacing` by `-31.7%` to `-36.9%` in `2020cc54`). |
| Security preflight & UTF-8 char counting | `XmlPreflightSimd`, `XmlEncoding.CountUtf16Chars` | Fused single-pass `Vector512`/`Vector256`/`Vector128<byte>` UTF-16 char-count (with ASCII MSB fast-skip) and canonical text/attribute byte estimation (`24.6×`–`25.9×` vs. BCL `Encoding.UTF8.GetCharCount` in `2020cc54`). |
| XML names & whitespace helpers | `XmlName`, `XmlWhitespace` | Self-contained per-width `Vector512`/`Vector256`/`Vector128`/`Vector64` name validation (`IsValidXmlChars`, `IsValidName`, `IsValidNmToken`), `SearchValues` (`CharSearchValues`, `Utf8SearchValues`), and `IsAllXmlWhitespace` (`22.4×`–`42.3×` vs. scalar). |
| Single-byte decoding and byte order | `XmlStreamTextReader`, `XmlSingleByteDecoder` | The selected decoder determines whether widening, Windows-1252 table lookup or UTF-16 byte swaps apply. Encoding opt-ins remain unchanged. |

## SIMD qualification & MVC buffer guidance

Measurements at `2fd45ae0` (AVX2 Ryzen 9 5900X, `.NET 10.0.8` and `.NET 11.0.1`) span E2E pipelines (38 workloads), `System.Text.Xml.Cryptography`, `System.Text.Xml.Dom.XmlDocument` (`XmlDomBench`), `LongTextBench`, and core serializer/token probes.

- **MVC response buffer sizing:** Keep the **16 KiB** default for general ASP.NET Core MVC traffic. In the 216,000-request split-process sweep, **32 KiB** raised throughput on `10.86 MiB` (`11.4 MB` decimal, `order-10mb`) source-generated responses by `+4.2%`–`+5.0%` at modest extra server allocation (`+324`–`+1,136 B/req`), while **64 KiB** regressed both allocation and throughput in multiple trials.

For a new machine, record the runtime version, `Vector64`, `Vector128`,
`Vector256` and `Vector512` acceleration flags and the operation-specific
instruction sets. The [fixed-width and generic settings](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/inc/clrconfigvalues.h#L604-L606)
are separate. A 256-bit `Vector<byte>` can coexist with accelerated
`Vector512` operations. On some Intel models,
[CoreCLR's default policy](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/vm/codeman.cpp#L1629-L1666)
selects 256 bits even when the processor exposes AVX-512.

The library leaves the process preference to the host. On an AVX-512 machine
compare the default with a separate process launched with
`DOTNET_PreferredVectorBitWidth=512`. This setting cannot add missing CPU
capabilities. Check emitted code and exercise the target operation with
representative lengths and chunk boundaries. Measure warmed throughput, CPU
time and allocation on physical hardware. Emulated instruction coverage
does not establish a speedup.

### Reader storage and allocation

The byte reader publishes the declaration one character at a time so the
parser can select the encoding before it reads the payload. Complete ASCII
units can bypass decoder construction. A split unit or non-ASCII prefix
uses a stateful decoder local to the reader. Quoted declaration fields use
the existing capture buffer, which starts at 64 characters. DTD subset
capture retains its 16-character starting capacity.

The physical reader can rent scratch space on first use. Character buffers
up to 4,096 code units qualify for an exact `StringReader` or the internal
byte decoder. Byte buffers qualify for an exact `MemoryStream` or the
library's owned byte input. Custom readers and streams receive private
destinations. The reader keeps the requested read size even if a pool
returns a larger bucket. Dispose the XML reader promptly to release its
storage. The caller retains ownership of supplied inputs.

Long text nodes can use multiple rented blocks, with requests up to
32,768 characters per block, until the final string is created. The reader
requests clearing when returning its rented arrays. Measure **peak live
rented capacity** alongside managed bytes per operation. A warm pool can
reduce allocations while many simultaneous reads still hold significant
memory. Keep encoding, payload, source chunk sizes, quotas and concurrency
fixed when comparing results.

## Changes on the original requests

[The README](../README.md#performance-at-a-glance) compares native XML, reflection
and source generation on the updated inputs. For the historical comparison here,
we held the **original** 38 requests fixed. The FHIR search entries and some
SOAP envelopes changed during integration. Comparing the two sets directly
would mix the cost of a different message with the cost of the code.

Each row compares the same generated serializer against an earlier build.
We took the median of three runs per workload, then
the geometric mean of the 38 ratios. The previous README had one earlier run on
.NET 10 (`3813ef9`). We retained it as a historical reference. That native control also
moved by −0.20% in allocation and +3.41% in rate.

| Runtime | Reference | Change in managed B/request | Change in requests/s | Fewer bytes | Faster |
| --- | --- | ---: | ---: | ---: | ---: |
| .NET 11.0.1 | Initial baseline | −19.66% | +5.29% | 32/38 | 23/38 |
| .NET 11.0.1 | Mid-series optimization | −2.53% | +1.00% | 30/38 | 19/38 |
| .NET 11.0.1 | After `.NET 11` / compression updates | −2.04% | −3.58% | 31/38 | 11/38 |
| .NET 10.0.8 | Previous README (`3813ef9`) | −23.81% | +18.01% | 31/38 | 27/38 |
| .NET 10.0.8 | Initial baseline | −18.29% | +7.07% | 30/38 | 28/38 |
| .NET 10.0.8 | Mid-series optimization | −0.84% | +2.40% | 26/38 | 22/38 |
| .NET 10.0.8 | After `.NET 11` / compression updates | −0.88% | +0.35% | 30/38 | 19/38 |

On .NET 11, allocation fell in 31 cases relative to the `.NET 11` / compression baseline while throughput
fell in 27. These sequential measurements include host variation. We also
reversed the order across four rounds on each runtime as a separate check.

One saving came from parsing complete UTF-8 numeric elements directly. On
.NET 11, the generated MVC POST of a 7,500-line order fell from 2,491,875
to 2,073,478 B/request. The ten-line order showed no comparable saving.
When sizing a container, multiply each workload's allocated bytes by its
request rate to estimate allocation traffic. Check the live heap, process
peak, GC counts and tail latency separately. A 5,000-entry FHIR POST still
allocated 39,173,692 B/request, much of it for the returned object graph.

## `.NET 11` and compression updates on the original HTTP workloads

The first nine changes ended at tree `93d1f06bb862`.
We ran 38 loopback workloads on Linux x64, including ASP.NET Core MVC, CoreWCF SOAP 1.1
and 1.2, and an HTTP client. Each figure compares source generation with the same
mode and requests at the earlier revision. We used three runs per workload and
the geometric mean of the 38 ratios of medians. Rates include both ends of the
connection. Small differences can reflect host variation.

| Runtime | Comparison | Managed bytes/request | Requests/s |
| --- | --- | ---: | ---: |
| .NET 11.0.1 | Initial baseline → mid-series | −17.58% | +4.24% |
| .NET 11.0.1 | Mid-series → `.NET 11` / compression | −0.50% | +4.75% |
| .NET 10.0.8 | Initial baseline → mid-series | −17.60% | +4.56% |
| .NET 10.0.8 | Mid-series → `.NET 11` / compression | +0.04% | +2.05% |

The biggest savings appeared in a separate HTTP client test with one advertised CPU.
On .NET 11, reading a 500-entry directory with a known content length went from
9,254,512 to 2,287,448 B/op for UTF-8 and from 11,840,262 to 2,287,624 B/op for
Windows-1252. Pool reuse varies with CPU count. With 24 advertised CPUs the
isolated collection buffer change
added 5,128 B/op to the UTF-8 read.

## Reproducing the pipeline comparison

Run from the repository root with the pinned SDK and both runtimes installed.
The reference host used SDK 11.0.101, Linux x64, a Ryzen 9 5900X, and the .NET
and ASP.NET Core runtimes at 10.0.8 and 11.0.1. The main comparison used the
serializer from `42e0f4a`. Later changes added a warmup option and corrected a
synthetic deferred callback. The serializer source stayed the same.

```bash
set -eu
bench=benchmarks/System.Text.Xml.IntegrationBenchmarks
mkdir -p artifacts
out=$(mktemp -d artifacts/xml-pipelines.XXXXXX)
commit=$(git rev-parse HEAD)
export DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_ReadyToRun=1
export DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0
for tfm in net10.0 net11.0; do
    use11=false
    if [ "$tfm" = net11.0 ]; then use11=true; fi
    dotnet build "$bench" -c Release -p:EnableNet11Benchmarks="$use11"
    app="$bench/bin/Release/$tfm/System.Text.Xml.IntegrationBenchmarks.dll"
    dotnet "$app" --e2e-verify
    for trial in 1 2 3; do
        for suite in healthcare aspnetcore corewcf; do
            dotnet "$app" --run-all --suite "$suite" --commit "$commit" \
                --csv "$out/$tfm-$trial-$suite.csv"
        done
    done
done
```

Each trial runs three fresh processes for 114 rows in total. Group by commit,
runtime, suite, workload, operation, mode, concurrency and warmup policy before
taking medians. Check request counts and wire sizes within each group.
Write generated reports to `artifacts/` or an external
directory. Git ignores that directory and BenchmarkDotNet's output.

For the serializer in isolation, use the [BenchmarkDotNet guide](../benchmarks/System.Text.Xml.Benchmarks/README.md#running-on-net-11).
Ten full sweeps produced 3,690 observations, with a further 160 calibrated
observations. The last sweep covered 372 cases per runtime. The
`Task` await comparison
preserved .NET 11 runtime async lowering across all shipping libraries, matched all
44 diffable non-tiered JIT listings across three serializer methods, and held
identical median B/op in 27 of 28 comparisons (−0.5 B/op on the 28th) across the
seven benchmark cases that reached a changed `Task` call (every positive allocation
delta occurred in unvisited cases, while host timing variation persisted across both
visited and unvisited cases even after 96 warmups). Permanent PE-metadata regression
tests enforce `ConfigureAwait(ConfigureAwaitOptions)` for all `Task`/`Task<T>`
awaits across the five async shipping assemblies.

## Checking HTTP warmup sensitivity

For the .NET 11 generated ITI-38 query, using a two-second minimum raised the
median from 898 to 2,412 requests/s. Allocations moved from 21,368.5 to
21,349.5 B/request. Across 38 workloads the geometric means rose 24.82% in
rate and 0.51% in bytes. Both measurements used the same code. The main
tables retain the historical request counts.

The ASP.NET Core, CoreWCF and healthcare loopback benchmarks normally warm
up each row with a fixed number of requests. For a second run, use
`--min-warmup-ms` with a positive whole number of milliseconds. The
driver then requires **both** the usual number of warmup requests and
the elapsed warmup time. For example, the following commands exercise
the same SOAP operations in two fresh processes.

```bash
bench=benchmarks/System.Text.Xml.IntegrationBenchmarks
mkdir -p artifacts
out=$(mktemp -d artifacts/http-warmup.XXXXXX)
dotnet build "$bench" -c Release -p:EnableNet11Benchmarks=true
app=$bench/bin/Release/net11.0/System.Text.Xml.IntegrationBenchmarks.dll
dotnet "$app" --run-all --suite corewcf --csv "$out/corewcf-default.csv"
dotnet "$app" --run-all --suite corewcf --min-warmup-ms 2000 --csv "$out/corewcf-extended.csv"
```

Use fresh CSV paths. Run the two settings in both orders. For .NET 10,
build without `EnableNet11Benchmarks` and use `net10.0` in the path.
The default schema is unchanged. The extended CSV appends
`min_warmup_ms`, `warmup_requests` and `warmup_elapsed_ms`. These values
describe the entire row across all workers. The measured count stays
in `requests`. All warmup calls finish before the GC and measurement
boundary. Dedicated RSS child processes still use the original peak
memory probe.

A two-second minimum means at least 228 seconds of total warmup across
the 114 rows of `--suite all`. Compare allocation per request, throughput and
tail latency separately. A longer warmup can change tiered compilation,
connection reuse and scheduling. No fixed duration guarantees stable
results. Verification alone, the Zstandard directory suite and the
separate FHIR transcoding driver have their own protocols and reject
this option.

After a Release build, run `python3 -I -B "$bench/verify_cli.py" --framework net11.0 --check-warmup`
to check argument handling, the original CSV, both warmup minima and
concurrency one and four. Use `--framework net10.0` for the .NET 10 build.

## CoreWCF transport buffers

Longer warmup increased the generated 256-line SOAP order by 70,088 B/request
on .NET 11. Native XML showed the same pattern. Across 24 tracing windows the
large allocation samples were 65,560-byte arrays in the CoreWCF HTTP input
and output paths.

For a test server, make a copy of the existing `BasicHttpBinding` before
adding the endpoint. First compare the copy with the original at 512 KiB.
Then change only the transport pool on the copy. Keep security settings,
message limits and reader quotas fixed.

```csharp
var trial = new CoreWCF.Channels.CustomBinding(basic);
var transport = trial.Elements.Find<CoreWCF.Channels.HttpTransportBindingElement>()
    ?? throw new InvalidOperationException("Expected an HTTP transport.");
transport.MaxBufferPoolSize = 2 * 1024 * 1024;
```

At 256 lines, raising the pool from 512 KiB to 2 MiB cut generated .NET 11
allocation by **24.43%**, with nearly identical throughput. The process-wide
managed heap after warmup rose **3.95 MiB**. At 1 MiB per order, the 2 MiB
limit gave little benefit, while 8 MiB cut allocation by **44.97%**. The
traces covered the 256-line case only. A ten-line order showed little benefit.
Repeat with your payload mix and concurrency under the container limit.
Inspect retained memory, GC and p95/p99 latency before changing a service.

## HTTP encoding costs

The in-memory read
and write probes
isolate separate operations. The .NET 11 read column measures the decoder
alone on a 1 MiB chunked response. The write column measures a generated
500-entry directory sent asynchronously. We compared `fc8ac49` with the reader
at `2700259` and the writer at `b070f45`.

| Encoding | Decoder B/op | Writer B/op before → after |
| --- | ---: | ---: |
| UTF-8 | 40 | 424 → 400 |
| UTF-16 | 216 | 1,724,362 → 1,016 |
| UTF-16LE | 216 | 1,724,964 → 984 |
| UTF-16BE | 216 | 1,724,170 → 984 |
| Latin-1 | 208 | 1,724,344 → 1,000 |
| Windows-1252 | 216 | 1,724,320 → 824 |
| US-ASCII | 152 | 1,724,456 → 1,000 |

Generic UTF-16 adds a two-byte BOM. Explicit byte orders omit it. Decoding
is only part of a full read. A Windows-1252 read including the result graph
allocated 2,159,424 B/op and took longer on the new reader. In a separate
enumeration test with a different input, time to the first scalar fell from
1,679.7 to 24.6 µs. See [charset selection and failure behavior](../src/System.Net.Http.Xml/README.md)
before enabling legacy inputs. Production encoding frequency requires
separate traffic data.

## Interpreting FHIR client results

The `fhir-httpclient` `sync-50` workload measures GET through deserialization of 50 entries. Native copies the response into a `MemoryStream` before deserializing. The STX clients use `GetFromXmlAsync`. Timing and allocation include those different client paths. The operation does not independently measure the wire payload or time to response headers. Its CSV rows leave `response_bytes`, `mib_per_second` and `ttfb_p50_ms` empty. The console uses a dash for missing throughput. The separate `fhir-aspnetcore` GET rows measure transport directly.

The retained `ebb8127` and `3813ef9` `sync-50` CSVs used a separately serialized fixture length and a zero placeholder for header time. Disregard those three fields in those historical rows. For example, at `3813ef9` native GET measured 86,452 bytes, while its client row used the 86,353-byte STX fixture. Historical requests per second and latency percentiles are independent of that substitution.

Run `python3 -I -B benchmarks/System.Text.Xml.IntegrationBenchmarks/verify_cli.py` after a Release build of the integration benchmark project to check suite selection and invalid arguments. Add `--check-fhir-csv` to exercise the timed FHIR reporter locally. This check validates field availability and distinct response sizes without setting a latency threshold.

## Directory compression over Kestrel

For a synthetic 50,000-entry directory, precompressing each entry reduced allocation
from 487,618 to 57,188 B/GET. Throughput rose from 9.99 to 60.87 GET/s. Streaming
the entire document through Zstandard produced the smallest response (1,353,878 bytes)
but took more CPU per request than live serialization. Reusing frames helps when
entries change infrequently. Dictionary modes require compatible peers.

The Zstandard comparison used
the original directory fixture on .NET 11.0.1. Figures are medians of three Release
processes with four logical CPUs and one concurrent GET. Allocation includes the
loopback client and server. Snapshot construction and dictionary distribution were
outside the timing window. Use `--e2e-verify --suite zstd` on the .NET 11 integration
benchmark host to check exact decompressed bytes and negotiation before timing.

## `.NET 11` Memory-Backed Streams & Sequence Inputs

**Pinned upstream `.NET 11.0.0` GA types (SDK `11.0.100`, runtime `11.0.0`):**
- `System.IO.ReadOnlyMemoryStream` (`System.Runtime.dll`, `CanRead`, `CanSeek`, `!CanWrite`, wraps borrowed `ReadOnlyMemory<byte>`).
- `System.IO.WritableMemoryStream` (`System.Runtime.dll`, `CanRead`, `CanSeek`, `CanWrite`, fixed-capacity `Memory<byte>`, initializes `Length == buffer.Length`, throws `NotSupportedException` on capacity overflow).
- `System.Buffers.ReadOnlySequenceStream` (`System.Memory.dll`, `CanRead`, `!CanSeek`, `!CanWrite`, streams multi-segment `ReadOnlySequence<byte>` without flattening).
- `System.IO.StringStream` (`System.Runtime.dll`, `CanRead`, `!CanSeek`, `!CanWrite`, `Encoding`, encodes `string` / `ReadOnlyMemory<char>` on demand without emitting a BOM preamble).

**Implementation & explicit XML contract (`Internal/Platform/StreamCompat.{cs,net10.cs,net11.cs}`, zero `#if NET*` in `src/`, zero new public overloads):**
- **Direct in-memory fast paths:** `StreamCompat.IsDirectMemoryWriteStream` enables `FastUtf8Buffer` (`ReflectionFastWrite.TrySerializeToStream`) and direct synchronous `SerializeAsync` completion for `MemoryStream` and `.NET 11` `WritableMemoryStream` (atomic `NotSupportedException` on overflow before mutating the caller buffer, zero `PooledStreamSink` / 16 KiB `ArrayPool` rent). `StreamCompat.IsDirectMemoryReadStream` enables zero-`PipeReader` bounded synchronous reads (`stackalloc` `<= 2048 B` or `ArrayPool<byte>.Shared`) in `DeserializeAsync(Stream, ...)` for `MemoryStream`, `ReadOnlyMemoryStream`, and `WritableMemoryStream`.
- **`WritableMemoryStream` read-back rule:** Because `WritableMemoryStream(Memory<byte>)` initializes `Length == buffer.Length`, callers reading back from a larger fixed buffer must call `stream.SetLength(written)` before seeking to `0`; otherwise trailing `0x00` bytes in the untouched tail are rejected per XML 1.0 §2.2.
- **`StringStream` XML 1.0 §4.3.3 / Appendix F.1 encoding rule (sync/async parity):** `StringStream` does not emit a BOM preamble. `Encoding.UTF8` and `Encoding.ASCII` work directly; `Encoding.Unicode` / `Encoding.BigEndianUnicode` succeed with an explicit leading `'\uFEFF'` BOM **or** a BOM-less explicit-endian XML declaration (`encoding="utf-16le"` / `encoding="utf-16be"` via Appendix F.1 `3C 00 3F 00` / `00 3C 00 3F`, aligned across sync `XmlStreamTextReader` and async `Utf8XmlReader`/`StreamingDeserializer`). Generic BOM-less `encoding="utf-16"` and bare BOM-less UTF-16 without an XML declaration are rejected per XML 1.0 §4.3.3. `Encoding.Latin1` requires `AllowLatin1AndWindows1252 = true` on sync routes; `Encoding.UTF32` is rejected under the strict UTF-8/UTF-16 profile.
- **Documented exclusions:** No private BCL field reflection / `UnsafeAccessor` is used against `ReadOnlyMemoryStream`/`WritableMemoryStream`/`ReadOnlySequenceStream`/`StringStream`. No new public `ReadOnlySequence<byte>` overloads were added to `XmlSerializer` (all four `.NET 11` types flow through existing `Stream` overloads, and `PipeReader.Create(ReadOnlySequence<byte>)` / `Utf8XmlReader(ReadOnlySequence<byte>)` already serve direct sequences, matching `System.Text.Json` 11).

**Same-machine allocation & latency comparison (`Release`, 400 warmup / 4,000 iters for `1,816 B` 64-item order; 50 warmup / 300 iters for `56,038 B` 2,000-item segmented order):**

| Workload | `.NET 10.0.8` Equivalent Adapter | `.NET 11.0.0` Equivalent Adapter | `.NET 11.0.0` Native Stream | Delta vs. Equivalent |
| --- | ---: | ---: | ---: | ---: |
| `Deserialize(ReadOnlyMemoryStream, SG)` (`1.8 KiB`) | `29.66 µs` / `5,096 B` *(MS ro)* | `29.33 µs` / `5,096 B` *(MS ro)* | `46.64 µs` / **`5,088 B`** | **`-8 B/op`** (no copy/pipe) |
| `DeserializeAsync(ReadOnlyMemoryStream, SG)` (`1.8 KiB`) | `31.96 µs` / `5,096 B` *(MS ro)* | `28.82 µs` / `5,096 B` *(MS ro)* | `53.36 µs` / **`5,088 B`** | **`-8 B/op`** *(vs `9,136 B` via `PipeReader`)* |
| `Serialize(WritableMemoryStream, SG)` (`1.8 KiB`) | `17.33 µs` / `64 B` *(MS buf)* | `13.84 µs` / `64 B` *(MS buf)* | **`13.44 µs` / `64 B`** | **`0 B`** serializer alloc |
| `SerializeAsync(WritableMemoryStream, SG)` (`1.8 KiB`) | `16.26 µs` / `88 B` *(MS buf)* | `13.60 µs` / `88 B` *(MS buf)* | **`13.40 µs` / `88 B`** | **`-1.5%`**, exact alloc parity |
| `Serialize(WritableMemoryStream, Refl)` (`1.8 KiB`) | `15.15 µs` / `88 B` *(MS buf)* | `12.32 µs` / `88 B` *(MS buf)* | **`12.44 µs` / `88 B`** | Exact `FastUtf8Buffer` parity |
| `SerializeAsync(WritableMemoryStream, Refl)` (`1.8 KiB`) | `15.46 µs` / `144 B` *(MS buf)* | `12.96 µs` / `144 B` *(MS buf)* | **`13.09 µs` / `144 B`** | Exact direct-memory parity |
| `DeserializeAsync(ReadOnlySequenceStream, SG)` (`1.8 KiB`, 8 segs) | `108.24 µs` / `9,120 B` *(custom seg)* | `88.48 µs` / `9,120 B` *(custom seg)* | **`75.45 µs`** / `9,136 B` | **`-14.7%`** vs. net11 custom (`-30.3%` vs. net10) |
| `DeserializeAsync(ReadOnlySequenceStream, SG)` (`56 KiB`, 14 segs) | — | `1,194.58 µs` / `201,384 B` *(`ToArray`)* | `1,868.48 µs` / **`149,496 B`** | **`-51,888 B (-25.8%)`** (no flattening) |
| `DeserializeAsync(StringStream(UTF8), SG)` (`56 KiB`) | — | `234.59 µs` / `201,384 B` *(`GetBytes`)* | `1,847.65 µs` / **`149,704 B`** | **`-51,680 B (-25.7%)`** *(use `Deserialize(string)` when not stream-bound)* |

## FHIR R4 directory conversion over Kestrel

The [ASP.NET Core bridge](../src/System.Text.Xml.Json.AspNetCore/README.md)
converts the supported profile directly between request and response pipes.
The comparison route materializes the same Bundle. On the original 500-entry
fixture, direct XML → JSON reduced managed allocation from 2,651,906 to
55,015 B/request. JSON → XML fell from 2,766,843 to 27,993 B/request,
though p95 latency increased from 7.967 to 8.952 ms.

The FHIR R4 measurements
used .NET 10.0.8 Release, one HTTP/2 request at a time and nine windows in
three processes. Medians include the client. Run `--fhir-transcode --verify`
on the integration benchmark host before measuring.

After the search results changed,
the same 500-entry comparison used 4,515,690 B/request for objects and 73,310
for direct XML → JSON. JSON → XML used 4,779,670 and 53,039 B/request respectively.
Compare within each fixture because the new messages contain more data.

## `.NET 11` Runtime Async V2 vs. Conventional Lowering

Multi-targeted all four runtime libraries (`System.Text.Xml`, `System.Net.Http.Xml`, `System.Text.Xml.AspNetCore`, `System.Text.Xml.CoreWCF`) to `net10.0;net11.0`, enabling `<Features Condition="'$(TargetFramework)' == 'net11.0' And '$(UseRuntimeAsync)' != 'false'">$(Features);runtime-async=on</Features>` strictly on `net11.0` under pinned SDK `11.0.100` (Roslyn `5.12.0-1.26529.118`).

**Assembly size & metadata impact (`Release` build, `net11.0` `runtime-async=on` vs. `net10.0` / `net11.0` conventional lowering):**
- `System.Text.Xml.dll`: `791,552 B` vs. `968,192 B` (**`-176,640 B` / `-18.2%`**); **`117`** methods emit `MethodImplAttributes.Async` (`0x2000`), **`0`** compiler `AsyncStateMachineAttribute` structs remain (`0` `AsyncIteratorStateMachineAttribute` in core; `async IAsyncEnumerable<T>` methods in `System.Net.Http.Xml` remain compiler-lowered).
- `System.Net.Http.Xml.dll`: `39,424 B` vs. `54,784 B` (**`-15,360 B` / `-28.0%`**).
- `System.Text.Xml.AspNetCore.dll`: `21,504 B` vs. `24,576 B` (**`-3,072 B` / `-12.5%`**).

**Same-machine controlled async streaming benchmark (`Release`, 500 warmup / 5,000 measured iterations, `2,837 B` 64-item unwrapped XML payload, yielding 512 B stream chunks):**

| Workload | `net11.0` Runtime Async (`11.0.0`, `117` async methods) | `net11.0` Conventional Control (`11.0.0`, `UseRuntimeAsync=false`, `0` async methods) | Separate `net10.0` Baseline (`10.0.8`) |
| --- | ---: | ---: | ---: |
| `DeserializeAsync(YieldingStream, SG)` | `120.68 µs/op` / `13,560 B/op` | `107.00 µs/op` / `13,640 B/op` | `126.07 µs/op` / `13,640 B/op` |
| `SerializeAsync(YieldingStream, SG)` | **`22.39 µs/op`** / `781 B/op` | `23.79 µs/op` / `783 B/op` | `24.66 µs/op` / `783 B/op` |
| `PipeRoundTrip(SG)` | `121.56 µs/op` / `12,112 B/op` | `110.68 µs/op` / `12,112 B/op` | `102.43 µs/op` / `11,424 B/op` |
| `DeserializeAsync(YieldingStream, Refl)` | **`125.83 µs/op`** / `13,672 B/op` | `141.16 µs/op` / `13,743 B/op` | `72.42 µs/op` / `13,744 B/op` |

*Takeaway:* On `.NET 11.0.0`, Runtime Async V2 delivers substantial assembly size reduction (`-12.5%` to `-28.0%`), modest per-op allocation reductions (`-2` to `-80 B/op`) on short single-stream microbenchmarks, cleaner live stack traces, and zero-warning NativeAOT compatibility (`RUNTIME 11.0.0 aot` `PASS aot-gate`), while micro-latency varies by shape (`-5.9%` to `-10.9%` faster on `SerializeAsync` SG and `DeserializeAsync` Refl; `+9.8%` to `+12.8%` slower on tight yielding SG `DeserializeAsync`/`Pipe` loops compared to conventional lowering on `.NET 11.0.0`).

### Kestrel ASP.NET Core MVC E2E Comparison (`e113d94`, `.NET 10.0.8` vs. `.NET 11.0.0` Conventional vs. `.NET 11.0.0` Runtime Async V2)

**Verified runtime metadata per build (`Release`, Linux CachyOS `x86_64`, `DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1`, loopback Kestrel HTTP/1.1, `AllowSynchronousIO = false`):**
- `net10` (`.NET 10.0.8`): `System.Text.Xml.dll = 968,192 B`, `MethodImplAttributes.Async` counts `STX=0, AspNetCore=0, App=0`.
- `net11-conv` (`.NET 11.0.0`, `UseRuntimeAsync=false` control): `System.Text.Xml.dll = 968,192 B`, `STX=0, AspNetCore=0, App=0`.
- `net11-ra` (`.NET 11.0.0`, `runtime-async=on`): `System.Text.Xml.dll = 791,552 B`, `STX=117, AspNetCore=2, App=18`.

| Mode | Workload | Op (`c`) | `.NET 10.0.8` (`req/s` / `B/req`) | `.NET 11.0.0` Conv (`req/s` / `B/req`) | `.NET 11.0.0` RA (`req/s` / `B/req`) | Throughput (`RA/10` / `RA/11c`) | Alloc Delta (`RA - 11c`) | Isolated Peak RSS (`net10` / `11c` / `11ra` KiB) |
| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `stx-sourcegen` | `flat` | POST (`1`) | `20,959.4` / `7,081 B` | `18,682.2` / `7,041 B` | `17,074.3` / **`6,810 B`** | `0.81×` / `0.91×` | **`-231 B` (`-3.3%`)** | — |
| `stx-sourcegen` | `flat` | POST (`4`) | `63,351.9` / `7,089 B` | `62,636.2` / `7,042 B` | `61,749.9` / **`6,810 B`** | `0.97×` / `0.99×` | **`-232 B` (`-3.3%`)** | — |
| `stx-sourcegen` | `order-10` | POST (`1`) | `16,765.5` / `9,219 B` | `15,397.8` / `9,181 B` | `13,638.1` / **`8,949 B`** | `0.81×` / `0.89×` | **`-232 B` (`-2.5%`)** | — |
| `stx-sourcegen` | `order-10` | GET (`1`) | `25,054.6` / `6,419 B` | `20,848.0` / `6,380 B` | `20,114.3` / **`6,228 B`** | `0.80×` / `0.96×` | **`-152 B` (`-2.4%`)** | — |
| `stx-sourcegen` | `order-256` | POST (`1`) | `2,353.3` / `95,936 B` | `2,400.0` / `95,954 B` | `2,312.2` / **`95,535 B`** | `0.98×` / `0.96×` | **`-419 B` (`-0.4%`)** | — |
| `stx-sourcegen` | `order-256` | GET (`1`) | `9,068.8` / `7,053 B` | `7,900.2` / `7,027 B` | `7,345.0` / **`6,653 B`** | `0.81×` / `0.93×` | **`-374 B` (`-5.3%`)** | — |
| `stx-sourcegen` | `order-1mb` | POST (`1`) | `110.4` / `2.39 MB` | `114.0` / `2.39 MB` | **`115.8`** / **`2.38 MB`** | **`1.05×`** / **`1.02×`** | **`-8,875 B` (`-0.4%`)** | `121,524` / `114,332` / **`114,652`** |
| `stx-sourcegen` | `order-1mb` | GET (`1`) | `841.1` / `25,969 B` | `773.5` / `27,027 B` | `711.5` / **`18,305 B`** | `0.85×` / `0.92×` | **`-8,722 B` (`-32.3%`)** | `90,272` / `87,200` / **`86,604`** |
| `stx-sourcegen` | `order-10mb` | POST (`1`) | `9.5` / `24.52 MB` | `9.4` / `24.53 MB` | `9.3` / **`24.45 MB`** | `0.98×` / `0.99×` | **`-88,387 B` (`-0.3%`)** | `207,348` / `215,192` / **`207,108`** |
| `stx-sourcegen` | `order-10mb` | GET (`1`) | `83.5` / `206,153 B` | `78.0` / `216,796 B` | `78.4` / **`127,946 B`** | `0.94×` / **`1.01×`** | **`-88,850 B` (`-41.0%`)** | `101,976` / `103,512` / **`102,820`** |
| `stx-reflection` | `flat` | POST (`1`) | `17,266.9` / `6,897 B` | `15,512.3` / `6,857 B` | `15,457.4` / **`6,625 B`** | `0.90×` / `1.00×` | **`-232 B` (`-3.4%`)** | — |
| `stx-reflection` | `flat` | POST (`4`) | `57,149.1` / `6,901 B` | `53,380.2` / `6,857 B` | `52,877.5` / **`6,630 B`** | `0.93×` / `0.99×` | **`-227 B` (`-3.3%`)** | — |
| `stx-reflection` | `order-10` | POST (`1`) | `12,561.5` / `9,450 B` | `14,157.2` / `9,411 B` | `13,215.1` / **`9,179 B`** | **`1.05×`** / `0.93×` | **`-232 B` (`-2.5%`)** | — |
| `stx-reflection` | `order-10` | GET (`1`) | `19,473.9` / `6,458 B` | `18,282.4` / `6,419 B` | `16,829.6` / **`6,268 B`** | `0.86×` / `0.92×` | **`-151 B` (`-2.4%`)** | — |
| `stx-reflection` | `order-256` | POST (`1`) | `1,031.1` / `96,121 B` | `928.1` / `96,201 B` | `948.6` / **`95,783 B`** | `0.92×` / **`1.02×`** | **`-418 B` (`-0.4%`)** | — |
| `stx-reflection` | `order-256` | GET (`1`) | `9,994.3` / `7,112 B` | `9,087.8` / `7,164 B` | `9,095.2` / **`6,824 B`** | `0.91×` / **`1.00×`** | **`-340 B` (`-4.7%`)** | — |
| `stx-reflection` | `order-1mb` | POST (`1`) | `105.0` / `2.39 MB` | `108.4` / `2.39 MB` | `102.4` / **`2.38 MB`** | `0.98×` / `0.94×` | **`-9,551 B` (`-0.4%`)** | `123,036` / `117,636` / **`116,916`** |
| `stx-reflection` | `order-1mb` | GET (`1`) | `716.9` / `26,314 B` | `686.5` / `28,529 B` | `617.8` / **`18,541 B`** | `0.86×` / `0.90×` | **`-9,988 B` (`-35.0%`)** | `95,316` / `92,396` / **`92,196`** |
| `stx-reflection` | `order-10mb` | POST (`1`) | `8.9` / `24.54 MB` | `9.2` / `24.54 MB` | `8.7` / **`24.45 MB`** | `0.98×` / `0.95×` | **`-87,208 B` (`-0.3%`)** | `209,168` / `207,756` / `212,112` |
| `stx-reflection` | `order-10mb` | GET (`1`) | `72.8` / `206,284 B` | `74.0` / `216,944 B` | `68.4` / **`127,101 B`** | `0.94×` / `0.92×` | **`-89,843 B` (`-41.4%`)** | `107,488` / `109,076` / **`108,108`** |
| `native` *(control)* | `flat` | POST (`1`) | `5,243.7` / `38,597 B` | `5,492.0` / `38,428 B` | `5,585.3` / `38,301 B` | `1.07×` / `1.02×` | `-127 B` (`-0.3%`) | — |
| `native` *(control)* | `order-10` | GET (`1`) | `6,210.0` / `22,081 B` | `6,173.6` / `22,049 B` | `6,405.2` / `21,929 B` | `1.03×` / `1.04×` | `-120 B` (`-0.5%`) | — |
| `native` *(control)* | `order-256` | POST (`1`) | `289.2` / `242,062 B` | `249.4` / `243,163 B` | `260.1` / `242,981 B` | `0.90×` / `1.04×` | `-182 B` (`-0.1%`) | — |
| `native` *(control)* | `order-1mb` | GET (`1`) | `231.3` / `269,448 B` | `247.7` / `273,291 B` | `251.3` / `268,938 B` | `1.09×` / `1.01×` | `-4,353 B` (`-1.6%`) | `102,152` / `97,532` / `97,636` |

*E2E Takeaway:* Across all **20/20** STX ASP.NET Core workloads, `.NET 11.0.0` Runtime Async V2 reduces managed heap allocations relative to both `.NET 11.0.0` conventional lowering and `.NET 10.0.8` — cutting multi-megabyte streaming GET allocations by **`-32.3%` to `-41.4%`** (`-8.7` to `-10.0 KB` on `1 MiB` GET; `-88.9` to `-89.8 KB` on `10 MiB` GET, with roughly half attributed to STX's server streaming path and half to the `net11` client drain loop based on the `native order-1mb GET` control of `-4.4 KB`) and cutting small RPC allocations by **`-151` to `-232 B/req`** (`-2.4%` to `-3.4%`). Isolated Peak RSS also drops `3–7 MiB` on `order-1mb` workloads under `.NET 11.0.0`. Throughput on `.NET 11.0.0` RA is within `0.89×–1.02×` of `.NET 11.0.0` conventional lowering (and `0.80×–1.05×` of `.NET 10.0.8`, where `.NET 11.0.0` conventional itself trails `.NET 10.0.8` by `~3%–18%` on several tight loopback Kestrel endpoints).

## Source-Generated Chunked `PipeWriter` Streaming E2E Benchmarks

Added `XmlSerializerContext.TrySerializeAsync(Type, object?, PipeWriter, CancellationToken, out Task?)`, `PipeStreamingHelper`, and declarative `SourceWriter`-based chunked `PipeWriter` streaming code generation (`XmlSerializerGenerator.PipeStream.cs`). Large collection and `byte[]` Base64 responses now stream directly into `PipeWriter.GetSpan(DefaultBufferSize)` segments in synchronous zero-copy batches (`writer.Advance`) with threshold flushing and zero per-item heap allocation, while small payloads take a synchronous single-flush path without allocating an async state machine.

**Measurement environment:** Release (`-c Release`), `.NET 10.0.8`, Linux CachyOS `x86_64`, loopback Kestrel HTTP/1.1 (Core ASP.NET Core MVC: 30 rows; Sequoia FHIR R4 Directory: 21 rows).

### Source-Gen Streaming GET Highlights

| Suite & Workload | Native (`req/s` / `MiB/s` / `B/req`) | STX Reflection (`req/s` / `vs Native` / `B/req`) | STX Source-Gen (`req/s` / `vs Native` / `MiB/s` / `B/req`) |
| --- | ---: | ---: | ---: |
| `aspnetcore` `order-10` GET | `4,273.1` / `7.3` / `21.5 KB` | `9,799.0` (`2.29×`) / `6.3 KB` (`0.29×`) | **`17,268.1` (`4.04×`)** / `27.7` / **`6.3 KB` (`0.29×`)** |
| `aspnetcore` `order-256` GET | `2,012.0` / `74.0` / `31.6 KB` | `6,413.1` (`3.19×`) / `6.9 KB` (`0.22×`) | **`9,901.3` (`4.92×`)** / `363.5` / **`6.6 KB` (`0.21×`)** |
| `aspnetcore` `order-1mb` GET | `189.4` / `204.4` / `264.5 KB` | `589.6` (`3.11×`) / `23.8 KB` (`0.09×`) | **`731.9` (`3.87×`)** / **`789.9`** / **`20.5 KB` (`0.08×`)** *(was `446.3 KB`, `1.65×`)* |
| `aspnetcore` `order-10mb` GET | `20.5` / `223.1` / `2.38 MB` | `88.8` (`4.32×`) / `197.0 KB` (`0.08×`) | **`72.2` (`3.51×`)** / **`784.2`** / **`181.4 KB` (`0.07×`)** *(was `4.41 MB`, `1.78×`)* |
| `fhir-aspnetcore` `bundle-50` GET | `410.1` / `33.8` / `29.0 KB` | `498.0` (`1.21×`) / `12.3 KB` (`0.43×`) | **`2,019.1` (`4.92×`)** / `166.3` / **`8.5 KB` (`0.29×`)** |
| `fhir-aspnetcore` `bundle-500` GET | `47.0` / `38.7` / `50.8 KB` | `117.8` (`2.51×`) / `50.5 KB` (`1.00×`) | **`246.6` (`5.24×`)** / `202.7` / **`20.3 KB` (`0.40×`)** *(was `50.8 KB`, `0.99×`)* |
| `fhir-aspnetcore` `bundle-5000` GET | `6.7` / `55.0` / `270.2 KB` | `27.0` (`4.04×`) / `440.7 KB` (`1.63×`) | **`63.3` (`9.48×`)** / **`521.0`** / **`134.7 KB` (`0.50×`)** *(was `440.3 KB`, `1.64×`)* |

## Streaming Deserialization & Direct CoreWCF Bridging E2E Benchmarks (`3813ef9`)

**Measured source:** `3813ef96074070f78af8543799220f7e2f120f15` (Release build `-c Release`, `0` compiler warnings / `0` errors), landing four streaming and CoreWCF optimizations:
1. **Zero-overhead `StreamingDeserializer` + per-token multi-segment SIMD `Utf8XmlReader` (`949b66b`):** Incremental streaming `PipeReader` deserialization without full-body `ToArray()` materialization, plus multi-segment SIMD UTF-8 scanning.
2. **Compiled unwrapped pull readers, `[XmlText] byte[]`, & bounded HTTP fast path (`aa6f0c5`):** Single-pass compiled UTF-8 pull deserializers for unwrapped repeated sibling collections and attribute-heavy graphs (`ReflectionFastRead.Compiled`), zero-copy `[XmlText] byte[]` Base64 fast path, and bounded `<= 128 KiB` known-`ContentLength` contiguous `ArrayPool<byte>` fast path in `System.Net.Http.Xml`.
3. **CoreWCF `StxXmlSerializer` fast-mode namespace relaxation, `WriteBase64`/`ReadContentAsBase64`, & flat namespace stack (`c4d15c7`):** Enabled direct fast mode for multi-namespace TEFCA/Carequality contracts (`Iti38`, `Iti39`, `Iti80`, `WsseSecurity`), routed binary payloads through `CoreXmlWriter.WriteBase64`/`CoreXmlReader.ReadContentAsBase64`, and replaced dictionary-based namespace scoping with flat depth-indexed frames.
4. **Direct `CoreXmlWriter`/`CoreXmlReader` CoreWCF bridge with `XmlDictionaryString` atom caching (`3813ef9`):** Added `XmlSerializerContext.TrySerialize(Type, object?, CoreXmlWriter)` and `TryDeserialize(Type, CoreXmlReader, out object?)` with JIT-compiled reflection (`ReflectionFastWrite.CoreWriter`, `ReflectionFastRead.CoreReader`) and compile-time source-generated (`XmlSerializerGenerator.CoreWriter`, `XmlSerializerGenerator.CoreReader`) adapters over pooled `XmlDictionaryCoreXmlWriter` / part-scoped `XmlDictionaryCoreXmlReader`, eliminating the intermediate UTF-8 buffer and `WriteRaw(char[])` chunk string allocations on CoreWCF SOAP 1.1/1.2 messages.

**Data hygiene:** 100% synthetic/bogus payloads (`urn:oid:2.16.840.1.113883.3.99997.*`, `2.16.840.1.113883.3.99998.*`, `2.16.840.1.113883.3.99999.*`, `https://example.invalid/...`, `555-01xx` phone numbers, zero real PHI/directory data, zero copyrighted XSD/WSDL redistribution).

**Environment:** SDK `10.0.300`, runtime `.NET 10.0.8` `X64 RyuJIT`, Linux CachyOS `x86_64`, `DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1`, sequential isolated runs per suite, loopback Kestrel HTTP/1.1 (`AllowSynchronousIO = false`) and CoreWCF (`BasicHttpBinding` / `CustomBinding` `Soap12WSAddressing10`).

**Reproducible harness commands (114 rows total across 3 suites; earlier `ebb8127` and `261ff1f` baselines preserved below):**
- Healthcare interoperability (69 rows):
  ```bash
  DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1 \
  dotnet run --project benchmarks/System.Text.Xml.IntegrationBenchmarks/System.Text.Xml.IntegrationBenchmarks.csproj -c Release -p:TargetFrameworks=net10.0 --no-build -- --run-all --suite healthcare --commit "$(git rev-parse --short HEAD)" --csv "$(mktemp -d)/healthcare-e2e-summary.csv"
  ```
- Core ASP.NET Core MVC (30 rows):
  ```bash
  DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1 \
  dotnet run --project benchmarks/System.Text.Xml.IntegrationBenchmarks/System.Text.Xml.IntegrationBenchmarks.csproj -c Release -p:TargetFrameworks=net10.0 --no-build -- --run-all --suite aspnetcore --commit "$(git rev-parse --short HEAD)" --csv "$(mktemp -d)/aspnetcore-e2e-summary.csv"
  ```
- Core CoreWCF SOAP 1.1 (15 rows):
  ```bash
  DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1 \
  dotnet run --project benchmarks/System.Text.Xml.IntegrationBenchmarks/System.Text.Xml.IntegrationBenchmarks.csproj -c Release -p:TargetFrameworks=net10.0 --no-build -- --run-all --suite corewcf --commit "$(git rev-parse --short HEAD)" --csv "$(mktemp -d)/corewcf-e2e-summary.csv"
  ```

### `3813ef9` Headline Summary (76 STX rows across 38 E2E workloads)
- **Source-Gen (`stx-sourcegen`):** Beats Native `System.Xml` in throughput on **38/38 workloads (`100%`)** — **23/23 healthcare** (`1.26×`–`8.94×` Native), **10/10 core ASP.NET Core** (`2.20×`–`7.31×` Native), and **5/5 core CoreWCF** (`2.27×`–`2.69×` Native).
- **Reflection (`stx-reflection`):** Beats Native `System.Xml` in throughput on **37/38 workloads (`97.4%`)** — **10/10 core ASP.NET Core** (`2.83×`–`5.12×`), **5/5 core CoreWCF** (`1.08×`–`2.28×`), and **22/23 healthcare** (`1.04×`–`8.33×`). On the sole `0.94×` reflection row (`cq-aspnetcore iti39-unwrap-ccda250k`), per-request allocations still dropped **`-75.5%`** vs `ebb8127` (`3.65 MB` -> `893.4 KB`, `0.72×` Native) and source-gen reached **`2.45×` Native**.
- **Allocations:** **44/46 healthcare STX rows** now allocate **less** than Native (`0.09×`–`0.99×` Native; only `fhir-aspnetcore bundle-5000 GET` remains `1.64×` Native at `440.3–440.4 KB` for an `8.63 MB` streaming payload while running `2.43×`–`3.09×` faster with `~331×`–`395×` lower TTFB). Every previously flagged `ebb8127` allocation/CoreWCF hotspot (`iti38-50`, `xua-iti38-50`, `iti80-250k`, `xua-iti39-ccda250k`, `ccda-*`, `fhir-* POST`, `fhir-httpclient sync-50`, `corewcf order-256`/`order-1mb`) is now **both faster and lower-allocation** than Native, except `corewcf order-256` reflection at near-parity (`1.02×` alloc; source-gen `0.95×`) and `corewcf order-1mb` (`1.01×`–`1.04×` alloc with lower Peak RSS).

### `ebb8127` -> `3813ef9` Before/After Delta on Targeted Hotspots

| Workload | Reflection Throughput vs Native (`ebb8127` -> `3813ef9`) | Source-Gen Throughput vs Native (`ebb8127` -> `3813ef9`) | Source-Gen Managed Alloc (`ebb8127` -> `3813ef9`, Delta) |
| --- | ---: | ---: | ---: |
| `tefca-aspnetcore` `iti80-250k` (POST) | `1.54×` -> **`5.13×`** | `1.82×` -> **`4.83×`** | `2.96 MB` (`0.98×`) -> **`271.3 KB` (`0.09×`)** (`-90.8%`) |
| `tefca-corewcf` `iti38-50` (SOAP12) | `0.34×` -> **`1.04×`** | `0.98×` -> **`1.37×`** | `784.3 KB` (`22.87×`) -> **`20.9 KB` (`0.61×`)** (`-97.3%`) |
| `tefca-corewcf` `iti39-250k` (SOAP12) | `0.98×` -> **`1.20×`** | `1.07×` -> **`1.26×`** | `1.22 MB` (`2.18×`) -> **`548.3 KB` (`0.98×`)** (`-55.0%`) |
| `tefca-corewcf` `iti80-250k` (SOAP12) | `0.43×` -> **`1.32×`** | `0.68×` -> **`1.37×`** | `4.20 MB` (`1.91×`) -> **`832.8 KB` (`0.38×`)** (`-80.2%`) |
| `cq-aspnetcore` `ccda-30k` (POST) | `1.60×` -> **`5.40×`** | `1.59×` -> **`5.72×`** | `271.6 KB` (`1.80×`) -> **`89.0 KB` (`0.59×`)** (`-67.2%`) |
| `cq-aspnetcore` `ccda-250k` (POST) | `1.50×` -> **`5.01×`** | `1.59×` -> **`5.14×`** | `2.11 MB` (`2.85×`) -> **`639.4 KB` (`0.86×`)** (`-69.7%`) |
| `cq-aspnetcore` `ccda-1.5mb` (POST) | `1.43×` -> **`3.11×`** | `1.48×` -> **`3.61×`** | `13.11 MB` (`3.05×`) -> **`3.96 MB` (`0.92×`)** (`-69.8%`) |
| `cq-aspnetcore` `iti39-unwrap-ccda250k` (POST) | `1.12×` -> `0.94×` | `1.24×` -> **`2.45×`** | `3.57 MB` (`2.86×`) -> **`876.9 KB` (`0.70×`)** (`-75.4%`) |
| `cq-corewcf` `xua-iti55` (SOAP12) | `0.82×` -> **`1.47×`** | `0.86×` -> **`1.89×`** | `78.2 KB` (`0.67×`) -> **`41.0 KB` (`0.35×`)** (`-47.5%`) |
| `cq-corewcf` `xua-iti38-50` (SOAP12) | `0.31×` -> **`1.69×`** | `0.32×` -> **`2.08×`** | `828.3 KB` (`7.14×`) -> **`37.2 KB` (`0.32×`)** (`-95.5%`) |
| `cq-corewcf` `xua-iti39-ccda250k` (SOAP12) | `0.61×` -> **`1.22×`** | `0.61×` -> **`1.28×`** | `1.27 MB` (`1.97×`) -> **`561.4 KB` (`0.87×`)** (`-55.8%`) |
| `fhir-aspnetcore` `bundle-50` (POST) | `1.35×` -> **`2.62×`** | `1.46×` -> **`2.86×`** | `975.1 KB` (`3.17×`) -> **`255.3 KB` (`0.83×`)** (`-73.8%`) |
| `fhir-aspnetcore` `bundle-500` (POST) | `1.32×` -> **`2.77×`** | `1.41×` -> **`3.09×`** | `9.63 MB` (`3.85×`) -> **`2.43 MB` (`0.97×`)** (`-74.8%`) |
| `fhir-aspnetcore` `bundle-5000` (POST) | `1.11×` -> **`2.62×`** | `1.16×` -> **`2.92×`** | `96.31 MB` (`3.93×`) -> **`24.26 MB` (`0.99×`)** (`-74.8%`) |
| `fhir-httpclient` `sync-50` (GET+DESER) | `0.85×` -> **`1.45×`** | `0.96×` -> **`1.62×`** | `973.9 KB` (`1.99×`) -> **`254.1 KB` (`0.51×`)** (`-73.9%`) |

### 1. Healthcare Interoperability — TEFCA / QHIN (`ITI-55`, `ITI-38`, `ITI-39`, `ITI-80`, `3813ef9`)

| Suite & Workload | Op | Native (`req/s` / `MiB/s` / `p50` / `B/req`) | STX Reflection (`req/s` / `vs Native` / `MiB/s` / `p50` / `B/req`) | STX Source-Gen (`req/s` / `vs Native` / `MiB/s` / `p50` / `B/req`) |
| --- | --- | ---: | ---: | ---: |
| `tefca-aspnetcore` `iti55-pd` (~2.4 KB / 2.8 KB) | POST | `3,330.8` / `16.9` / `0.286 ms` / `50.4 KB` | **`4,376.4` (`1.31×`)** / `21.8` / `0.221 ms` / **`11.9 KB` (`0.24×`)** | **`5,324.5` (`1.60×`)** / `26.5` / `0.182 ms` / **`11.8 KB` (`0.23×`)** |
| `tefca-aspnetcore` `iti38-50` (~1 KB / 128 KB) | POST | `480.7` / `59.0` / `1.948 ms` / `50.6 KB` | **`720.1` (`1.50×`)** / `88.3` / `1.317 ms` / **`12.5 KB` (`0.25×`)** | **`900.4` (`1.87×`)** / `110.4` / `1.085 ms` / **`11.6 KB` (`0.23×`)** |
| `tefca-aspnetcore` `iti39-30k` (~334 B / 40 KB) | POST | `1,786.1` / `69.5` / `0.545 ms` / `39.2 KB` | **`5,518.8` (`3.09×`)** / `214.3` / `0.175 ms` / **`7.9 KB` (`0.20×`)** | **`5,786.2` (`3.24×`)** / `224.7` / `0.167 ms` / **`7.8 KB` (`0.20×`)** |
| `tefca-aspnetcore` `iti39-250k` (~334 B / 334 KB) | POST | `359.1` / `114.4` / `2.745 ms` / `41.0 KB` | **`2,991.6` (`8.33×`)** / `952.9` / `0.329 ms` / **`12.9 KB` (`0.32×`)** | **`3,210.7` (`8.94×`)** / **`1,022.7`** / `0.310 ms` / **`12.7 KB` (`0.31×`)** |
| `tefca-aspnetcore` `iti80-250k` (~337 KB / 238 B) | POST | `475.0` / `152.9` / `2.069 ms` / `3.02 MB` | **`2,436.4` (`5.13×`)** / `784.0` / `0.405 ms` / **`271.2 KB` (`0.09×`)** | **`2,294.3` (`4.83×`)** / `738.2` / `0.436 ms` / **`271.3 KB` (`0.09×`)** |
| `tefca-corewcf` `iti55-pd` (~2.8 KB / 3.1 KB) | SOAP12 | `2,955.5` / `16.7` / `0.331 ms` / `34.8 KB` | **`3,749.8` (`1.27×`)** / `20.9` / `0.258 ms` / **`25.7 KB` (`0.74×`)** | **`4,118.5` (`1.39×`)** / `22.9` / `0.233 ms` / **`25.5 KB` (`0.73×`)** |
| `tefca-corewcf` `iti38-50` (~1.4 KB / 128 KB) | SOAP12 | `898.0` / `110.4` / `1.078 ms` / `34.1 KB` | **`936.8` (`1.04×`)** / `115.3` / `1.034 ms` / **`21.2 KB` (`0.62×`)** | **`1,227.1` (`1.37×`)** / `150.8` / `0.764 ms` / **`20.9 KB` (`0.61×`)** |
| `tefca-corewcf` `iti39-250k` (~680 B / 334 KB) | SOAP12 | `1,806.5` / `576.6` / `0.570 ms` / `561.5 KB` | **`2,167.2` (`1.20×`)** / `691.8` / `0.446 ms` / **`545.0 KB` (`0.97×`)** | **`2,283.6` (`1.26×`)** / **`728.7`** / `0.423 ms` / **`548.3 KB` (`0.98×`)** |
| `tefca-corewcf` `iti80-250k` (~338 KB / 491 B) | SOAP12 | `355.3` / `114.6` / `2.759 ms` / `2.19 MB` | **`468.4` (`1.32×`)** / `151.1` / `2.003 ms` / **`822.2 KB` (`0.38×`)** | **`487.4` (`1.37×`)** / `157.2` / `1.969 ms` / **`832.8 KB` (`0.38×`)** |

### 2. Healthcare Interoperability — Carequality Network (C-CDA R2.1 & CoreWCF SOAP 1.2 + XUA/SAML 2.0, `3813ef9`)

| Suite & Workload | Op | Native (`req/s` / `MiB/s` / `p50` / `B/req`) | STX Reflection (`req/s` / `vs Native` / `MiB/s` / `p50` / `B/req`) | STX Source-Gen (`req/s` / `vs Native` / `MiB/s` / `p50` / `B/req`) |
| --- | --- | ---: | ---: | ---: |
| `cq-aspnetcore` `ccda-30k` (~31 KB) | POST | `408.0` / `24.1` / `2.338 ms` / `150.7 KB` | **`2,203.7` (`5.40×`)** / `130.0` / `0.434 ms` / **`89.4 KB` (`0.59×`)** | **`2,332.1` (`5.72×`)** / `137.6` / `0.423 ms` / **`89.0 KB` (`0.59×`)** |
| `cq-aspnetcore` `ccda-250k` (~252 KB) | POST | `77.6` / `37.3` / `12.509 ms` / `741.7 KB` | **`389.1` (`5.01×`)** / `187.1` / `2.496 ms` / **`639.7 KB` (`0.86×`)** | **`398.9` (`5.14×`)** / `191.8` / `2.428 ms` / **`639.4 KB` (`0.86×`)** |
| `cq-aspnetcore` `ccda-1.5mb` (~1.57 MB) | POST | `20.8` / `62.3` / `47.681 ms` / `4.32 MB` | **`64.5` (`3.11×`)** / `193.5` / `15.538 ms` / **`3.96 MB` (`0.92×`)** | **`75.0` (`3.61×`)** / `225.0` / `12.720 ms` / **`3.96 MB` (`0.92×`)** |
| `cq-aspnetcore` `iti39-unwrap-ccda250k` (~337 KB -> 252 KB) | POST | `190.5` / `107.0` / `4.822 ms` / `1.25 MB` | `178.8` (`0.94×`) / `100.4` / `5.476 ms` / **`893.4 KB` (`0.72×`)** | **`467.3` (`2.45×`)** / `262.3` / `2.093 ms` / **`876.9 KB` (`0.70×`)** |
| `cq-corewcf` `xua-iti55` (~6.7 KB + SAML 2.0) | SOAP12 | `2,369.7` / `22.1` / `0.411 ms` / `116.6 KB` | **`3,488.9` (`1.47×`)** / `32.3` / `0.281 ms` / **`42.3 KB` (`0.36×`)** | **`4,486.3` (`1.89×`)** / `41.5` / `0.214 ms` / **`41.0 KB` (`0.35×`)** |
| `cq-corewcf` `xua-iti38-50` (~5.2 KB / 128 KB) | SOAP12 | `615.7` / `78.0` / `1.291 ms` / `117.0 KB` | **`1,040.0` (`1.69×`)** / `131.8` / `0.924 ms` / **`39.5 KB` (`0.34×`)** | **`1,282.4` (`2.08×`)** / `162.3` / `0.753 ms` / **`37.2 KB` (`0.32×`)** |
| `cq-corewcf` `xua-iti39-ccda250k` (~4.5 KB / 337 KB) | SOAP12 | `1,127.1` / `367.1` / `0.850 ms` / `645.8 KB` | **`1,377.6` (`1.22×`)** / `448.7` / `0.692 ms` / **`562.4 KB` (`0.87×`)** | **`1,441.0` (`1.28×`)** / **`469.2`** / `0.676 ms` / **`561.4 KB` (`0.87×`)** |

### 3. Healthcare Interoperability — Sequoia FHIR R4 Directory (`application/fhir+xml` & `HttpClient` Sync, `3813ef9`)

| Suite & Workload | Op | Native (`req/s` / `MiB/s` / `p50` / `TTFB` / `B/req`) | STX Reflection (`req/s` / `vs Native` / `MiB/s` / `p50` / `TTFB` / `B/req`) | STX Source-Gen (`req/s` / `vs Native` / `MiB/s` / `p50` / `TTFB` / `B/req`) |
| --- | --- | ---: | ---: | ---: |
| `fhir-aspnetcore` `bundle-50` (~86 KB) | GET | `1,067.9` / `88.0` / `0.888 ms` / `0.858 ms` / `28.5 KB` | **`2,290.3` (`2.15×`)** / `188.6` / `0.414 ms` / **`0.150 ms`** / **`12.5 KB` (`0.44×`)** | **`3,070.2` (`2.88×`)** / **`252.8`** / `0.317 ms` / **`0.118 ms`** / **`11.9 KB` (`0.42×`)** |
| `fhir-aspnetcore` `bundle-500` (~862 KB) | GET | `125.1` / `102.8` / `7.896 ms` / `7.447 ms` / `51.3 KB` | **`334.0` (`2.67×`)** / `274.5` / `2.940 ms` / **`0.144 ms`** / **`50.8 KB` (`0.99×`)** | **`421.9` (`3.37×`)** / **`346.8`** / `2.338 ms` / **`0.117 ms`** / **`50.8 KB` (`0.99×`)** |
| `fhir-aspnetcore` `bundle-5000` (~8.63 MB) | GET | `13.8` / `113.7` / `72.263 ms` / `68.448 ms` / `268.2 KB` | **`33.6` (`2.43×`)** / `276.7` / `29.768 ms` / **`0.207 ms`** / `440.4 KB` (`1.64×`) | **`42.6` (`3.09×`)** / **`351.1`** / `23.177 ms` / **`0.173 ms`** / `440.3 KB` (`1.64×`) |
| `fhir-aspnetcore` `bundle-50` (~86 KB) | POST | `291.0` / `48.0` / `3.397 ms` / `3.368 ms` / `307.2 KB` | **`761.7` (`2.62×`)** / `125.5` / `1.286 ms` / `0.961 ms` / **`255.9 KB` (`0.83×`)** | **`831.9` (`2.86×`)** / `137.0` / `1.192 ms` / `0.953 ms` / **`255.3 KB` (`0.83×`)** |
| `fhir-aspnetcore` `bundle-500` (~862 KB) | POST | `32.7` / `53.7` / `30.413 ms` / `29.979 ms` / `2.50 MB` | **`90.5` (`2.77×`)** / `148.8` / `10.742 ms` / `7.754 ms` / **`2.43 MB` (`0.97×`)** | **`100.9` (`3.09×`)** / `165.8` / `9.491 ms` / `6.976 ms` / **`2.43 MB` (`0.97×`)** |
| `fhir-aspnetcore` `bundle-5000` (~8.63 MB) | POST | `3.3` / `53.7` / `305.451 ms` / `301.418 ms` / `24.48 MB` | **`8.5` (`2.62×`)** / `140.5` / `115.949 ms` / `85.677 ms` / **`24.26 MB` (`0.99×`)** | **`9.5` (`2.92×`)** / `156.7` / `103.644 ms` / `80.193 ms` / **`24.26 MB` (`0.99×`)** |
| `fhir-httpclient` `sync-50` (~86 KB) | GET+DESER | `637.9` / — / `1.533 ms` / — / `503.6 KB` | **`924.8` (`1.45×`)** / — / `1.020 ms` / — / **`254.7 KB` (`0.51×`)** | **`1,031.0` (`1.62×`)** / — / `0.922 ms` / — / **`254.1 KB` (`0.51×`)** |

### 4. Core ASP.NET Core MVC E2E (`Kestrel` loopback HTTP/1.1, `AllowSynchronousIO = false`, `3813ef9`)

| Workload | Op (`c`) | Native (`req/s` / `p50` / `B/req`) | STX Reflection (`req/s` / `vs Native` / `p50` / `B/req`) | STX Source-Gen (`req/s` / `vs Native` / `p50` / `B/req`) | Isolated Peak RSS (`Native` / `Refl` / `Gen` KiB) |
| --- | --- | ---: | ---: | ---: | ---: |
| `flat` (~200 B) | POST (`c=1`) | `4,863.9` / `0.198 ms` / `38,619 B` | **`16,589.6` (`3.41×`)** / `0.061 ms` / **`6,897 B` (`0.18×`)** | **`20,823.9` (`4.28×`)** / `0.049 ms` / **`7,081 B` (`0.18×`)** | — |
| `flat` (~200 B) | POST (`c=4`) | `16,774.9` / `0.228 ms` / `38,559 B` | **`52,792.7` (`3.15×`)** / `0.074 ms` / **`6,901 B` (`0.18×`)** | **`69,299.7` (`4.13×`)** / `0.056 ms` / **`7,081 B` (`0.18×`)** | — |
| `order-10` (~1.7 KB) | POST (`c=1`) | `3,524.2` / `0.280 ms` / `46,563 B` | **`12,044.9` (`3.42×`)** / `0.082 ms` / **`9,450 B` (`0.20×`)** | **`15,397.1` (`4.37×`)** / `0.065 ms` / **`9,940 B` (`0.21×`)** | — |
| `order-10` (~1.7 KB) | GET (`c=1`) | `5,862.9` / `0.167 ms` / `22,042 B` | **`18,741.2` (`3.20×`)** / `0.054 ms` / **`6,458 B` (`0.29×`)** | **`22,274.8` (`3.80×`)** / `0.045 ms` / **`7,138 B` (`0.32×`)** | — |
| `order-256` (~38 KB) | POST (`c=1`) | `297.1` / `3.297 ms` / `242.0 KB` | **`878.0` (`2.96×`)** / `1.074 ms` / **`96,176 B` (`0.40×`)** | **`2,170.9` (`7.31×`)** / `0.438 ms` / **`110.5 KB` (`0.46×`)** | — |
| `order-256` (~38 KB) | GET (`c=1`) | `1,742.6` / `0.553 ms` / `32,379 B` | **`8,915.2` (`5.12×`)** / `0.104 ms` / **`7,156 B` (`0.22×`)** | **`8,781.0` (`5.04×`)** / `0.108 ms` / **`21,506 B` (`0.66×`)** | — |
| `order-1mb` (~1.1 MiB) | POST (`c=1`) | `24.0` / `41.442 ms` / `5.52 MB` | **`104.0` (`4.34×`)** / `9.353 ms` / **`2.50 MB` (`0.45×`)** | **`99.7` (`4.16×`)** / `9.823 ms` / **`2.92 MB` (`0.53×`)** | `135,596` / **`125,840`** / **`124,816`** |
| `order-1mb` (~1.1 MiB) | GET (`c=1`) | `233.2` / `4.216 ms` / `270.0 KB` | **`677.0` (`2.90×`)** / `1.366 ms` / **`28,561 B` (`0.11×`)** | **`522.9` (`2.24×`)** / `1.858 ms` / `446.3 KB` (`1.65×`) | `110,036` / **`99,672`** / **`102,960`** |
| `order-10mb` (~11 MiB) | GET (`c=1`) | `25.1` / `38.718 ms` / `2.47 MB` | **`70.9` (`2.83×`)** / `13.287 ms` / **`206.3 KB` (`0.08×`)** | **`55.2` (`2.20×`)** / `17.892 ms` / `4.41 MB` (`1.78×`) | `128,604` / **`111,596`** / **`127,232`** |
| `order-10mb` (~11 MiB) | POST (`c=1`) | `2.3` / `431.141 ms` / `55.37 MB` | **`9.0` (`3.89×`)** / `107.052 ms` / **`25.72 MB` (`0.46×`)** | **`8.6` (`3.71×`)** / `116.712 ms` / **`29.92 MB` (`0.54×`)** | `214,952` / **`214,080`** / `221,580` |

### 5. Core CoreWCF SOAP E2E (`BasicHttpBinding` loopback HTTP/1.1, `AllowSynchronousIO = false`, `3813ef9`)

| Workload | Op (`c`) | Native (`req/s` / `p50` / `B/req`) | STX Reflection (`req/s` / `vs Native` / `p50` / `B/req`) | STX Source-Gen (`req/s` / `vs Native` / `p50` / `B/req`) | Isolated Peak RSS (`Native` / `Refl` / `Gen` KiB) |
| --- | --- | ---: | ---: | ---: | ---: |
| `flat` (~367 B) | SOAP (`c=1`) | `5,874.5` / `0.161 ms` / `18,627 B` | **`7,557.0` (`1.29×`)** / `0.131 ms` / **`14,956 B` (`0.80×`)** | **`15,828.6` (`2.69×`)** / `0.062 ms` / **`14,683 B` (`0.79×`)** | — |
| `flat` (~367 B) | SOAP (`c=4`) | `19,549.3` / `0.195 ms` / `18,888 B` | **`30,051.1` (`1.54×`)** / `0.128 ms` / **`14,918 B` (`0.79×`)** | **`48,884.9` (`2.50×`)** / `0.076 ms` / **`14,818 B` (`0.79×`)** | — |
| `order-10` (~1.9 KB) | SOAP (`c=1`) | `3,870.6` / `0.248 ms` / `25,460 B` | **`6,285.1` (`1.62×`)** / `0.157 ms` / **`22,678 B` (`0.89×`)** | **`9,179.2` (`2.37×`)** / `0.107 ms` / **`21,858 B` (`0.86×`)** | — |
| `order-256` (~39 KB) | SOAP (`c=1`) | `607.2` / `1.599 ms` / `207.1 KB` | **`1,383.4` (`2.28×`)** / `0.692 ms` / `210.8 KB` (`1.02×`) | **`1,378.6` (`2.27×`)** / `0.628 ms` / **`197.1 KB` (`0.95×`)** | — |
| `order-1mb` (~1.1 MiB) | SOAP (`c=1`) | `34.7` / `26.004 ms` / `9.87 MB` | **`37.6` (`1.08×`)** / `26.686 ms` / `10.24 MB` (`1.04×`) | **`84.7` (`2.44×`)** / `11.248 ms` / `9.94 MB` (`1.01×`) | `140,748` / **`137,748`** / **`135,132`** |

## Healthcare Interoperability E2E Benchmarks (`ebb8127`)

**Measured source:** `ebb8127` (Release build `-c Release`, `0 Warning(s) / 0 Error(s)`, including unwrapped repeated sibling collections `[XmlElement(..., IsUnwrapped = true)]`, zero-alloc UTF-8 SIMD `byte[]` Base64 fast path in `FastUtf8Buffer`/`FastXmlReader`/SourceGen, compiled JIT IL expansion in `ReflectionFastWrite.Compiled`, CoreWCF `StxXmlSerializer` unwrapped + `DefaultIgnoreCondition` fixes, and clean-room synthetic contracts in `benchmarks/System.Text.Xml.Healthcare.Contracts`).

**Data hygiene:** 100% synthetic/bogus payloads (`urn:oid:2.16.840.1.113883.3.99997.*`, `2.16.840.1.113883.3.99998.*`, `2.16.840.1.113883.3.99999.*`, `https://example.invalid/...`, `555-01xx` phone numbers, zero real PHI/directory data, zero copyrighted XSD/WSDL redistribution).

**Environment:** SDK `10.0.300`, runtime `.NET 10.0.8` `X64 RyuJIT`, Linux CachyOS `x86_64`, `DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1`, loopback Kestrel HTTP/1.1 (`AllowSynchronousIO = false`, `MaxRequestBodySize = 64 MiB`) and CoreWCF SOAP 1.2 (`CustomBinding` `Soap12WSAddressing10`, `MaxReceivedMessageSize = 32 MiB`).

**Reproducible harness & preflight gate:**
- The TEFCA, Carequality and FHIR Directory preflight checks serialization,
  transport and selected values on synthetic data. BCL parity alone establishes
  no schema, clinical or network conformance.

  ```bash
  dotnet run --project benchmarks/System.Text.Xml.IntegrationBenchmarks/System.Text.Xml.IntegrationBenchmarks.csproj -c Release -p:TargetFrameworks=net10.0 -- --e2e-verify --suite healthcare
  ```
- Controlled Release measurement run (69 rows):
  ```bash
  DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1 \
  dotnet run --project benchmarks/System.Text.Xml.IntegrationBenchmarks/System.Text.Xml.IntegrationBenchmarks.csproj -c Release -p:TargetFrameworks=net10.0 -- --run-all --suite healthcare --commit "$(git rev-parse --short HEAD)" --csv "$(mktemp -d)/healthcare-e2e-summary.csv"
  ```

### 1. TEFCA / QHIN IHE Transactions (`ITI-55`, `ITI-38`, `ITI-39`, `ITI-80`)

| Suite & Workload | Op | Native (`req/s` / `MiB/s` / `p50` / `B/req`) | STX Reflection (`req/s` / `vs Native` / `MiB/s` / `p50` / `B/req`) | STX Source-Gen (`req/s` / `vs Native` / `MiB/s` / `p50` / `B/req`) |
| --- | --- | ---: | ---: | ---: |
| `tefca-aspnetcore` `iti55-pd` (~2.4 KB / 2.8 KB) | POST | `3,444.8` / `17.5` / `0.276 ms` / `50.4 KB` | **`3,789.0` (`1.10×`)** / `18.9` / `0.255 ms` / **`12.3 KB` (`0.24×`)** | **`4,910.4` (`1.43×`)** / `24.4` / `0.196 ms` / **`11.8 KB` (`0.23×`)** |
| `tefca-aspnetcore` `iti38-50` (~1 KB / 128 KB) | POST | `469.9` / `57.7` / `2.097 ms` / `49.2 KB` | **`667.1` (`1.42×`)** / `81.8` / `1.463 ms` / **`13.1 KB` (`0.27×`)** | **`816.4` (`1.74×`)** / `100.1` / `1.163 ms` / **`11.6 KB` (`0.24×`)** |
| `tefca-aspnetcore` `iti39-30k` (~334 B / 40 KB) | POST | `1,634.0` / `63.6` / `0.597 ms` / `39.2 KB` | **`5,422.0` (`3.32×`)** / `210.6` / `0.178 ms` / **`8.0 KB` (`0.20×`)** | **`6,378.2` (`3.90×`)** / `247.7` / `0.152 ms` / **`7.8 KB` (`0.20×`)** |
| `tefca-aspnetcore` `iti39-250k` (~334 B / 334 KB) | POST | `299.0` / `95.3` / `3.257 ms` / `41.0 KB` | **`3,178.5` (`10.63×`)** / **`1,012.4`** / `0.313 ms` / **`13.1 KB` (`0.32×`)** | **`3,412.5` (`11.41×`)** / **`1,087.0`** / `0.290 ms` / **`13.0 KB` (`0.32×`)** |
| `tefca-aspnetcore` `iti80-250k` (~337 KB / 238 B) | POST | `288.8` / `93.0` / `3.389 ms` / `3.02 MB` | **`446.0` (`1.54×`)** / `143.5` / `2.289 ms` / **`2.97 MB` (`0.98×`)** | **`525.9` (`1.82×`)** / `169.2` / `1.806 ms` / **`2.96 MB` (`0.98×`)** |
| `tefca-corewcf` `iti55-pd` (~2.8 KB / 3.1 KB) | SOAP12 | `3,023.7` / `17.1` / `0.327 ms` / `34.9 KB` | `2,900.5` (`0.96×`) / `16.1` / `0.336 ms` / `36.0 KB` (`1.03×`) | **`5,569.8` (`1.84×`)** / `31.0` / `0.179 ms` / `35.4 KB` (`1.01×`) |
| `tefca-corewcf` `iti38-50` (~1.4 KB / 128 KB) | SOAP12 | `441.5` / `54.3` / `2.244 ms` / `34.3 KB` | `150.9` (`0.34×`) / `18.6` / `6.680 ms` / `785.7 KB` (`22.91×`) | `431.0` (`0.98×`) / `53.0` / `2.237 ms` / `784.3 KB` (`22.87×`) |
| `tefca-corewcf` `iti39-250k` (~680 B / 334 KB) | SOAP12 | `1,300.0` / `414.9` / `0.759 ms` / `559.8 KB` | `1,270.6` (`0.98×`) / `405.6` / `0.739 ms` / `1.22 MB` (`2.18×`) | **`1,390.4` (`1.07×`)** / **`443.7`** / `0.728 ms` / `1.22 MB` (`2.18×`) |
| `tefca-corewcf` `iti80-250k` (~338 KB / 491 B) | SOAP12 | `603.7` / `194.8` / `1.456 ms` / `2.20 MB` | `257.6` (`0.43×`) / `83.1` / `3.689 ms` / `4.22 MB` (`1.91×`) | `408.3` (`0.68×`) / `131.7` / `2.422 ms` / `4.20 MB` (`1.91×`) |

### 2. Carequality Network (C-CDA R2.1, `ITI-39 -> C-CDA` Unwrap, & CoreWCF SOAP 1.2 + XUA/SAML 2.0)

| Suite & Workload | Op | Native (`req/s` / `MiB/s` / `p50` / `B/req`) | STX Reflection (`req/s` / `vs Native` / `MiB/s` / `p50` / `B/req`) | STX Source-Gen (`req/s` / `vs Native` / `MiB/s` / `p50` / `B/req`) |
| --- | --- | ---: | ---: | ---: |
| `cq-aspnetcore` `ccda-30k` (~31 KB) | POST | `808.0` / `47.7` / `1.198 ms` / `150.7 KB` | **`1,294.7` (`1.60×`)** / `76.4` / `0.753 ms` / `272.0 KB` (`1.80×`) | **`1,287.7` (`1.59×`)** / `76.0` / `0.759 ms` / `271.6 KB` (`1.80×`) |
| `cq-aspnetcore` `ccda-250k` (~252 KB) | POST | `128.5` / `61.8` / `7.552 ms` / `741.9 KB` | **`192.6` (`1.50×`)** / `92.6` / `5.056 ms` / `2.11 MB` (`2.85×`) | **`204.6` (`1.59×`)** / `98.4` / `4.745 ms` / `2.11 MB` (`2.85×`) |
| `cq-aspnetcore` `ccda-1.5mb` (~1.57 MB) | POST | `22.1` / `66.2` / `44.684 ms` / `4.30 MB` | **`31.5` (`1.43×`)** / `94.5` / `31.667 ms` / `13.12 MB` (`3.05×`) | **`32.7` (`1.48×`)** / `98.2` / `30.456 ms` / `13.11 MB` (`3.05×`) |
| `cq-aspnetcore` `iti39-unwrap-ccda250k` (~337 KB -> 252 KB) | POST | `213.9` / `120.1` / `4.636 ms` / `1.25 MB` | **`238.9` (`1.12×`)** / `134.1` / `4.102 ms` / `3.65 MB` (`2.92×`) | **`264.2` (`1.24×`)** / `148.3` / `3.765 ms` / `3.57 MB` (`2.86×`) |
| `cq-corewcf` `xua-iti55` (~6.7 KB + SAML 2.0) | SOAP12 | `4,229.3` / `39.5` / `0.225 ms` / `116.6 KB` | `3,451.2` (`0.82×`) / `31.9` / `0.277 ms` / **`78.6 KB` (`0.67×`)** | `3,627.7` (`0.86×`) / `33.6` / `0.265 ms` / **`78.2 KB` (`0.67×`)** |
| `cq-corewcf` `xua-iti38-50` (~5.2 KB / 128 KB) | SOAP12 | `1,363.9` / `172.8` / `0.703 ms` / `116.0 KB` | `416.3` (`0.31×`) / `52.8` / `2.389 ms` / `828.6 KB` (`7.14×`) | `434.0` (`0.32×`) / `54.9` / `2.282 ms` / `828.3 KB` (`7.14×`) |
| `cq-corewcf` `xua-iti39-ccda250k` (~4.5 KB / 337 KB) | SOAP12 | `2,270.5` / `739.5` / `0.421 ms` / `643.0 KB` | `1,376.5` (`0.61×`) / `448.3` / `0.670 ms` / `1.27 MB` (`1.97×`) | `1,379.3` (`0.61×`) / `449.1` / `0.663 ms` / `1.27 MB` (`1.97×`) |

### 3. Sequoia Project Healthcare Directory FHIR R4 XML (`application/fhir+xml` & `HttpClient` Sync)

| Suite & Workload | Op | Native (`req/s` / `MiB/s` / `p50` / `TTFB` / `B/req`) | STX Reflection (`req/s` / `vs Native` / `MiB/s` / `p50` / `TTFB` / `B/req`) | STX Source-Gen (`req/s` / `vs Native` / `MiB/s` / `p50` / `TTFB` / `B/req`) |
| --- | --- | ---: | ---: | ---: |
| `fhir-aspnetcore` `bundle-50` (~86 KB) | GET | `1,035.7` / `85.4` / `0.954 ms` / `0.926 ms` / `28.4 KB` | **`2,422.2` (`2.34×`)** / `199.5` / `0.407 ms` / **`0.142 ms`** / **`12.5 KB` (`0.44×`)** | **`3,165.9` (`3.06×`)** / **`260.7`** / `0.298 ms` / **`0.114 ms`** / **`11.9 KB` (`0.42×`)** |
| `fhir-aspnetcore` `bundle-500` (~862 KB) | GET | `126.0` / `103.6` / `7.783 ms` / `7.345 ms` / `50.9 KB` | **`308.4` (`2.45×`)** / `253.5` / `3.199 ms` / **`0.142 ms`** / `50.9 KB` (`1.00×`) | **`443.9` (`3.52×`)** / **`364.9`** / `2.230 ms` / **`0.114 ms`** / `50.8 KB` (`1.00×`) |
| `fhir-aspnetcore` `bundle-5000` (~8.63 MB) | GET | `13.2` / `108.7` / `75.366 ms` / `71.256 ms` / `270.8 KB` | **`31.6` (`2.39×`)** / `260.3` / `31.270 ms` / **`0.159 ms`** / `440.5 KB` (`1.63×`) | **`43.7` (`3.31×`)** / **`359.4`** / `22.441 ms` / **`0.166 ms`** / `440.2 KB` (`1.63×`) |
| `fhir-aspnetcore` `bundle-50` (~86 KB) | POST | `299.8` / `49.4` / `3.315 ms` / `3.285 ms` / `307.2 KB` | **`403.8` (`1.35×`)** / `66.5` / `2.422 ms` / `2.091 ms` / `975.7 KB` (`3.18×`) | **`437.4` (`1.46×`)** / `72.0` / `2.233 ms` / `2.010 ms` / `975.1 KB` (`3.17×`) |
| `fhir-aspnetcore` `bundle-500` (~862 KB) | POST | `33.7` / `55.4` / `29.445 ms` / `29.052 ms` / `2.50 MB` | **`44.4` (`1.32×`)** / `73.1` / `22.331 ms` / `18.835 ms` / `9.63 MB` (`3.85×`) | **`47.6` (`1.41×`)** / `78.3` / `20.504 ms` / `17.984 ms` / `9.63 MB` (`3.85×`) |
| `fhir-aspnetcore` `bundle-5000` (~8.63 MB) | POST | `3.3` / `54.7` / `299.453 ms` / `295.753 ms` / `24.49 MB` | **`3.7` (`1.11×`)** / `60.7` / `269.278 ms` / `238.893 ms` / `96.30 MB` (`3.93×`) | **`3.9` (`1.16×`)** / `63.7` / `259.987 ms` / `237.976 ms` / `96.31 MB` (`3.93×`) |
| `fhir-httpclient` `sync-50` (~86 KB) | GET+DESER | `626.8` / — / `1.577 ms` / — / `489.4 KB` | `532.5` (`0.85×`) / — / `1.815 ms` / — / `974.5 KB` (`1.99×`) | `598.9` (`0.96×`) / — / `1.665 ms` / — / `973.9 KB` (`1.99×`) |

### Key Healthcare Interoperability Takeaways (`ebb8127`)
1. **ASP.NET Core raw XML & `application/fhir+xml` — STX beats Native `System.Xml` on all 15/15 server workloads across both reflection and source-gen:**
   - **SIMD UTF-8 Base64 on `ITI-39` (`tefca-aspnetcore`):** Streaming `byte[]` Base64 directly into `PipeWriter` without intermediate UTF-16 `string` allocation delivers **`10.63×`–`11.41×` Native throughput** on `iti39-250k` (**`1,012`–`1,087 MiB/s`**, `0.29 ms` p50, **`0.32×` allocations**) and **`3.32×`–`3.90×`** on `iti39-30k` (**`0.20×` allocations**).
   - **Sequoia FHIR R4 Directory streaming GET (`fhir-aspnetcore`):** Chunked `PipeWriter` streaming with pre-encoded UTF-8 literals yields **`2.34×`–`3.52×` Native throughput** (`261–365 MiB/s` on source-gen) and **`~430×` faster TTFB** on the `8.63 MB` 5,000-entry directory snapshot (`0.166 ms` vs Native `71.256 ms`).
   - **C-CDA R2.1 (`cq-aspnetcore`):** **`1.43×`–`1.60×` Native throughput** from `30 KB` through `1.57 MB` longitudinal documents (`98.2 MiB/s` on `ccda-1.5mb`) and **`1.24×`** on the full `ITI-39` Base64 unwrap -> `ClinicalDocument` parse pipeline.
2. **CoreWCF SOAP 1.2 & observed follow-up optimization opportunities:**
   - **Wins:** TEFCA `iti55-pd` source-gen achieves **`1.84×` Native (`5,570 req/s`)** and `iti39-250k` reaches **`1.07×` Native (`443.7 MiB/s`)**; Carequality `xua-iti55` cuts per-request allocations to **`0.67×` Native (`78.2 KB` vs `116.6 KB`)** while carrying `<wsse:Security s:mustUnderstand="1">` SAML 2.0/XMLDSig headers (exclusive C14N `StartCanonicalization` compatibility verified in `CarequalitySoap12Tests`).
   - **Identified hotspots for future work:**
     - **Deeply nested multi-namespace/attribute-heavy POST & `HttpClient` deserialization (`fhir-aspnetcore` POST, `fhir-httpclient` `sync-50`, `cq-aspnetcore` C-CDA):** Throughput beats Native on all of these ASP.NET Core POST endpoints (`1.11×`–`1.60×`), while managed allocations are `1.80×`–`3.93×` Native (`975 KB` vs `307 KB` on `bundle-50`, leaving `fhir-httpclient` `sync-50` at `0.96×` Native) because deeply nested `@value` wrapper and HL7 CDA graphs hit the general `PipeReader` metadata deserializer rather than a single-pass compiled/generated UTF-8 pull deserializer.
     - **CoreWCF SOAP 1.2 large multi-element requests/responses (`iti38-50`, `xua-iti38-50`, `iti80-250k`, `xua-iti39-ccda250k`):** The `XmlDictionaryReader`/`XmlDictionaryWriter` public-adapter hop currently copies large XML payloads through an intermediate UTF-8 buffer (`0.31×`–`0.68×` Native throughput across those large SOAP 1.2 paths, except `tefca-corewcf iti38-50` source-gen at `0.98×` with `22.87×` alloc), motivating direct streaming `XmlDictionaryWriter`/`XmlDictionaryReader` bridging in a future CoreWCF optimization pass.

## End-to-End ASP.NET Core & CoreWCF Request Pipeline Baseline (`261ff1f`)

**Measured source:** `261ff1f` (Release build `-c Release`, `0 Warning(s) / 0 Error(s)`, including the consolidated two-tier buffered + streaming architecture, chunked UTF-8 streaming fast writer for `>16 KiB` `SerializeAsync(PipeWriter/Stream)`, `[XmlArrayItem]` source-generator fast-path emission, and optimized CoreWCF `XmlDictionaryReader`/`Writer` UTF-8 bridges + `>1 MiB` large-buffer pooling).

**Environment:** SDK `10.0.300`, runtime `.NET 10.0.8` `X64 RyuJIT`, Linux CachyOS `x86_64`, `DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1`, loopback Kestrel HTTP/1.1 (`AllowSynchronousIO = false`) and CoreWCF `BasicHttpBinding` (`MaxReceivedMessageSize = 64 MiB`).

**Reproducible harness & preflight gate:**
- CI runs the synthetic CoreWCF transport and serializer preflight via `corewcf-adapter`.
  ```bash
  dotnet run --project benchmarks/System.Text.Xml.IntegrationBenchmarks/System.Text.Xml.IntegrationBenchmarks.csproj -c Release -p:TargetFrameworks=net10.0 -- --e2e-verify
  ```
- Run the historical 45-row command below on `261ff1f`. The current driver defaults to 114 rows.
  ```bash
  dotnet run --project benchmarks/System.Text.Xml.IntegrationBenchmarks/System.Text.Xml.IntegrationBenchmarks.csproj -c Release -p:TargetFrameworks=net10.0 -- --run-all --commit "$(git rev-parse --short HEAD)" --csv "$(mktemp -d)/e2e-aspnetcore-corewcf-summary.csv"
  ```
- **Baseline CSV (45 rows):** [e2e-aspnetcore-corewcf-summary.csv](evidence/e2e-aspnetcore-corewcf-summary.csv) (SHA-256 `1e4e53aa722f4e1ce9066691b2b0eb79da162b28c4e28b41ff2ea244404dd062`).

### 1. ASP.NET Core MVC E2E (`Kestrel` loopback HTTP/1.1, `AllowSynchronousIO = false`)

Compares `AddXmlSerializerFormatters()` (**native** `System.Xml`), `AddSystemTextXmlFormatters()` (**stx-reflection**), and `AddSystemTextXmlFormatters(E2eXmlContext.Default)` (**stx-sourcegen**) across identical XML wire payloads (`E2eFlatDto` ~200 B, `E2eOrderDto` with 10 / 256 / 7,500 (~1.1 MiB) / 75,000 (~11 MiB) lines). Peak RSS (`VmHWM` KiB) is measured in separate isolated child processes per `(mode, payload, operation)`.

| Workload | Op (`c`) | Native (`req/s` / `p50` / `B/req`) | STX Reflection (`req/s` / `vs Native` / `p50` / `B/req`) | STX Source-Gen (`req/s` / `vs Native` / `p50` / `B/req`) | Isolated Peak RSS (`Native` / `Refl` / `Gen` KiB) |
| --- | --- | ---: | ---: | ---: | ---: |
| `flat` (~200 B) | POST (`c=1`) | `3,922.3` / `0.217 ms` / `38,670 B` | **`12,589.5` (`3.21×`)** / `0.066 ms` / **`6,898 B` (`0.18×`)** | **`14,276.4` (`3.64×`)** / `0.055 ms` / **`7,085 B` (`0.18×`)** | — |
| `flat` (~200 B) | POST (`c=4`) | `13,949.5` / `0.234 ms` / `38,591 B` | **`41,985.8` (`3.01×`)** / `0.080 ms` / **`6,927 B` (`0.18×`)** | **`52,282.8` (`3.75×`)** / `0.066 ms` / **`7,107 B` (`0.18×`)** | — |
| `order-10` (~1.7 KB) | POST (`c=1`) | `2,888.4` / `0.283 ms` / `46,563 B` | **`9,092.2` (`3.15×`)** / `0.092 ms` / **`9,454 B` (`0.20×`)** | **`10,661.7` (`3.69×`)** / `0.076 ms` / **`9,941 B` (`0.21×`)** | — |
| `order-10` (~1.7 KB) | GET (`c=1`) | `4,814.2` / `0.188 ms` / `22,042 B` | **`14,357.4` (`2.98×`)** / `0.059 ms` / **`6,460 B` (`0.29×`)** | **`14,784.4` (`3.07×`)** / `0.051 ms` / **`7,144 B` (`0.32×`)** | — |
| `order-256` (~38 KB) | POST (`c=1`) | `256.8` / `3.552 ms` / `242,115 B` | **`483.1` (`1.88×`)** / `2.015 ms` / `375,118 B` (`1.55×`) | **`918.2` (`3.58×`)** / `0.885 ms` / `389,410 B` (`1.61×`) | — |
| `order-256` (~38 KB) | GET (`c=1`) | `2,216.0` / `0.378 ms` / `32,387 B` | **`6,430.5` (`2.90×`)** / `0.108 ms` / **`7,029 B` (`0.22×`)** | **`6,031.4` (`2.72×`)** / `0.134 ms` / **`21,463 B` (`0.66×`)** | — |
| `order-1mb` (~1.1 MiB) | POST (`c=1`) | `19.5` / `51.776 ms` / `5.51 MB` | **`36.3` (`1.86×`)** / `27.352 ms` / `10.72 MB` (`1.95×`) | **`35.0` (`1.79×`)** / `28.915 ms` / `11.14 MB` (`2.02×`) | `133,404` / **`125,176`** / **`124,824`** |
| `order-1mb` (~1.1 MiB) | GET (`c=1`) | `187.5` / `4.692 ms` / `271 KB` | **`577.2` (`3.08×`)** / `1.452 ms` / **`25.7 KB` (`0.10×`)** | **`362.9` (`1.94×`)** / `2.167 ms` / `445 KB` (`1.65×`) | `105,200` / **`96,936`** / **`96,892`** |
| `order-10mb` (~11 MiB) | GET (`c=1`) | `20.7` / `48.375 ms` / `2.48 MB` | **`58.4` (`2.82×`)** / `17.174 ms` / **`188 KB` (`0.08×`)** | **`43.2` (`2.08×`)** / `23.871 ms` / `4.39 MB` (`1.77×`) | `123,592` / **`109,696`** / **`121,572`** |
| `order-10mb` (~11 MiB) | POST (`c=1`) | `1.9` / `526.435 ms` / `55.36 MB` | **`3.3` (`1.76×`)** / `301.477 ms` / `107.90 MB` (`1.95×`) | **`4.3` (`2.24×`)** / `235.202 ms` / `112.11 MB` (`2.03×`) | `211,272` / **`199,344`** / **`200,700`** |

### 2. CoreWCF SOAP E2E (`BasicHttpBinding` loopback HTTP/1.1, `AllowSynchronousIO = false`)

Compares stock CoreWCF `[XmlSerializerFormat]` (**native** `System.Xml`), `[UseSystemTextXml]` (**stx-reflection**), and `[UseSystemTextXml(typeof(E2eXmlContext))]` (**stx-sourcegen**) with isolated single-mode hosts and server-isolated SOAP 1.1 HTTP POST requests (plus stock `System.ServiceModel.ChannelFactory<T>` interop verified in `--e2e-verify`).

| Workload | Op (`c`) | Native (`req/s` / `p50` / `B/req`) | STX Reflection (`req/s` / `vs Native` / `p50` / `B/req`) | STX Source-Gen (`req/s` / `vs Native` / `p50` / `B/req`) | Isolated Peak RSS (`Native` / `Refl` / `Gen` KiB) |
| --- | --- | ---: | ---: | ---: | ---: |
| `flat` (~367 B) | SOAP (`c=1`) | `7,941.6` / `0.122 ms` / `18,576 B` | **`10,422.0` (`1.31×`)** / `0.094 ms` / **`15,009 B` (`0.81×`)** | **`13,169.9` (`1.66×`)** / `0.070 ms` / **`15,065 B` (`0.81×`)** | — |
| `flat` (~367 B) | SOAP (`c=4`) | `29,061.1` / `0.131 ms` / `18,657 B` | **`40,870.0` (`1.41×`)** / `0.093 ms` / **`15,180 B` (`0.81×`)** | **`45,978.8` (`1.58×`)** / `0.078 ms` / **`15,083 B` (`0.81×`)** | — |
| `order-10` (~1.9 KB) | SOAP (`c=1`) | `6,951.9` / `0.141 ms` / `26,053 B` | **`7,588.8` (`1.09×`)** / `0.126 ms` / **`22,451 B` (`0.86×`)** | **`8,854.1` (`1.27×`)** / `0.107 ms` / **`21,894 B` (`0.84×`)** | — |
| `order-256` (~39 KB) | SOAP (`c=1`) | `1,547.1` / `0.550 ms` / `204,879 B` | `1,156.3` (`0.75×`) / `0.788 ms` / **`180,875 B` (`0.88×`)** | `1,221.8` (`0.79×`) / `0.763 ms` / **`166,265 B` (`0.81×`)** | — |
| `order-1mb` (~1.1 MiB) | SOAP (`c=1`) | `88.9` / `11.017 ms` / `10.17 MB` | `48.8` (`0.55×`) / `20.231 ms` / **`9.84 MB` (`0.97×`)** | `48.6` (`0.55×`) / `20.391 ms` / **`9.44 MB` (`0.93×`)** | `136,952` / `142,424` / `147,672` |

### Key E2E Takeaways & Resolved Hotspots (`261ff1f`)
1. **ASP.NET Core MVC — faster than Native `System.Xml` on all 10/10 workloads across both reflection and source-gen:**
   - **Streaming GET:** Chunked UTF-8 `ReflectionFastWrite.WriteStreamingRootAsync` flipped `order-1mb` GET from `0.46×–0.47×` Native to **`3.08×` Native (`622.9 MiB/s`, `0.10×` alloc, `94.7 MiB` RSS vs Native `102.7 MiB`)** on reflection and **`1.94×` Native (`391.7 MiB/s`)** on source-gen; `order-10mb` GET flipped from `0.44×–0.45×` Native to **`2.82×` Native (`634.3 MiB/s`, `0.08×` alloc, `13.6 MiB` lower RSS)** on reflection and **`2.08×` Native (`469.3 MiB/s`)** on source-gen.
   - **Source-gen `[XmlArrayItem]` fast path:** `order-10` POST jumped from `2.47×` to **`3.69×` Native** (`0.21×` alloc, surpassing reflection's `3.15×`), `order-256` POST reached **`3.58×` Native**, and `order-10mb` POST reached **`2.24×` Native** with **`~10.3 MiB` lower Peak RSS** than Native (`196.0 MiB` vs `206.3 MiB`).
   - **Small RPC (`flat` POST):** **`3.01×–3.75×` Native** (`52,283 req/s` at `c=4`) at **`5.5×` lower allocations (`0.18×`)** with `AllowSynchronousIO = false`.
2. **CoreWCF SOAP:**
   - **Lower allocations than Native across every SOAP workload (`0.81×–0.97×`)**, with `0.00` Gen2/1k collections even on `order-1mb`.
   - **Faster than Native on `flat` (`1.31×–1.66×`, `45,979 req/s` at `c=4`) and `order-10` (`1.09×–1.27×`, flipped from `0.90×–0.94×`)**.
   - On large multi-thousand-item SOAP collections (`order-256` / `order-1mb`), source-gen throughput improved by **`+65%` to `+77%`** (`739 -> 1,222 req/s` and `27.5 -> 48.6 req/s`) and allocations dropped by **`~50%`** (`18.67 -> 9.44 MB`). Remaining gap on `order-1mb` reflects the inherent two-pass `XmlDictionaryReader`/`XmlDictionaryWriter` public-adapter hop (CoreWCF's stock `XmlSerializer` binds directly to `XmlDictionaryReader` without an intermediate UTF-8 buffer).

## Post-R3 `DefaultJob` (`N >= 12`) steady-state qualified baseline (`0fb3f61`)

**Measured source:** `0fb3f6108f3b8040d35b82b07d92d6527f32f4b3` (Release build `System.Text.Xml.slnx -c Release`, 0 warnings / 0 errors; all 7 benchmark verify switches pass).

**Environment:** SDK `10.0.300`, runtime `.NET 10.0.8 (10.0.8, 10.0.826.23019)` `X64 RyuJIT x86-64-v3`, Concurrent Workstation GC, Linux CachyOS `7.3.6-3-cachyos x86_64`, AMD Ryzen 9 5900X (`12 cores / 24 logical`, CPU governor `performance`), sequential CPU 2 affinity (`taskset -c 2`), `DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1`, BDN `DefaultJob`. Observed child Core SHA-256 across all 187 cases: `B6F9BE40997E85DD30B82A26F7BEB1E5F4559D2876F5CA8CE001C380F0EE9295`.

- **Sample & variance qualification:** All **187/187** unique cases retained `N >= 12` steady-state iterations (`N = 12–99`). **184/187** cases achieved `sample SD / mean <= 5%`. Three long-running/cache-sensitive rows exceeded `5%` slightly while retaining `N = 85–99` and tight 99.9% CI margins (`<= 2.13%`): `LongTextBench.NativeRead(Plain)` (`5.44%`, `N=86`, CI `±2.00%`), `LongTextBench.ReflectionWrite(Plain)` (`5.39%`, `N=85`, CI `±2.00%`), and `NamespaceTokenBench.PublicSequenceRead(10000)` (`6.25%`, `N=99`, CI `±2.13%`). Every comparable family uses its own same-batch `Native*` comparator (`mean_ratio = 1.0`, `alloc_ratio = 1.0`).

**Optimizations landed between `507f78d` and `0fb3f61`:**

1. **Fast-path write scalar expansion (`62d9976`):** Expanded `FastUtf8Buffer.WriteFormat` and `XmlSerializerGenerator.IsWriteSupportedScalar` to cover `long`, `float`, `decimal`, `DateTime`, `DateTimeOffset`, `TimeSpan`, and `Guid`, moving `NestedBench.GeneratedDefaultWrite` (`Order`) onto the one-pass UTF-8 fast path.
2. **`XmlByteReader` reflection-read allocation fix (`a402cb0`):** Converted `ElementFrame`/`AttributeInfo` to `readonly record struct`, eliminated per-element scratch collections, atomized element/attribute names directly from UTF-8 (`ReaderAtomTable.AddUtf8`), matched end tags without decoding, used pairwise duplicate checks for `<= 8` attributes, and replaced multi-pass unescaping with single-pass stack/pooled UTF-8 decoding (also fixing astral character-reference corruption).
3. **Streaming `IBufferWriter<byte>` / `Stream` / `string` `TrySerialize` & `XmlSerializerContext.Options` caching (`ef511b1`):** Added `TrySerialize(Type, object?, IBufferWriter<byte>)`, `TrySerialize(Type, object?, Stream)`, and `TrySerializeToString(Type, object?, out string?)` backed by chunk-safe `FastUtf8Buffer.CopyTo(IBufferWriter<byte>)` and `ToUtf16String()`, eliminating intermediate `byte[]` allocations on stream and string writes; cached `_resolvedOptions` via `Volatile.Read`/`Volatile.Write` on `XmlSerializerContext.Options`, removing a hidden `64 B` per-access closure allocation from `LazyInitializer.EnsureInitialized`.
4. **Generalized reflection & metadata write optimization (`0fb3f61`):** Lazy-allocated writer scratch/namespace/context collections and added zero-namespace/zero-context fast paths with exact O(1) work-budget accounting in `FifthEditionXmlWriter` and `Utf8XmlWriter`; pooled `BorrowedSink` buffers via `ArrayPool<byte>.Shared`; added SIMD `ValidateCharacters` (`ushort` cast, `0 B`), SIMD ASCII validation/encoding, and stack-first non-ASCII escaping; added shared ASCII UTF-8 scalar formatting (`Scalar.TryFormatAsciiUtf8`), precomputed `XmlTypeInfo`/`XmlPropertyInfo` metadata arrays and scalar flags, and fast paths for scalar elements, `object[]`, and exact `Dictionary<string, int>` / `Dictionary<string, string>` in `XmlSerializer.WriteElement`.

### 1. Generated one-pass fast path (`DefaultJob`, `0fb3f61`)

| Benchmark (`GeneratedDefault*`) | `0fb3f61` Mean / Alloc | Throughput | Same-run Native | Ratio vs Native |
| --- | ---: | ---: | ---: | ---: |
| `FlatBench.GeneratedDefaultWrite` (`byte[]`) | **`76.5 ns` / `96 B`** | `860.3 MiB/s` (`13.07M docs/s`) | `618.1 ns` / `8,296 B` | **`0.124×` time, `0.012×` alloc** |
| `FlatBench.GeneratedDefaultRead` (`byte[]`) | **`314.1 ns` / `384 B`** | `209.5 MiB/s` (`3.18M docs/s`) | `1,490.4 ns` / `4,368 B` | **`0.211×` time, `0.088×` alloc** |
| `BorrowedFlatBench.GeneratedDefaultWrite` (`Stream`) | **`78.8 ns` / `0 B`** | `835.5 MiB/s` (`12.70M docs/s`) | `599.5 ns` / `7,856 B` | **`0.131×` time, `0.000×` alloc** |
| `StringFlatBench.GeneratedDefaultWrite` (`string`) | **`112.8 ns` / `160 B`** | `8.87M docs/s` | `785.5 ns` / `14,680 B` | **`0.144×` time, `0.011×` alloc** |
| `NestedBench.GeneratedDefaultWrite(Items=3)` | **`660.0 ns` / `520 B`** | `713.8 MiB/s` | `2.293 µs` / `9,192 B` | **`0.288×` time, `0.057×` alloc** |
| `NestedBench.GeneratedDefaultRead(Items=3)` | **`1.844 µs` / `1,888 B`** | `255.5 MiB/s` | `5.599 µs` / `8,320 B` | **`0.329×` time, `0.227×` alloc** |
| `NestedBench.GeneratedDefaultWrite(Items=10)` | **`1.343 µs` / `936 B`** | `644.7 MiB/s` | `4.414 µs` / `10,248 B` | **`0.304×` time, `0.091×` alloc** |
| `NestedBench.GeneratedDefaultRead(Items=10)` | **`3.559 µs` / `3,888 B`** | `243.3 MiB/s` | `9.474 µs` / `10,656 B` | **`0.376×` time, `0.365×` alloc** |
| `NestedBench.GeneratedDefaultWrite(Items=256)` | **`30.979 µs` / `19,840 B`** | `610.0 MiB/s` | `77.398 µs` / `79,168 B` | **`0.400×` time, `0.251×` alloc** |
| `NestedBench.GeneratedDefaultRead(Items=256)` | **`86.485 µs` / `120,112 B`** | `218.5 MiB/s` | `153.160 µs` / `61,784 B` | **`0.565×` time**, `1.944×` alloc |
| `NestedBench.GeneratedDefaultWrite(Items=32768)` | **`4.415 ms` / `2.51 MiB`** | `568.6 MiB/s` | `11.589 ms` / `10.75 MiB` | **`0.381×` time, `0.234×` alloc** |
| `NestedBench.GeneratedDefaultRead(Items=32768)` | **`20.769 ms` / `14.74 MiB`** | `120.9 MiB/s` | `22.333 ms` / `5.52 MiB` | **`0.930×` time**, `2.670×` alloc |
| `BorrowedNestedBench.GeneratedDefaultWrite(Items=3)` | **`617.3 ns` / `0 B`** | `763.1 MiB/s` | `2.248 µs` / `8,088 B` | **`0.275×` time, `0.000×` alloc** |
| `BorrowedNestedBench.GeneratedDefaultWrite(Items=10)` | **`1.329 µs` / `0 B`** | `651.5 MiB/s` | `4.294 µs` / `8,312 B` | **`0.310×` time, `0.000×` alloc** |
| `StringNestedBench.GeneratedDefaultWrite(Items=3)` | **`709.8 ns` / `1,016 B`** | `1.41M docs/s` | `2.410 µs` / `16,624 B` | **`0.295×` time, `0.061×` alloc** |
| `StringNestedBench.GeneratedDefaultWrite(Items=10)` | **`1.443 µs` / `1,840 B`** | `692.9K docs/s` | `4.518 µs` / `18,496 B` | **`0.319×` time, `0.099×` alloc** |
| `LongTextBench.GeneratedDefaultWrite(Plain)` | **`1.633 µs` / `10,072 B`** | `5,863.6 MiB/s` | `5.909 µs` / `36,472 B` | **`0.276×` time, `0.276×` alloc** |
| `LongTextBench.GeneratedDefaultRead(Plain)` | **`1.619 µs` / `20,120 B`** | `5,916.4 MiB/s` | `13.791 µs` / `92,816 B` | **`0.117×` time, `0.217×` alloc** |
| `LongTextBench.GeneratedDefaultWrite(Unicode)` | **`12.165 µs` / `17,568 B`** | `1,375.2 MiB/s` | `30.887 µs` / `68,584 B` | **`0.394×` time, `0.256×` alloc** |
| `LongTextBench.GeneratedDefaultWrite(Escaped)` | `44.428 µs` / **`27,568 B`** | `591.2 MiB/s` | `24.272 µs` / `127,784 B` | `1.830×` time, **`0.216×` alloc** |

### 2. Reflection & metadata write and read optimization (`DefaultJob`, `0fb3f61`)

| Benchmark (`Reflection*` / `GeneratedMetadata*`) | `507f78d` Alloc (`B/op`) | `0fb3f61` Mean (`Refl` / `Meta`) | `0fb3f61` Alloc (`B/op`) | Alloc Delta vs `507f78d` | Same-run Native Ratio (`Refl` / `Meta`) |
| --- | ---: | ---: | ---: | ---: | ---: |
| `FlatBench` Write (`byte[]`) | `3,144` / `3,208` | `1.211 µs` / `1.143 µs` | **`1,264 B`** | **`-59.8%` / `-60.6%`** | `1.96×` / `1.85×` time, **`0.152×` alloc** |
| `FlatBench` Read (`byte[]`) | `8,272` / `8,336` | `3.143 µs` / `3.075 µs` | **`5,792 B`** | **`-30.0%` / `-30.5%`** | `2.11×` / `2.06×` time, `1.326×` alloc |
| `BorrowedFlatBench` Write (`Stream`) | — | `1.198 µs` / `1.178 µs` | **`872 B`** | — | `2.00×` / `1.97×` time, **`0.111×` alloc** |
| `StringFlatBench` Write (`string`) | — | `1.571 µs` / `1.637 µs` | **`1,832 B`** | — | `2.00×` / `2.08×` time, **`0.125×` alloc** |
| `ScalarRootBench.PublicWrite` | `2,600` | **`476.3 ns`** | **`1,144 B`** | **`-56.0%`** | `1.126×` time, **`0.140×` alloc** |
| `ScalarRootBench.PublicRead` | `4,936` | `1.542 µs` | **`4,232 B`** | **`-14.3%`** | `1.450×` time, `1.098×` alloc |
| `DefaultNamespaceBench` Write (`Refl`/`Meta`) | `4,176` / `4,240` | `2.306 µs` / `2.283 µs` | **`3,424 B`** | **`-18.0%` / `-19.2%`** | `3.40×` / `3.37×` time, **`0.412×` alloc** |
| `DefaultNamespaceBench.GeneratedDefaultWrite` | `2,696` | `1.368 µs` | **`1,968 B`** | **`-27.0%`** | `2.018×` time, **`0.237×` alloc** |
| `DefaultNamespaceBench` Read (`Refl`/`Meta`) | `9,624` / `9,688` | `3.850 µs` / `3.779 µs` | **`6,824 B`** | **`-29.1%` / `-29.6%`** | `2.28×` / `2.23×` time, `1.481×` alloc |
| `NestedBench(Items=10)` Write | `10,880` / `10,944` | `15.098 µs` / `14.138 µs` | **`4,752 B`** | **`-56.3%` / `-56.6%`** | `3.42×` / `3.20×` time, **`0.464×` alloc** |
| `NestedBench(Items=10)` Read | `50,680` / `50,744` | `26.529 µs` / `24.689 µs` | **`14,440 B`** | **`-71.5%` / `-71.5%`** | `2.80×` / `2.61×` time, `1.355×` alloc |
| `NestedBench(Items=256)` Write | `176,136` / `176,200` | `279.8 µs` / `267.8 µs` | **`105,144 B`** | **`-40.3%` / `-40.3%`** | `3.62×` / `3.46×` time, `1.328×` alloc |
| `NestedBench(Items=256)` Read | `942,432` / `942,497` | `451.7 µs` / `456.0 µs` | **`130,256 B`** | **`-86.2%` / `-86.2%`** | `2.95×` / `2.98×` time, `2.108×` alloc |
| `LongTextBench(Plain)` Write | `44,344` / `44,408` | **`2.705 µs` / `2.696 µs`** | **`30,392 B`** | **`-31.5%` / `-31.6%`** | **`0.458×` / `0.456×` time, `0.833×` alloc** |
| `LongTextBench(Escaped)` Write | `123,328` / `123,392` | `29.22 µs` / `30.95 µs` | **`121,688 B`** | `-1.3%` / `-1.4%` | `1.20×` / `1.28×` time, **`0.952×` alloc** |
| `LongTextBench(Escaped)` Read | `932,904` / `932,968` | `215.9 µs` / `216.6 µs` | **`71,880 B`** | **`-92.3%` / `-92.3%`** | `3.70×` / `3.72×` time, **`0.854×` alloc** |
| `LongTextBench(Unicode)` Write | `100,272` / `100,336` | **`18.334 µs` / `18.321 µs`** | **`86,320 B`** | **`-13.9%` / `-14.0%`** | **`0.594×` / `0.593×` time**, `1.259×` alloc |
| `DictionaryBench(Entries=4)` Write | `4,720` / `4,784` | `4.156 µs` / `3.906 µs` | **`2,328 B`** | **`-50.7%` / `-51.3%`** | non-comparable |
| `DictionaryBench(Entries=4)` Read | `18,624` / `18,688` | `6.879 µs` / `6.681 µs` | **`7,920 B`** | **`-57.5%` / `-57.6%`** | non-comparable |
| `DictionaryBench(Entries=256)` Write | `89,288` / `89,352` | `191.0 µs` / `189.3 µs` | **`49,040 B`** | **`-45.1%` / `-45.1%`** | non-comparable |
| `DictionaryBench(Entries=256)` Read | `778,528` / `778,592` | `270.5 µs` / `272.1 µs` | **`90,448 B`** | **`-88.4%` / `-88.4%`** | non-comparable |
| `DictionaryBench(Entries=4096)` Write | `1,387,031` / `1,387,095` | `3.176 ms` / `3.149 ms` | **`763,106 B`** | **`-45.0%` / `-45.0%`** | non-comparable |
| `DictionaryBench(Entries=4096)` Read | `12,458,556` / `12,458,620` | `4.226 ms` / `4.474 ms` | **`1,448,556 B`** | **`-88.4%` / `-88.4%`** | non-comparable |

### 3. Token & suspended async families (`DefaultJob`, `0fb3f61`)

| Benchmark | `0fb3f61` Mean / Alloc | Throughput | Comparator | Ratio vs Comparator |
| --- | ---: | ---: | --- | ---: |
| `NamespaceTokenBench.PublicSpanRead(100000)` | **`125.799 ms` / `57.97 MiB`** | `81.9 MiB/s` | `public-span` (no native push peer; faster & smaller than `NativeStreamRead` `141.467 ms` / `68.67 MiB`) | `1.000×` |
| `NamespaceTokenBench.PublicSequenceRead(100000)` | `134.531 ms` / `57.97 MiB` | `76.6 MiB/s` | `PublicSpanRead(100000)` | `1.069×` time, `1.000×` alloc |
| `NamespaceTokenBench.PublicStreamRead(100000)` | `152.664 ms` / `71.52 MiB` | `67.5 MiB/s` | `NativeStreamRead(100000)` (`141.467 ms` / `68.67 MiB`) | `1.079×` time, `1.041×` alloc |
| `NamespaceTokenBench.PublicWrite(100000)` | `71.007 ms` / `42.30 MiB` | `145.1 MiB/s` | `NativeWrite(100000)` (`23.007 ms` / `34.31 MiB`) | `3.086×` time, `1.233×` alloc |
| `NamespaceTokenBench.PublicStreamWrite(100000)` | `89.898 ms` / `42.30 MiB` | `114.6 MiB/s` | `NativeWrite(100000)` (sync peer vs async completed stream) | `3.907×` time, `1.233×` alloc |
| `SuspendedTokenReadBench.PublicRead` | **`158.621 µs` / `132,040 B`** | `104.1 MiB/s` | `NativeRead` (`217.565 µs` / `419,246 B`, synthetic async) | **`0.729×` time, `0.315×` alloc** |
| `SuspendedTokenWriteBench.PublicWrite` | `136.498 µs` / **`19,912 B`** | `121.0 MiB/s` | `NativeWrite` (`55.880 µs` / `85,280 B`, synthetic async) | `2.443×` time, **`0.233×` alloc** |

## Post-R1/R2 verified baseline (`507f78d`)

**Measured source:** `507f78d05f56f65216fc80c99a05f388dfb4edad` (Release build `System.Text.Xml.slnx -c Release`, 0 warnings/0 errors).

**Environment:** SDK `10.0.300`, runtime `.NET 10.0.8 (10.0.8, 10.0.826.23019)` `X64 RyuJIT x86-64-v3`, Concurrent Workstation GC, Linux CachyOS `7.3.6-3-cachyos x86_64`, AMD Ryzen 9 5900X (`12 cores / 24 logical`, CPU governor `performance`), sequential CPU 2 affinity (`taskset -c 2`). Observed child Core SHA-256 across all BDN cases: `9F3BABD2E0E30EAEFBD2AC20D555BEDC7C73C89B1D5085339FD9CE1A0A2D642D`.

### Correctness preflight gates (all 7 verify switches pass)

All verification switches in `benchmarks/System.Text.Xml.Benchmarks` exited `0` in Release before measurement:

- `--verify-only`: `equivalent-xml-string-api-v1` (3 cases, 6 ops each) — pass.
- `--verify-generated-utf8`: `fixed-generated-utf8-verification-v1` (3 cases + bounded sink `SinkLimitException` prefix check) — pass.
- `--bdn-verify`: **58/58** fixture/carrier preflights passed (up from 57 with `EnumValidationBench`).
- `--cold-flat-verify`: **8/8** fixture routes passed.
- `--cold-nested-verify`: **16/16** fixture routes passed.
- `--nested-retention-verify`: **8/8** fixture routes passed.
- `--token-peak-verify`: **4/4** incremental fixture routes passed.

### Representative BDN (`--job short`) and probe summary

A 117-row summary was captured across 9 representative families (`NamespaceTokenBench`, `SuspendedTokenWriteBench`, `SuspendedTokenReadBench`, `ScalarRootBench`, `FlatBench`, `NestedBench` `Items=10,256`, `LongTextBench`, `DictionaryBench`, `DefaultNamespaceBench`), recording exact commit, SDK/runtime/OS/CPU/affinity, `core_sha256`, `mean_ns`, `median_ns`, `error_ns`, `sample_sd_ns`, `retained_n`, 99.9% CI, `managed_B_per_op`, `Gen0/1/2` per 1,000 ops, `documents_per_second`, `MiB_per_second`, comparator identity (`comparison_kind`, `comparison_case`), and latency/allocation ratios.

> **Important methodological note (`--job short` vs `DefaultJob`):** BDN `ShortRun` (`IterationCount=3, WarmupCount=3`) finishes before TieredPGO/Tier1 JIT reaches steady state on sub-millisecond methods and yields wide `N=3` 99.9% confidence intervals. Even unchanged `NativeRead` controls measure ~`2–3×` slower here than in the `DefaultJob` `a6f8eca` campaign (while longer-running `NamespaceTokenBench.NativeWrite(40000/100000)` matches within `1–2%`). Use managed `B/op` (allocation deltas are clock/JIT-count invariant) and same-run Native ratios directly; do **not** compare `ShortRun` latencies directly against `DefaultJob` latencies from the earlier `a6f8eca` warm run as a cross-revision timing delta.

Key post-R1/R2 verified outcomes on `507f78d`:

1. **Source generator & one-pass fast path:** `GeneratedDefault` on eligible flat, scalar, plain/escaped/Unicode long-text, and nested read contracts now outperforms both native `XmlSerializer` and reflection/metadata routes by large margins:
   - `FlatBench`: `GeneratedDefaultRead` `0.350 µs / 1,088 B` (`0.070×` Native time, `0.245×` Native alloc, `2,853,832 docs/s`, `187.79 MiB/s`; allocation `-12,736 B` vs `a6f8eca`). `GeneratedDefaultWrite` `0.137 µs / 928 B` (`0.102×` Native time, `0.112×` Native alloc, `7,295,865 docs/s`, `480.09 MiB/s`).
   - `NestedBench`: `GeneratedDefaultRead` runs `14.957 µs / 4,592 B` at `Items=10` (`0.459×` Native time, `0.431×` Native alloc) and `73.466 µs / 120,816 B` at `Items=256` (`0.149×` Native time, `257.21 MiB/s`; allocation `-230,968 B` vs `a6f8eca`).
   - `LongTextBench`: `GeneratedDefaultRead` Plain `1.659 µs / 20,824 B` (`0.027×` Native time, `0.224×` Native alloc, `5,774.30 MiB/s`), Escaped `175.901 µs / 155,912 B` (`0.828×` Native time), Unicode `92.929 µs / 20,824 B` (`0.219×` Native alloc). `GeneratedDefaultWrite` drops allocations `64–78%` vs `a6f8eca` (`10,776 / 28,272 / 18,272 B`).
2. **XML 1.0 reader, DTD budgets, & stream bulk decoding and `XmlByteReader` span reflection path:**
   - Small/flat `ReflectionRead` allocations dropped significantly vs `a6f8eca`: `FlatBench.ReflectionRead` `13,760 → 8,272 B` (`-39.9%`), `DefaultNamespaceBench.ReflectionRead` `14,888 → 9,624 B` (`-35.4%`), `ScalarRootBench.PublicRead` `12,272 → 4,936 B` (`-59.8%`), `LongTextBench.ReflectionRead(Plain/Unicode)` `-23,864 / -24,696 B`.
   - Tradeoffs/residuals on larger reflection/metadata graphs: `NestedBench.ReflectionRead(256)` increased from `351,720 → 942,432 B` (`15.252×` Native alloc), `LongTextBench.ReflectionRead(Escaped)` `257,352 → 932,904 B`, and `DictionaryBench` reads (`256/4096` entries) increased from `465,752 / 7,292,020 B` to `778,528 / 12,458,556 B`.
3. **UTF-8 token reader/writer conformance, quotas, & optimizations:**
   - `NamespaceTokenBench` span/sequence/stream reads reduced allocations by `~15–17%` at `160–100,000` items (e.g., `PublicStreamRead(100,000)`: `86,188,792 → 74,990,432 B`, `1.041×` Native `72,009,509 B`; `PublicSpanRead(100,000)`: `71,979,496 → 60,781,635 B`). `PublicStreamWrite` saves `3,424 B` across all sizes.
   - `SuspendedTokenReadBench` (`160` items, `17,317 B`, `963` events, synthetic 1-suspension async): `PublicRead` achieves `1.001×` Native latency (`670.280 µs` vs `669.738 µs`) at `0.330×` Native allocations (`132,040 B` vs `400,530 B`). `SuspendedTokenWriteBench.PublicWrite`: `397.205 µs / 20,208 B` (`1.873×` time, `0.237×` alloc vs Native `212.040 µs / 85,280 B`).
   - Quick `--tokens` probe (`equivalent-utf8-token-probe-v1`): `tiny` (2 items, `209 B`) `public write` `650.73 ns / 1,600 B` vs `native write` `896.02 ns / 8,056 B`, `public read` `1,765.83 ns / 3,512 B` vs `native read` `1,804.94 ns / 4,671.2 B`; `medium` (160 items, `15,693 B`) write `35.47 µs / 49,480 B` vs native `28.43 µs / 66,336 B`, read `94.72 µs / 89,304 B` vs native `83.50 µs / 102,112 B`; `large` (10,000 items, `980,013 B`) write `2.686 ms / 3,078,328 B` vs native `2.931 ms / 4,127,128 B`, read `6.528 ms / 5,451,240 B` vs native `6.295 ms / 5,476,320 B`.
   - Incremental `--token-peak` (`wait4 ru_maxrss KiB`, 3 rotated children per size/route): `40,000` items (`4,320,037 B`) median `61,088 KiB` (`[61024, 61088, 61412]`) vs Native `61,004 KiB` (`[60964, 61004, 61024]`); `100,000` items (`10,800,037 B`) median `61,108 KiB` (`[60876, 61108, 61236]`) vs Native `61,056 KiB` (`[61028, 61056, 61140]`). Memory stays constant (~`61 MiB` total process RSS) across the 2.5× payload jump.
   - Explicit noncomparables retained: `DictionaryBench` (`native-not-comparable`, no native `IDictionary` support; reflection/default/metadata write at 4,096 entries allocates `1,387,031–1,387,095 B`, `-360 KB` vs `a6f8eca`), `NamespaceTokenBench.PublicSpanRead`/`PublicSequenceRead` (`public-span (no native push peer)`), `NamespaceTokenBench.PublicStreamWrite` (`native-sync-owned-write (public stream async completed)`), and `SuspendedToken*Bench` (`native-synthetic-async`).
4. **Process-fresh cold probes (`--cold-flat`, `--cold-nested`):**
   - `--cold-flat` (40 fresh processes, 5 launches/route, medians `[min–max]`): `default-read` **`9.857 ms / 3,760 B`** (`[9.795–10.042]`) and `default-write` **`9.109 ms / 2,840 B`** (`[9.063–9.243]`) — both ~`2.9–3.0×` faster and `81–111×` lower calling-thread allocations than Native (`28.366 ms / 307,168 B` read, `26.992 ms / 316,720 B` write), and sharply down from `a6f8eca` (`87.469 ms / 37,048 B` and `27.556 ms / 13,256 B`). `metadata-read` `28.361 ms / 24,440 B`, `metadata-write` `30.787 ms / 16,512 B`, `reflection-read` `36.876 ms / 62,856 B`, `reflection-write` `40.008 ms / 54,928 B`.
   - `--cold-nested` (48 fresh processes, 3 launches/size/route): at `Items=10`, `default-read` **`10.975 ms / 6,536 B`** vs Native `33.476 ms / 532,904 B` (`metadata-read` `30.441 ms / 79,552 B`, `reflection-read` `38.388 ms / 170,864 B`); writes remain metadata-driven (`default-write` `33.669 ms / 39,728 B`, `metadata-write` `33.060 ms / 39,152 B`, `reflection-write` `41.153 ms / 128,864 B` vs Native `27.669 ms / 538,368 B`). At `Items=256`, `default-read` **`11.636 ms / 122,664 B`** vs Native `33.263 ms / 581,464 B`; `default-write` `35.857 ms / 212,728 B` vs Native `27.495 ms / 612,560 B`.
5. **Reflection & metadata write evaluation:**
   - `--write-cost` (`524,288` iterations/batch, `111 B` wire): `generated metadata string API` **`1,864.22 ns / 4,152.0 B`** vs `hand-written fixed-model writer` (`BCL XmlWriter`) **`746.13 ns / 14,584.0 B`** (`2.50×` latency, `0.28×` alloc).
   - `--generated-write-cost`: `generated metadata string API` **`1,879.26 ns / 4,152.0 B`** vs `build-time generated direct writer` **`739.44 ns / 14,584.0 B`** (`2.54×` latency, `0.28×` alloc).
   - `XmlSerializer` / `FifthEditionXmlWriter` (`CoreXmlWriterSettings`) carries no redundant BCL `XmlWriterSettings.Clone()` allocation on the current write path (on `.NET 10.0.8`), alongside `Utf8XmlWriter`/`Utf8XmlNamespaceScope` allocation/quota optimizations and serializer allocation reductions.
   - In BDN, `FlatBench.GeneratedDefaultWrite` (`0.137 µs / 928 B`) proves direct generated UTF-8 writers eliminate metadata dispatch overhead on eligible flat models, and `DefaultNamespaceBench.GeneratedDefaultWrite` (`8.268 µs / 2,696 B`, generated `SerializeHandler` with `namespaceMode: true` scope overhead) outperforms `DefaultNamespaceBench.ReflectionWrite` / `GeneratedMetadataWrite` (`12.675–13.062 µs / 4,176–4,240 B`, metadata/object-writer bound). By contrast, `FlatBench.ReflectionWrite` (`13.810 µs / 3,144 B`), `FlatBench.GeneratedMetadataWrite` (`13.788 µs / 3,208 B`), and `NestedBench` writes (`92.7–133.9 µs` at `Items=10`, `3,275–3,356 µs` and `176 KB` at `Items=256`, `~16×` Native latency) remained metadata/object-writer bound prior to the `0fb3f61` reflection/metadata write optimization.

## Regression acceptance budgets & variance/repeat policy

### Gate separation: CI preflight vs. controlled Release benchmarks

- For Debug and Release preflights, the verification workflow runs `--verify-only`, `--verify-generated-utf8`, `--bdn-verify` (65/65), `--cold-flat-verify` (8/8), `--cold-nested-verify` (16/16), `--nested-retention-verify` (8/8), and `--token-peak-verify` (4/4). Verifies literal-byte/string, typed-value, ordered-event oracles, and loaded-Core identity. Use a dedicated host for timing.
- Run `--bdn --filter '*XmlDomBench*'` to compare the read-only UTF-8 DOM with `System.Xml.XmlDocument` on one or 128 mixed-content items. Each invocation parses the same complete bytes and returns an array of local names, namespace URIs, qualified attribute values and descendant text. The native path needs a read-only stream; the owned DOM copies the input into pooled storage. This measures parsing plus projection, not writing, editing, or a serializer.
- **Controlled Release benchmark gate (performance PRs & release candidates):** Executed sequentially in `Release` (`-c Release`) on quiet dedicated hardware with fixed CPU affinity (`taskset -c 2`), `performance` CPU frequency governor, explicit runtime flags (`DOTNET_TieredCompilation=1`, `DOTNET_TieredPGO=1`, `DOTNET_TC_QuickJit=1`, `DOTNET_TC_QuickJitForLoops=0`, `DOTNET_ReadyToRun=1`), and matched same-host baseline + unchanged Native control rows.
  - Use BDN `DefaultJob` (retained `N >= 12`) for latency acceptance decisions.
  - Use `--job short` (`N = 3`) strictly as a fast (~5–12 min) allocation canary and coarse directional check.

### Metric units & per-workload regression acceptance budgets

All throughput rates use `docs/s = 1e9 / mean_ns` and `MiB/s = docs/s * document_bytes / 1048576` (UTF-16 string-API cases omit `MiB/s`).

| Workload family | Primary metrics & units | Latency regression budget (`DefaultJob` mean & median vs matched baseline) | Allocation & GC budget (`B/op`, `Gen0/1/2` per 1k ops, `ru_maxrss KiB`) |
|---|---|---|---|
| **Native controls** (`NativeRead`, `NativeWrite`, `NativeStreamRead`) | `ns/op`, `B/op` | Sanity band: `±5%` (`±15%` in `--job short`); violation invalidates run as host noise | `±128 B/op` (or `±1%` for multi-MiB payloads) |
| **Direct fast-path flat/scalar** (`FlatBench.GeneratedDefault*`, `ScalarRootBench`) | `ns/op`, `docs/s`, `MiB/s`, `B/op` | `<= +5%` (`docs/s >= 0.95×` baseline) | **Zero-regression (`+0 B/op`)**; `Gen1 = 0`, `Gen2 = 0` |
| **Object reflection/metadata & nested/text/dict** (`NestedBench`, `DefaultNamespaceBench`, `LongTextBench`, `DictionaryBench`) | `ns/op`, `docs/s`, `MiB/s`, `B/op`, `Gen0/1/2` | `<= +5%` (`<= +15%` `--job short` directional canary) | `<= +1% B/op` (or `<= +64 B/op` for fixtures `< 4 KiB`); `Gen2/1000` `+0` for `Items <= 256` |
| **Token layer** (`NamespaceTokenBench`, `SuspendedToken*Bench`, `--tokens`) | `ns/op`, `docs/s`, `MiB/s`, `B/op`, `Gen0/1/2` | `<= +5%` (`docs/s` & `MiB/s >= 0.95×` baseline) | **`+0 B/op`** on fixed-stage/pooled writer and scope overhead (`PublicWrite`, `PublicStreamWrite` stage, and reader/writer scratch pools); `<= +1%` on materialized `Token[]` outputs (`PublicSpanRead`, `PublicSequenceRead`, `PublicStreamRead`) |
| **Cold first-operation** (`--cold-flat`, `--cold-nested`) | `ms` median `[min–max]`, calling-thread `B` | `<= +10%` median `ms` (`>= 5` Flat / `>= 3` Nested rotated launches) | `<= +2%` (or `<= +512 B` for small metadata paths) |
| **Incremental peak RSS** (`--token-peak`, Linux `wait4`) | `ru_maxrss KiB` median across 3 rotated children | N/A (correctness + streaming memory probe) | `<= +3%` (`<= +2,048 KiB` around ~`61 MiB`); `abs(median_100k - median_40k) <= 1,024 KiB` |

### Variance, repeat, independent rerun & exception rules

1. **Variance gate:** On `DefaultJob` (`N >= 12`), require `sample SD / mean <= 5%`. Any candidate or control row with `SD / mean > 5%` triggers **at most one** predeclared diagnostic rerun of that affected family on a quiet host; never average across failed/noisy runs or cherry-pick the lowest sample (all raw BDN JSON/CSV/logs and `stx-throughput-*.json` artifacts remain preserved). Two consecutive noisy runs (`SD / mean > 10%`) or Native control drift outside `±5%` reject timing acceptance as unresolved host noise.
2. **Zero tolerance on deterministic allocation regressions:** Managed `B/op` on synchronous paths is independent of CPU clock/JIT warmup; exceeding the allocation budget fails even if latency improves, unless covered by a predeclared exception.
3. **Exception authority:** Intentional latency-for-allocation or conformance-for-speed tradeoffs (such as compliance guards) require a predeclared written rationale, matched before/after receipt archive, owner approval, and explicit baseline re-pin—never silent threshold relaxation.
4. Keep the original .NET 10.0.8 baseline on SDK 10.0.300 separate from
   [the .NET 11 measurements](#reproducing-the-pipeline-comparison). Compare
   runtime async settings on the same runtime and record whether the driver,
   the library or both used runtime async.

## Durable BenchmarkDotNet harness

See [the benchmark program documentation](../benchmarks/System.Text.Xml.Benchmarks/README.md#benchmarkdotnet-comparable-public-serializer-operations)
for `--bdn` and `--bdn-verify`. The warm owned byte-array/span and synchronous borrowed
stream matrices use genuine native BCL reads and writes plus reflection, generated Default
and generated Metadata. The separate eight async API cases use completed in-memory I/O
and no fabricated native async peer. Four additional async cases guarantee one incomplete
synthetic memory-transport await, including release scheduling and full public completion;
these are not physical I/O or backpressure measurements. The separate 35 namespace-aware token cases
compare native/public complete stream reads and owned writes, plus public span/sequence
push reads, through 4,320,037- and 10,800,037-byte documents. The token owned-write
category includes the public async Stream adapter with a 4096-byte stage, completed
MemoryStream transport, explicit completion/flush and owned byte-array output;
its genuine native peer is synchronous. A separate two-case synthetic suspended
async token write pair compares genuine native async XmlWriter and public async
Utf8XmlStreamWriter on the same reused memory sink, observing one incomplete
nonempty transfer and full settlement, with owned result copy. Scheduler/controller
costs are included; two corresponding synthetic suspended async read cases use
complete ordered event arrays with independent event/EOF/ownership checks on a
reused read-only input. No physical transport/backpressure claim. The 18 dictionary object cases compare reflection and actual generated metadata
routes separately, with no native `XmlSerializer` peer for dictionary members. The separate
24 string API cases match complete owned string operations against genuine native peers,
without timed UTF-8 transcoding or byte-handler claims. Six library-only nullable
attribute owned writes distinguish direct generated output from metadata without a
fabricated native peer. The nested owned-byte/span size ladder includes 256- and
32,768-item graphs (19,814 and 2,632,314 UTF-8 bytes), with genuine native peers
and full value/byte oracles. Eight comparable flat integral-width cases add signed/unsigned
extreme values in attributes and elements, with identical native and owned literals. Eight positive
init-only/required-present cases compare the same all-present native document, not required-policy parity.
Three additional synthetic deferred transfer/flush writes and one staged two-deferred-input scalar read
remain library-only async cases. Four synchronous scalar-root cases compare the
same independent 28-byte escaped string document with native XmlSerializer and
public built-in scalar dispatch (no generated scalar distinction). Six case-insensitive nested reads
use the matching exact Nested3/Nested256 fixtures plus alias correctness checks; compare the enabled
option's reflection/Default/Metadata routes with existing case-sensitive controls. Across 361 cases, 57 fixture/carrier preflights check literal-byte/string, typed-value
and/or ordered expanded-name event oracles for the applicable operations, record loaded Core
and fixture hashes, and export raw BenchmarkDotNet results with allocated bytes/op.
CI gates preflight correctness, not timing. Warm jobs also export actual per-case
[document/byte throughput and optional compiler/runtime capture](../benchmarks/System.Text.Xml.Benchmarks/README.md#compiler-and-runtime-capture).
On the exact throughput-reporting source `1e16d490eaa6208881ecc2387c6d408f8fd56591`
(integrated as `da678c03d048e1ab32e43b844111ea8ffff9571a`, same tree), the capture
recipe was independently checked over nine actual parent/child compilations,
1,887 precompile input occurrences and 212 matching portable-PDB document hashes
(including 18 generator outputs). Nine late SDK globalconfig and nine SourceLink
occurrences had endpoint-only hashes. Two real warm Flat write cases, SDK10.0.300,
.NET10.0.8, Ryzen 5900X CPU2 with explicit observed child tiering/PGO/QuickJit/ReadyToRun
settings, independently checked the same 69-byte literal, actual child identities,
13 retained Result samples each, and reported rates:

| Route | Mean ns ± error | Documents/s | MiB/s | B/op |
|---|---:|---:|---:|---:|
| Native | 626.253 ± 7.232 | 1,596,800 | 105.075 | 8,296 |
| Generated Default | 804.620 ± 5.325 | 1,242,823 | 81.782 | 1,040 |

Raw provenance receipt retained in local verification notes (`receipt.md`).
This is a bounded configured-profile observation, not a historical speedup,
cryptographic attestation, per-method JIT proof or controlled regression budget.
The same harness can opt into exact-version
local Core and SourceGeneration packages using the [package-consumer mode](../benchmarks/System.Text.Xml.Benchmarks/README.md#package-consumer-benchmark-mode);
actual child package/PE/analyzer provenance is required for package-consumer measurements.
The separate process-fresh Flat and Nested10/256 probes cover selected initialization
plus one first public operation per child, excluding runtime startup; see the
[cold-flat](../benchmarks/System.Text.Xml.Benchmarks/README.md#process-fresh-flat-first-operation-probe)
and [cold-nested documentation](../benchmarks/System.Text.Xml.Benchmarks/README.md#process-fresh-nested-first-operation-probe).
The separate [incremental token read peak-memory probe](../benchmarks/System.Text.Xml.Benchmarks/TOKENS.md#incremental-token-read-process-peak-memory)
uses full event validation without a materialized result array, and direct Linux
child resident high-water observations for both multi-MiB sizes. The current
12-child actual measurements are reported in [PERFORMANCE.md](PERFORMANCE.md#post-r1r2-verified-baseline-507f78d),
not managed heap peaks or controlled release budgets.
A separate bounded [Nested32768 post-full-GC observation](../benchmarks/System.Text.Xml.Benchmarks/README.md#managed-retention-observations)
checks sampled weak identities, not whole-graph retention or peak memory. Broader cold, incremental/raw and peak-memory
coverage, real transport/backpressure, expanded model/profile and repeatable-hardware regression policies remain open; this
harness is not a library-wide performance acceptance or a controlled release baseline.

The summaries recorded in [PERFORMANCE.md](PERFORMANCE.md) preserve the historical warm numeric baselines (`a6f8eca`, `507f78d`, `0fb3f61`) and subsequent verified measurements.
They provide revision-qualified descriptive evidence, not controlled release acceptance.

## Historical equivalent-XML string benchmark correctness foundation

Historical tool profile: `equivalent-xml-string-api-v1`. Run from the repository root:

```sh
dotnet run --project benchmarks/System.Text.Xml.Benchmarks -c Release --no-build -- --verify-only
dotnet run --project benchmarks/System.Text.Xml.Benchmarks -c Release --no-build -- 1000
```

This is a local warm **string-API** probe, not a CPU/stack/allocation profile, controlled release
baseline, regression threshold or superiority claim. The JSON report retains108 raw trials and
18 independently calculated timing/allocation median pairs. Six operations rotate across six
rounds (each position once), after1000 warmups per operation. Large cases use N/32, minimum1;
reported actual N must be used. Per-thread allocations exclude other threads. No affinity,
frequency, concurrent-load or tiered-JIT isolation. CLI default20000/positive integer remains;
extra/mixed/malformed/overflow/nonpositive arguments reject. Measurements require Release.

All fixtures must validate BEFORE any warmup/timing: ordinal-exact reflection/generated writes,
strict Id/ordinal Name/ordered-list roundtrips, and native BCL XML-tree comparison using bounded,
DTD-prohibited readers. Native writer settings match core (including Entitize); native read includes
the same reader wrapper and EOF check, so wrapper costs are measured. Every reader uses the SAME
common wire. This is not identical raw API work, malformed-input parity or UTF8-stream measurement.

**BCL writes are not always byte-identical.** Empty Name yields `<Name />` versus `<Name></Name>`.
For this fixed simple model only, native comparison normalizes the empty-content spelling flag in
privately owned preflight DOMs before standard XNode.DeepEquals. Actual serialized strings/models
are untouched. It is not general XML semantic equality, C14N or a production DOM implementation.
Post-run output byte lengths/hashes/equality flags expose lexical differences, but are endpoint
observations—not attestation of every timed output. Empty-tag normalization adds no timed work.

Executed SDK10.0.300/.NET10.0.8/CachyOS x64/Ryzen9 5900X smoke run (N1000 requested):

| Case | Actual N | Write ns/op reflection / generated / BCL | Read ns/op reflection / generated / BCL | Output UTF8 bytes reflection / generated / BCL |
|---|---:|---|---|---|
| Empty string/list |1000|4013.6 /3863.4 /2901.2|1317.1 /1213.5 /3018.3|50 /50 /45|
| Unicode/escaping/CRLF text |31|36819.4 /38250.0 /33900.0|28054.8 /28135.5 /30083.9|7282 /7282 /7282|
| 256 signed list items |31|116314.5 /115777.4 /80233.9|32971.0 /32537.1 /27711.3|4100 /4100 /4100|

Tiny31-operation batches and uncontrolled conditions make these **smoke observations only**; do
not rank implementations or compare them as regressions against the older unequal-wire probes.
Full historical allocation medians and raw sample metadata remain in git history; raw local JSON remains ignored.

Three real benchmark verify attempts exited134 before measurement and remain preserved:
(1) negative self-check assumed valid controls, masking an actual mismatch; (2) corrected preflight
revealed empty-tag byte inequality; (3) bare XNode.DeepEquals also distinguished null versus empty
content. Verified .NET10 XContainer source explains that last distinction; explicit comparison-only
normalization fixes it. Final self-check rejects changed Id/order/model fields, exact-wire tampering,
measurement before all preflights, and incorrect median. Final verify and smoke run exit0; six
intentional invalid-CLI probes exit134. All2016 unfiltered tests pass; separate Release build0/0.
See verification checkpoint38. No core/project/dependency/test-source change or baseline completion claim.

## Historical initial baseline (provisional)

Command: dotnet run --project benchmarks/System.Text.Xml.Benchmarks -c Release --no-build -- 100000

Environment: SDK10.0.300, .NET10.0.8, CachyOS Linux x64, AMD Ryzen9 5900X, frequency boost enabled.
Five sequential rounds per operation after 1,000 warmups; median elapsed-time sample shown.
No CPU affinity/frequency isolation or concurrent-load control. GC.GetAllocatedBytesForCurrentThread
excludes allocations on other threads. This is a small reproducible probe, not a release benchmark suite.

Initial cf44593 local run:

| Path | ns/op | B/op |
|---|---:|---:|
| Reflection serialize | 1,319.5 | 15,112.0 |
| Generated serialize | 1,322.5 | 15,112.0 |
| BCL XmlSerializer serialize | 1,501.3 | 15,872.0 |
| Reflection deserialize | 1,869.4 | 11,495.7 |
| Generated deserialize | 1,818.9 | 11,495.7 |
| BCL XmlSerializer deserialize | 3,507.3 | 13,824.0 |

Cold reflection serialization observed 11.626ms (includes JIT); generated 0.463ms ran AFTER it and
was partially pre-JITed. Those cold values are NOT comparable source-generation speedup evidence.
A shorter 10k-iteration run had substantially different timings due to warmup/tiering/noise.
Wire shapes and output declarations/namespaces differ from the BCL serializer. Do not generalize
these numbers to arbitrary models, XML processors, STJ JSON, machines or runtime versions.

## Checkpoint2 reader-guard probe

Same command/environment, no controlled before/after experiment:
reflection/generated serialize **1337.0 / 1280.2ns**, BCL1464.3ns;
reflection/generated deserialize **1946.4 / 1827.6ns**, BCL3329.3ns.
Allocations remained **15112B/op write**, **11495.7B/op read** for both library paths;
BCL15872B /13824B. Valid element guard checks do not materialize a document or per-node buffers.
These noisy samples do not establish a speedup or prove absence of a regression.

## Optimizations present

- Per-options ConcurrentDictionary<Type, Lazy<XmlTypeInfo>> caches exactly-once contract construction.
- Static GetOrAdd factory plus explicit state avoids allocating an instance factory delegate on cache hits.
- Frozen options and immutable metadata; operation-local cycle and seen-member state.
- Expanded-name member maps; no repeated linear property search during reads.
- Collection-shape cache; reflection discovery not repeated per collection.
- Generated typed getters/setters/constructors, with thread-safe Lazy metadata publication.
- Direct XmlReader/XmlWriter stream traversal; no intermediate DOM for serializer operations.

## Status & open performance tracks

- Closed/delivered foundation & verified baselines: durable BenchmarkDotNet harness, finite token/object/profiling witnesses, generated one-pass fast path (`FlatBench`, `NestedBench`, `LongTextBench` `GeneratedDefault`), UTF-8 token optimizations, `XmlByteReader` span reflection reader, streaming `IBufferWriter<byte>` / `Stream` / `string` `TrySerialize` + `XmlSerializerContext.Options` caching, generalized reflection/metadata write optimization, and the `0fb3f61` full `DefaultJob` (`N >= 12`) 187-case steady-state baseline.
- Dedicated-hardware benchmark CI: automated dedicated-hardware `DefaultJob` CI runner integration remains unprovisioned (see [BACKLOG-AND-NEXT-STEPS.md](BACKLOG-AND-NEXT-STEPS.md)).
- The current [.NET 11 and C# 15 review](ENGINEERING.md#servicing-and-contract-review) covers `.NET 11` / `C# 15` platform changes. Deployment checks apply to the specific published test binaries.

## Reflection writing of required attributes

The three-stage study holds the
corrected 5,000-entry FHIR Directory fixture constant. On .NET 11.0.1 the median
reflection GET used 11,240,373 B/request originally, 3,176,114 after initial attribute-write updates and
378,442 after adding required-attribute support to eligible write plans. Throughput
was 4.5, 4.6 and 15.5 requests/s respectively. Source generation remained lower at
138,346 B/request and higher at 43.5 requests/s. These are six trials at concurrency
one with an in-process client. The same study includes .NET 10.0.8, POST,
direct writer controls, per-process ranges and allocation traces.

## Isolated per-width SIMD kernel qualification

After retiring unmeasured custom `Vector512` overrides over .NET 10+ `SearchValues<T>` and converting all retained explicit SIMD kernels to self-contained per-width dispatch, isolated per-width microbenchmarks (`benchmarks/System.Text.Xml.Benchmarks/SimdKernelMicrobenchmarks.cs`) were executed with BenchmarkDotNet `v0.15.8` on `.NET 10.0.8` (AMD Ryzen 9 5900X, Linux CachyOS, `x86-64-v3` AVX2, `IterationCount=6`, `WarmupCount=3`, `LaunchCount=1`).

Reproduce locally across `Scalar` (`DOTNET_EnableHWIntrinsic=0`), `Vector128` (`DOTNET_EnableAVX2=0`, `DOTNET_EnableAVX512F=0`), and `HostDefault` (AVX2 on x64 AVX2, AVX-512 on AVX-512 hosts, AdvSimd on ARM64):

```bash
dotnet build benchmarks/System.Text.Xml.Benchmarks/System.Text.Xml.Benchmarks.csproj -c Release
STX_SIMD_BENCH_LENGTHS=64,4096 dotnet benchmarks/System.Text.Xml.Benchmarks/bin/Release/net10.0/System.Text.Xml.Benchmarks.dll --simd-bdn
```

Verify functional and OS guard-page boundary safety (`SimdGuardPageTests`, lengths `0..136`) across all local ISA fallback modes via:

```bash
bash tools/stx-workflow/run-simd-matrix.sh
```

### Measured x64 per-width results (`.NET 10.0.8`, AMD Ryzen 9 5900X)

| Kernel | Length | Scalar (`HWIntrinsic=0`) | `Vector128` (`AVX2=0`) | `AVX2` (`HostDefault`) | AVX2 vs Scalar | AVX2 vs V128 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `XmlBase64Whitespace.WhitespaceCount` | 64 B | `28.55 ns` | `2.28 ns` | **`1.43 ns`** | **20.0×** | **1.59×** |
| `MemoryExtensions.CountAny(XmlWhitespaceBytes)` *(BCL control)* | 64 B | `37.02 ns` | `18.35 ns` | `17.12 ns` | 2.2× | 1.07× |
| `XmlBase64Whitespace.RemoveSpacing` | 64 B | `41.04 ns` | `11.32 ns` | **`9.96 ns`** | **4.1×** | **1.14×** |
| `XmlCharacterScan.CountCrLf` | 64 ch | `26.32 ns` | `8.24 ns` | **`4.25 ns`** | **6.2×** | **1.94×** |
| `XmlByteScan.HasNoForbiddenXmlBytes` | 64 B | `20.34 ns` | `2.11 ns` | **`1.56 ns`** | **13.0×** | **1.35×** |
| `XmlAsciiWrite.ValidateAndNarrowPlainText` | 64 ch | `40.54 ns` | `8.57 ns` | **`4.49 ns`** | **9.0×** | **1.91×** |
| `XmlEscapeScan.AttributeExpansion(byte)` | 64 B | `42.11 ns` | `4.99 ns` | **`1.23 ns`** | **34.2×** | **4.05×** |
| `XmlUtf8Transcoder.EncodeUniformPrefix` *(3-byte)* | 64 ch | *declined¹* | `22.07 ns` | **`12.81 ns`** | — | **1.72×** |
| `XmlSingleByteDecoder.Decode` *(Win-1252)* | 64 B | `60.00 ns` | `7.25 ns` | **`4.65 ns`** | **12.9×** | **1.56×** |
| `XmlPreflightSimd.CountCharsAndCanonicalTextBytes` | 64 B | `14.21 ns` | `4.68 ns` | **`2.31 ns`** | **6.1×** | **2.03×** |
| `XmlBase64Whitespace.WhitespaceCount` | 4,096 B | `2,193.09 ns` | `151.74 ns` | **`81.55 ns`** | **26.9×** | **1.86×** |
| `MemoryExtensions.CountAny(XmlWhitespaceBytes)` *(BCL control)* | 4,096 B | `2,610.66 ns` | `1,254.53 ns` | `1,215.53 ns` | 2.1× | 1.03× |
| `XmlBase64Whitespace.RemoveSpacing` | 4,096 B | `2,905.57 ns` | **`543.59 ns`** | `637.04 ns`² | **4.6×** *(V128: 5.3×)* | 0.85×² |
| `XmlCharacterScan.CountCrLf` | 4,096 ch | `1,722.51 ns` | `540.43 ns` | **`295.04 ns`** | **5.8×** | **1.83×** |
| `XmlByteScan.HasNoForbiddenXmlBytes` | 4,096 B | `1,463.26 ns` | `128.71 ns` | **`61.31 ns`** | **23.9×** | **2.10×** |
| `XmlAsciiWrite.ValidateAndNarrowPlainText` | 4,096 ch | `2,715.62 ns` | `530.16 ns` | **`294.05 ns`** | **9.2×** | **1.80×** |
| `XmlEscapeScan.AttributeExpansion(byte)` | 4,096 B | `3,054.70 ns` | `296.75 ns` | **`58.13 ns`** | **52.5×** | **5.10×** |
| `XmlUtf8Transcoder.EncodeUniformPrefix` *(3-byte)* | 4,096 ch | *declined¹* | `1,286.19 ns` | **`635.39 ns`** | — | **2.02×** |
| `XmlSingleByteDecoder.Decode` *(Win-1252)* | 4,096 B | `1,819.65 ns` | `336.46 ns` | **`269.42 ns`** | **6.8×** | **1.25×** |
| `XmlPreflightSimd.CountCharsAndCanonicalTextBytes` | 4,096 B | `879.81 ns` | `269.55 ns` | **`141.96 ns`** | **6.2×** | **1.90×** |

1. `XmlUtf8Transcoder.EncodeUniformPrefix` intentionally returns `0` immediately (`0.23 ns`) when `!Vector128.IsHardwareAccelerated` so the caller delegates directly to `Utf8.FromUtf16`.
2. Under dense (~6.7%) whitespace on 4 KiB inputs without `AVX512VBMI2`, `XmlBase64Whitespace.RemoveSpacing`'s AVX2 `Store32` path issues four lane extractions/unaligned stores per 32 B block (`637.04 ns`) vs `Vector128`'s two 8-byte stores (`543.59 ns`), while AVX2 wins on 64 B (`9.96 ns` vs `11.32 ns`) and whitespace-free blocks via single 32-byte stores.

### Pending hardware qualification

- **Physical AVX-512 (`Vector512` / `Avx512BW` / `Avx512Vbmi` / `Avx512Vbmi2`)** and **ARM64 (`AdvSimd.Arm64` / `Vector64`)** throughput measurements remain **unmeasured / pending physical hardware access** (the development host is x64 AVX2 without AVX-512). Retained `Vector512` and `Vector64` block logic is functionally covered by direct vector-width tests (`XmlCharacterScanTests`, `XmlByteScanTests`) and software fallback verification, and `SimdWidthConfig` automatically adds a `Vector256` (`DOTNET_EnableAVX512F=0`) vs `HostDefault` (AVX-512) comparison when run on an AVX-512 machine.

## Verified Stage & SIMD Measurements (`2020cc54` vs. `65414b54`)

All verification gates passed on integrated commit `2020cc54625a46be95ae91e00d2a26b76d72bcd8` (identical SIMD, security, and serialization code prior to the final harness/tools cleanup `088d9ea5`) on Linux CachyOS, AMD Ryzen 9 5900X (12C/24T, AVX2), `.NET SDK 11.0.101`, `.NET 10.0.8`:
- Preflight gates: `--verify-only` (`ByteEqualToCommonWire: true`), `--simd-verify`, `--bdn-verify` (`65/65`), and `--e2e-verify` (`13.54 s`) all passed.
- 3-mode SIMD width matrix (`tools/stx-workflow/run-simd-matrix.sh -c Release`): passed across `HostDefault`, `DOTNET_EnableAVX2=0`, and `DOTNET_EnableHWIntrinsic=0` on both `net10.0` and `net11.0` (`609/609` core + `9/9` crypto per cell).

> **Methodology separation:** Do not conflate `--stages-only` micro-stage medians, `--simd-bdn` microbenchmarks (`ShortRun` / 6-iteration BDN), `DefaultJob`, and E2E 38-workload comparisons. Each table below is labeled with its exact harness mode and baseline commit.

### Cryptography & CoreWCF.Security Stage Deltas (`--stages-only`, `2020cc54` vs. `65414b54`)

Measured with `System.Text.Xml.Cryptography.Benchmarks.dll --stages-only` against baseline `65414b54`:

| Suite / Workload / Stage | Baseline `mean_us` | Final `mean_us` | Delta | Baseline `alloc_B/op` | Final `alloc_B/op` | Alloc Delta |
|---|---:|---:|---:|---:|---:|---:|
| `xua-stages / xua-saml-envelope / stx-utf8-preflight` | 263.1 | 253.3 | -3.7% | 5,320 | **2,792** | **-47.5%** |
| `xua-stages / xua-saml-envelope / stx-enveloped-verify` | 1,306.4 | **649.7** | **-50.3%** | 23,763 | **6,563** | **-72.4%** |
| `xua-stages / xua-saml-envelope / stx-xua-single-verify` | 1,771.5 | **1,089.0** | **-38.5%** | 112,403 | **72,035** | **-35.9%** |
| `xua-stages / xua-saml-envelope / stx-xua-dual-verify` | 2,927.1 | **1,371.0** | **-53.2%** | 260,727 | **167,200** | **-35.9%** |
| `workload / soap-body-iti55 / stx-exc-c14n-sha256` | 321.2 | **198.4** | **-38.2%** | 3,533 | **589** | **-83.3%** |
| `workload / clinical-4k / stx-enveloped-verify` | 1,364.1 | **628.1** | **-54.0%** | 21,337 | **5,241** | **-75.4%** |
| `workload / clinical-4k / stx-enveloped-sign` | 1,927.7 | **894.3** | **-53.6%** | 22,932 | **14,036** | **-38.8%** |
| `workload / ns-wide-64ns-48attr / stx-exc-c14n-sha256` | 3,474.2 | **2,357.9** | **-32.1%** | 28,637 | **13,549** | **-52.7%** |
| `workload / ns-wide-64ns-48attr / stx-exc-c14n-sha256-segmented-4k` | 5,564.0 | **2,329.2** | **-58.1%** | 28,637 | **13,549** | **-52.7%** |
| `workload / clinical-64k / stx-utf8-preflight` | 1,952.9 | **344.3** | **-82.4%** | 4,704 | **2,288** | **-51.4%** |
| `workload / clinical-64k / stx-exc-c14n-sha256` | 4,765.0 | **1,607.8** | **-66.3%** | 2,848 | **264** | **-90.7%** |
| `workload / clinical-64k / stx-enveloped-verify` | 2,196.4 | **1,550.9** | **-29.4%** | 21,052 | **5,196** | **-75.3%** |
| `workload / clinical-64k / stx-enveloped-sign` | 4,794.2 | **1,708.0** | **-64.4%** | 86,323 | **77,547** | **-10.2%** |
| `streaming-685 / enveloping-xml-4k / stx-enveloping-verify` | 532.3 | **190.6** | **-64.2%** | 22,569 | **6,625** | **-70.6%** |
| `streaming-685 / multiref-soap-3ref / stx-multiref-verify` | 1,105.7 | **322.9** | **-70.8%** | 53,521 | **11,905** | **-77.8%** |
| `workload / clinical-1mb / stx-utf8-preflight` | 9,024.7 | **4,872.1** | **-46.0%** | 4,704 | **2,264** | **-51.9%** |
| `workload / clinical-1mb / stx-exc-c14n-sha256` | 13,774.2 | **5,759.7** | **-58.2%** | 2,838 | **254** | **-91.0%** |
| `xmlenc-686 / xmlenc-element-1mb / stx-xmlenc11-encrypt` | 11,522.5 | **6,212.5** | **-46.1%** | 9,523,497 | **2,900,828** | **-69.5%** |
| `wssec-688 / soap12-iti55-signed-only / stx-wssec-validate` | 509.1 | **336.5** | **-33.9%** | 111,078 | **31,126** | **-72.0%** |
| `att-689 / mtom-2doc-2mb-signed-inmem / stx-att-validate` | 3,997.9 | **2,527.5** | **-36.8%** | 6,412,022 | **2,135,918** | **-66.7%** |
| `att-689 / mtom-2doc-2mb-signed-diskspill / stx-att-protect` | 3,454.7 | **2,965.7** | **-14.2%** | 2,105,804 | **44,895** | **-97.9%** |
| `att-689 / mtom-2doc-2mb-signed-diskspill / stx-att-validate` | 3,954.9 | **3,263.5** | **-17.5%** | 546,573 | **158,557** | **-71.0%** |
| `workload / clinical-16mb / stx-exc-c14n-sha256` | 86,305.9 | **82,986.3** | -3.8% | 2,890 | **306** | **-89.4%** |
| `workload / clinical-16mb / stx-enveloped-verify` | 236,121.4 | **207,373.9** | **-12.2%** | 21,258 | **5,258** | **-75.3%** |

### SIMD Microbenchmarks (`--simd-bdn`, `STX_SIMD_BENCH_LENGTHS=64,4096`)

SIMD code in `Text/`, `Internal/FastPath/`, and `Cryptography/` was unchanged between `6d44e55b` and `2020cc54`.

Spot check on `2020cc54` (`*Base64_RemoveSpacing* *Encoding_CountUtf16Chars*`, 24 runs):

| Method | Length | Job | Baseline (`65414b54`) | `2020cc54` Mean | Scalar / BCL Control (`HostDefault`) | Notes |
|---|---:|---|---:|---:|---:|---|
| `Base64_RemoveSpacing_Simd` | 64 | HostDefault | 9.7434 ns | **11.218 ns** | 40.660 ns (`_Scalar`) | 3.62x vs Scalar |
| `Base64_RemoveSpacing_Simd` | 64 | Vector128 | 15.7320 ns | **10.742 ns** | 40.179 ns (`_Scalar`) | **-31.7%** vs baseline Vector128 |
| `Base64_RemoveSpacing_Simd` | 4096 | HostDefault | 631.8423 ns | **735.975 ns** | 2,938.576 ns (`_Scalar`) | 3.99x vs Scalar |
| `Base64_RemoveSpacing_Simd` | 4096 | Vector128 | 1,009.2057 ns | **636.507 ns** | 3,797.738 ns (`_Scalar`) | **-36.9%** vs baseline Vector128 |
| `Encoding_CountUtf16Chars_Simd` | 64 | HostDefault | *(new)* | **2.116 ns** | 52.148 ns (`BclGetCharCount`) | **24.6x** vs BCL |
| `Encoding_CountUtf16Chars_Simd` | 64 | Vector128 | *(new)* | **3.604 ns** | 59.996 ns (`BclGetCharCount`) | **16.6x** vs BCL |
| `Encoding_CountUtf16Chars_Simd` | 4096 | HostDefault | *(new)* | **138.800 ns** | 3,589.508 ns (`BclGetCharCount`) | **25.9x** vs BCL |
| `Encoding_CountUtf16Chars_Simd` | 4096 | Vector128 | *(new)* | **316.962 ns** | 4,116.456 ns (`BclGetCharCount`) | **13.0x** vs BCL |

Unchanged `XmlName_*` & `XmlWhitespace_*` measurements (captured on `6d44e55b`, 96 runs):

| Method | Length | `HostDefault` Mean | `Vector128` Mean | Scalar Control (`HostDefault`) | Speedup (`HostDefault` vs. Control) |
|---|---:|---:|---:|---:|---:|
| `XmlName_IsValidXmlChars_Simd` | 64 | 4.194 ns | 5.925 ns | 27.842 ns | 6.6x |
| `XmlName_IsValidXmlChars_Simd` | 4096 | 119.313 ns | 231.213 ns | 1,771.505 ns | 14.8x |
| `XmlName_IsValidName_Simd` | 64 | 3.118 ns | 4.217 ns | 56.647 ns | 18.2x |
| `XmlName_IsValidName_Simd` | 4096 | 86.746 ns | 156.670 ns | 3,577.979 ns | 41.2x |
| `XmlName_IsValidNmToken_Simd` | 64 | 2.526 ns | 3.547 ns | 56.679 ns | 22.4x |
| `XmlName_IsValidNmToken_Simd` | 4096 | 84.888 ns | 156.406 ns | 3,588.898 ns | 42.3x |
| `XmlWhitespace_IsAllXmlWhitespace_Bytes_Simd` | 64 | 1.394 ns | 2.046 ns | 31.251 ns | 22.4x |
| `XmlWhitespace_IsAllXmlWhitespace_Bytes_Simd` | 4096 | 61.643 ns | 116.254 ns | 1,408.260 ns | 22.8x |
| `XmlWhitespace_RemoveChars_Simd` | 64 | 13.368 ns | 13.828 ns | 37.766 ns | 2.8x |
| `XmlWhitespace_RemoveChars_Simd` | 4096 | 882.552 ns | 690.548 ns | 2,769.346 ns | 3.1x (`Vector128`: 4.2x) |
| `XmlWhitespace_Replace_Simd` | 64 | 16.099 ns | 16.512 ns | 32.097 ns | 2.0x |
| `XmlWhitespace_Replace_Simd` | 4096 | 375.958 ns | 493.407 ns | 1,725.885 ns | 4.6x |

## S3 Companion Benchmark Baselines (`2da116e3`)

Standalone Release `--run` baselines measured at base commit `2da116e32bff463bbe371f2832695c0dadb1779d` (not BenchmarkDotNet `DefaultJob` or controlled release regression gates; `peak_rss_mb` reports cumulative process-wide peak working set / `VmHWM` within each run). All three harnesses passed `--verify` on both runtimes with 0 build warnings.

- **Hardware / OS:** AMD Ryzen 9 5900X 12-Core Processor (24 logical cores, X64 AVX2), CachyOS (Linux `7.3.9.1`).
- **Runtimes:** `.NET 10.0.16` (`net10.0`, `--fx-version 10.0.16 --roll-forward Disable`) and `.NET 11.0.1` (`net11.0`, `-p:EnableNet11Benchmarks=true`, `runtime-async=on`, `--fx-version 11.0.1 --roll-forward Disable`), built via pinned SDK `11.0.101` (`-c Release`).
- **Environment flags:** `DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1`.

### `System.Text.Xml.XPath2.Benchmarks` (`--run`)

Fixture sizes: `4KiB` (`4,088 B`, 35 lines), `256KiB` (`262,099 B`, 2,237 lines), `5MiB` (`5,242,867 B`, 44,002 lines). Each row reports the median of 3 trials.

#### `.NET 10.0.16`

| Doc | Case | `ops/s` | `p50_ms` | `p95_ms` | `alloc_B_per_op` | `gen0` | `gen1` | `gen2` | `peak_rss_mb` |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `4KiB` | `xpath1_sum` | 80,920.55 | 0.0122 | 0.0126 | 3,876 | 0 | 0 | 0 | 219.2 |
| `4KiB` | `xpath2_decimal_sum` | 59,957.79 | 0.0165 | 0.0170 | 5,197 | 0 | 0 | 0 | 221.7 |
| `4KiB` | `xpath2_regex_filter` | 18,983.69 | 0.0526 | 0.0549 | 5,733 | 0 | 0 | 0 | 219.7 |
| `4KiB` | `schematron_xpath1` | 33,036.45 | 0.0300 | 0.0316 | 43,585 | 0 | 0 | 0 | 219.7 |
| `4KiB` | `schematron_xpath2_per_line` | 34,367.10 | 0.0288 | 0.0297 | 38,297 | 0 | 0 | 0 | 219.7 |
| `4KiB` | `schematron_xpath2` | 16,590.46 | 0.0599 | 0.0633 | 41,409 | 0 | 0 | 0 | 219.7 |
| `256KiB` | `xpath1_sum` | 1,260.72 | 0.7927 | 0.8002 | 238,795 | 0 | 0 | 0 | 219.7 |
| `256KiB` | `xpath2_decimal_sum` | 1,000.55 | 0.9903 | 1.0508 | 453,555 | 0 | 0 | 0 | 219.7 |
| `256KiB` | `xpath2_regex_filter` | 351.31 | 2.8217 | 2.9771 | 541,907 | 1 | 0 | 0 | 219.7 |
| `256KiB` | `schematron_xpath1` | 619.97 | 1.4445 | 1.8686 | 2,586,254 | 0 | 0 | 0 | 219.7 |
| `256KiB` | `schematron_xpath2_per_line` | 508.13 | 1.7990 | 2.2035 | 2,371,622 | 0 | 0 | 0 | 219.7 |
| `256KiB` | `schematron_xpath2` | 306.90 | 3.0602 | 3.5389 | 2,515,662 | 0 | 0 | 0 | 219.7 |
| `5MiB` | `xpath1_sum` | 74.10 | 13.4921 | 13.5600 | 4,210,102 | 0 | 0 | 0 | 219.7 |
| `5MiB` | `xpath2_decimal_sum` | 49.86 | 19.8539 | 20.9078 | 8,434,302 | 0 | 0 | 0 | 219.7 |
| `5MiB` | `xpath2_regex_filter` | 25.44 | 39.0765 | 40.1945 | 5,262,918 | 0 | 0 | 0 | 219.7 |
| `5MiB` | `schematron_xpath1` | 31.44 | 31.4024 | 33.5438 | 50,599,560 | 2 | 0 | 0 | 263.1 |
| `5MiB` | `schematron_xpath2_per_line` | 25.65 | 36.1964 | 43.9955 | 46,375,488 | 1 | 0 | 0 | 334.9 |
| `5MiB` | `schematron_xpath2` | 15.26 | 61.9919 | 72.5788 | 49,192,488 | 1 | 0 | 0 | 336.6 |

#### `.NET 11.0.1`

| Doc | Case | `ops/s` | `p50_ms` | `p95_ms` | `alloc_B_per_op` | `gen0` | `gen1` | `gen2` | `peak_rss_mb` |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `4KiB` | `xpath1_sum` | 80,714.16 | 0.0122 | 0.0126 | 3,876 | 0 | 0 | 0 | 219.0 |
| `4KiB` | `xpath2_decimal_sum` | 52,990.80 | 0.0187 | 0.0191 | 5,197 | 0 | 0 | 0 | 221.4 |
| `4KiB` | `xpath2_regex_filter` | 16,674.73 | 0.0601 | 0.0628 | 5,733 | 0 | 0 | 0 | 219.7 |
| `4KiB` | `schematron_xpath1` | 31,054.36 | 0.0319 | 0.0334 | 43,585 | 0 | 0 | 0 | 219.7 |
| `4KiB` | `schematron_xpath2_per_line` | 21,607.79 | 0.0459 | 0.0496 | 38,297 | 0 | 0 | 0 | 219.7 |
| `4KiB` | `schematron_xpath2` | 13,013.78 | 0.0763 | 0.0807 | 41,409 | 0 | 0 | 0 | 219.7 |
| `256KiB` | `xpath1_sum` | 1,269.74 | 0.7848 | 0.7983 | 238,795 | 0 | 0 | 0 | 219.7 |
| `256KiB` | `xpath2_decimal_sum` | 1,079.74 | 0.9171 | 1.0016 | 453,555 | 0 | 0 | 0 | 219.7 |
| `256KiB` | `xpath2_regex_filter` | 365.21 | 2.6928 | 2.9083 | 541,907 | 1 | 0 | 0 | 219.7 |
| `256KiB` | `schematron_xpath1` | 612.93 | 1.4400 | 1.8846 | 2,586,254 | 0 | 0 | 0 | 219.7 |
| `256KiB` | `schematron_xpath2_per_line` | 513.31 | 1.7522 | 2.1759 | 2,371,622 | 0 | 0 | 0 | 219.7 |
| `256KiB` | `schematron_xpath2` | 310.68 | 3.0314 | 3.4966 | 2,515,662 | 0 | 0 | 0 | 219.7 |
| `5MiB` | `xpath1_sum` | 75.52 | 13.2277 | 13.4149 | 4,210,102 | 0 | 0 | 0 | 219.7 |
| `5MiB` | `xpath2_decimal_sum` | 46.40 | 21.1262 | 22.3344 | 8,434,302 | 0 | 0 | 0 | 219.7 |
| `5MiB` | `xpath2_regex_filter` | 27.22 | 36.7126 | 37.3071 | 5,262,918 | 0 | 0 | 0 | 219.7 |
| `5MiB` | `schematron_xpath1` | 32.14 | 31.8259 | 32.5749 | 50,599,560 | 2 | 0 | 0 | 263.1 |
| `5MiB` | `schematron_xpath2_per_line` | 26.28 | 35.1972 | 43.7104 | 46,375,488 | 1 | 0 | 0 | 336.3 |
| `5MiB` | `schematron_xpath2` | 15.46 | 61.2596 | 72.8015 | 49,192,488 | 1 | 0 | 0 | 336.9 |

### `System.Text.Xml.RelaxNg.Benchmarks` (`--run`, post-prime-pass, `precise: true`)

Measured with the added ~500 ms global prime pass across all 5 cases on the `4KiB` payload before `RNG_4KiB`, plus `GC.GetTotalAllocatedBytes(precise: true)`. After the prime pass, `RNG_4KiB` and `RNC_4KiB` show identical `p50_ms` (`0.121 ms` on `.NET 10.0.16`, `0.129 ms` on `.NET 11.0.1`) and virtually identical allocations (`194,650 B` on `.NET 10.0.16`; `194,655` vs `194,642 B` on `.NET 11.0.1`).

#### `.NET 10.0.16`

| Case | `payload_B` | `iters` | `MiB/s` | `ops/s` | `p50_ms` | `p95_ms` | `alloc_B_per_op` | `gen0` | `gen1` | `gen2` | `peak_rss_mb` |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `RNG_4KiB` | 4,167 | 1,000 | 31.53 | 7,934.40 | 0.121 | 0.162 | 194,650 | 11 | 0 | 0 | 79.2 |
| `RNC_4KiB` | 4,167 | 1,000 | 25.72 | 6,472.39 | 0.121 | 0.243 | 194,650 | 11 | 0 | 0 | 79.3 |
| `MixedInterleave_4KiB` | 4,121 | 1,000 | 15.04 | 3,825.85 | 0.238 | 0.381 | 180,426 | 10 | 0 | 0 | 79.4 |
| `NVDL_4KiB` | 4,167 | 942 | 9.60 | 2,415.93 | 0.388 | 0.559 | 245,944 | 13 | 0 | 0 | 80.8 |
| `XSD_Baseline_4KiB` | 4,167 | 1,000 | 17.45 | 4,392.13 | 0.172 | 0.323 | 37,538 | 2 | 0 | 0 | 80.9 |
| `RNG_256KiB` | 262,214 | 21 | 15.14 | 60.55 | 13.743 | 26.309 | 11,267,224 | 14 | 0 | 0 | 83.4 |
| `RNC_256KiB` | 262,214 | 25 | 11.44 | 45.74 | 16.919 | 40.143 | 11,267,128 | 16 | 0 | 0 | 83.3 |
| `MixedInterleave_256KiB` | 262,170 | 36 | 29.75 | 118.98 | 7.543 | 15.808 | 10,252,896 | 22 | 0 | 0 | 83.3 |
| `NVDL_256KiB` | 262,214 | 40 | 18.22 | 72.85 | 12.099 | 21.586 | 14,084,570 | 33 | 0 | 0 | 83.7 |
| `XSD_Baseline_256KiB` | 262,214 | 95 | 45.83 | 183.27 | 5.059 | 7.261 | 2,067,853 | 11 | 0 | 0 | 83.8 |
| `RNG_10MiB` | 10,485,842 | 5 | 34.09 | 3.41 | 293.368 | 298.956 | 432,941,515 | 129 | 0 | 0 | 181.2 |
| `RNC_10MiB` | 10,485,842 | 5 | 35.39 | 3.54 | 282.217 | 289.384 | 432,941,515 | 129 | 0 | 0 | 181.2 |
| `MixedInterleave_10MiB` | 10,485,796 | 5 | 36.53 | 3.65 | 267.205 | 295.176 | 397,031,995 | 118 | 0 | 0 | 181.2 |
| `NVDL_10MiB` | 10,485,842 | 5 | 22.86 | 2.29 | 438.433 | 439.175 | 541,537,411 | 161 | 0 | 0 | 218.1 |
| `XSD_Baseline_10MiB` | 10,485,842 | 5 | 52.43 | 5.24 | 190.265 | 192.321 | 78,381,803 | 23 | 0 | 0 | 218.1 |

#### `.NET 11.0.1`

| Case | `payload_B` | `iters` | `MiB/s` | `ops/s` | `p50_ms` | `p95_ms` | `alloc_B_per_op` | `gen0` | `gen1` | `gen2` | `peak_rss_mb` |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `RNG_4KiB` | 4,167 | 902 | 24.82 | 6,245.82 | 0.129 | 0.320 | 194,655 | 10 | 0 | 0 | 81.5 |
| `RNC_4KiB` | 4,167 | 1,000 | 29.75 | 7,487.25 | 0.129 | 0.160 | 194,642 | 11 | 0 | 0 | 81.7 |
| `MixedInterleave_4KiB` | 4,121 | 1,000 | 29.55 | 7,519.32 | 0.128 | 0.160 | 180,418 | 10 | 0 | 0 | 81.7 |
| `NVDL_4KiB` | 4,167 | 1,000 | 14.14 | 3,557.92 | 0.222 | 0.433 | 245,938 | 14 | 0 | 0 | 83.0 |
| `XSD_Baseline_4KiB` | 4,167 | 1,000 | 23.55 | 5,926.08 | 0.172 | 0.218 | 36,026 | 2 | 0 | 0 | 83.1 |
| `RNG_256KiB` | 262,214 | 39 | 30.95 | 123.77 | 7.782 | 10.260 | 11,267,171 | 26 | 0 | 0 | 85.6 |
| `RNC_256KiB` | 262,214 | 66 | 31.74 | 126.94 | 7.596 | 11.008 | 11,267,150 | 44 | 0 | 0 | 85.5 |
| `MixedInterleave_256KiB` | 262,170 | 69 | 31.36 | 125.43 | 7.692 | 8.948 | 10,252,861 | 42 | 1 | 0 | 85.6 |
| `NVDL_256KiB` | 262,214 | 40 | 19.90 | 79.58 | 12.351 | 13.666 | 14,084,562 | 33 | 0 | 0 | 86.0 |
| `XSD_Baseline_256KiB` | 262,214 | 92 | 35.03 | 140.08 | 5.434 | 13.492 | 1,980,541 | 10 | 0 | 0 | 86.0 |
| `RNG_10MiB` | 10,485,842 | 5 | 34.95 | 3.49 | 284.602 | 303.028 | 432,941,507 | 129 | 0 | 0 | 183.3 |
| `RNC_10MiB` | 10,485,842 | 5 | 35.29 | 3.53 | 279.803 | 296.253 | 432,941,507 | 129 | 0 | 0 | 183.3 |
| `MixedInterleave_10MiB` | 10,485,796 | 5 | 36.89 | 3.69 | 271.248 | 272.026 | 397,031,987 | 118 | 0 | 0 | 183.3 |
| `NVDL_10MiB` | 10,485,842 | 5 | 22.27 | 2.23 | 446.784 | 457.170 | 541,537,403 | 161 | 0 | 0 | 222.3 |
| `XSD_Baseline_10MiB` | 10,485,842 | 5 | 50.22 | 5.02 | 197.093 | 204.726 | 75,094,955 | 22 | 0 | 0 | 222.3 |

### `System.Text.Xml.DtdInfoset.Benchmarks` (`--run`)

Warmup: `>= 500 ms` and `>= 3` iterations per case (Tier-1 Dynamic PGO); GC reset before each measured case.

#### `.NET 10.0.16`

| Case | `PayloadBytes` | `ops/s` | `MiB/s` | `p50_ms` | `p95_ms` | `alloc_B_per_op` | `gen0` | `gen1` | `gen2` | `peak_rss_mb` |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `StxDtdInfosetReader` | 4,110 | 664.1 | 2.60 | 1.506 | 2.986 | 305,518 | 13 | 3 | 0 | 77.8 |
| `StxDtdInfosetParse` | 4,110 | 1,239.9 | 4.86 | 0.806 | 0.889 | 337,056 | 15 | 3 | 0 | 83.0 |
| `LegacySystemXml` | 4,110 | 2,686.2 | 10.53 | 0.372 | 0.380 | 145,811 | 6 | 1 | 0 | 88.6 |
| `CoreAllowDtdFalseControl` | 3,033 | 151,699.0 | 438.79 | 0.007 | 0.007 | 98 | 0 | 0 | 0 | 89.2 |
| `StxDtdInfosetReader` | 262,170 | 48.0 | 12.00 | 20.843 | 21.391 | 8,563,591 | 28 | 6 | 0 | 93.4 |
| `StxDtdInfosetParse` | 262,170 | 40.5 | 10.13 | 24.670 | 24.937 | 11,149,203 | 41 | 33 | 7 | 102.3 |
| `LegacySystemXml` | 262,170 | 368.9 | 92.23 | 2.711 | 2.780 | 1,736,935 | 5 | 1 | 0 | 102.3 |
| `CoreAllowDtdFalseControl` | 197,337 | 2,467.6 | 464.38 | 0.405 | 0.408 | 129 | 0 | 0 | 0 | 102.3 |
| `StxDtdInfosetReader` | 5,242,915 | 2.4 | 12.08 | 413.944 | 417.848 | 167,947,771 | 70 | 1 | 0 | 141.8 |
| `StxDtdInfosetParse` | 5,242,915 | 1.9 | 9.62 | 519.687 | 524.306 | 219,619,285 | 102 | 37 | 16 | 181.0 |
| `LegacySystemXml` | 5,242,915 | 17.7 | 88.53 | 56.480 | 57.007 | 32,207,584 | 13 | 1 | 0 | 181.0 |
| `CoreAllowDtdFalseControl` | 3,947,545 | 122.5 | 461.29 | 8.161 | 8.216 | 347 | 0 | 0 | 0 | 181.0 |

#### `.NET 11.0.1`

| Case | `PayloadBytes` | `ops/s` | `MiB/s` | `p50_ms` | `p95_ms` | `alloc_B_per_op` | `gen0` | `gen1` | `gen2` | `peak_rss_mb` |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `StxDtdInfosetReader` | 4,110 | 936.2 | 3.67 | 1.068 | 2.600 | 305,486 | 13 | 3 | 0 | 71.6 |
| `StxDtdInfosetParse` | 4,110 | 1,798.1 | 7.05 | 0.556 | 0.652 | 337,024 | 15 | 3 | 0 | 82.2 |
| `LegacySystemXml` | 4,110 | 2,335.7 | 9.16 | 0.428 | 0.446 | 145,842 | 6 | 1 | 0 | 88.9 |
| `CoreAllowDtdFalseControl` | 3,033 | 155,038.8 | 448.45 | 0.006 | 0.007 | 98 | 0 | 0 | 0 | 89.5 |
| `StxDtdInfosetReader` | 262,170 | 70.8 | 17.69 | 14.132 | 14.574 | 8,563,559 | 28 | 6 | 0 | 89.5 |
| `StxDtdInfosetParse` | 262,170 | 55.1 | 13.79 | 18.134 | 18.320 | 11,149,086 | 41 | 33 | 7 | 99.3 |
| `LegacySystemXml` | 262,170 | 337.3 | 84.34 | 2.965 | 3.022 | 1,736,935 | 5 | 1 | 0 | 99.3 |
| `CoreAllowDtdFalseControl` | 197,337 | 2,479.7 | 466.66 | 0.403 | 0.463 | 129 | 0 | 0 | 0 | 99.3 |
| `StxDtdInfosetReader` | 5,242,915 | 3.6 | 17.96 | 278.360 | 283.791 | 167,947,739 | 70 | 1 | 0 | 136.8 |
| `StxDtdInfosetParse` | 5,242,915 | 2.6 | 13.11 | 381.372 | 388.559 | 219,619,459 | 102 | 37 | 16 | 175.6 |
| `LegacySystemXml` | 5,242,915 | 16.8 | 84.07 | 59.477 | 60.353 | 32,207,595 | 13 | 1 | 0 | 175.6 |
| `CoreAllowDtdFalseControl` | 3,947,545 | 124.0 | 466.90 | 8.063 | 8.135 | 347 | 0 | 0 | 0 | 175.6 |

## S4 Industry Vertical Companion Benchmarks (.NET 10.0.16 & .NET 11.0.1)

Standalone Release `--run` baselines freshly measured at commit `63d3233174` (`63d3233174568585df6dff1618bcd62905476da8`) across all 8 S4 benchmark suites (not BenchmarkDotNet `DefaultJob` or controlled release regression gates). All 16 Release builds succeeded with `0` warnings and `0` errors, and all 16 `--verify` checks passed on both runtimes. All 8 harnesses measure managed allocation with `GC.GetTotalAllocatedBytes(precise: true)` and report `peak_rss_mb` as cumulative process-wide `Process.PeakWorkingSet64` within each run.

- **Hardware / OS:** AMD Ryzen 9 5900X 12-Core Processor (24 logical cores, X64 AVX2), `Linux 7.3.9-1-cachyos` (`OS=Unix 7.3.9.1`).
- **Runtimes:** `.NET 10.0.16` (`net10.0`, `--fx-version 10.0.16 --roll-forward Disable`) and `.NET 11.0.1` (`net11.0`, `-p:EnableNet11Benchmarks=true`, `runtime-async=on`, `--fx-version 11.0.1 --roll-forward Disable`), built via pinned SDK `11.0.101` (`-c Release`).
- **Environment flags:** `DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1`.
- **Methodology note:** Bounded synthetic in-process fixtures only; no official industry certification, release regression threshold, or general AOT safety is implied. Sequential runs on one host reflect single-process ordering and cumulative Peak RSS.

### `System.Text.Xml.Xbrl.Benchmarks` — S4.1 Financial Services (`--run`)

#### .NET 10.0.16 (`RUNTIME 10.0.16 OS=Unix 7.3.9.1`)

| `scenario` | `fixture` | `items_per_s` | `mib_per_s` | `alloc_B_per_item` | `p50_ms` | `p95_ms` | `gen0` | `gen1` | `gen2` | `peak_rss_mb` |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| xbrl_parse_stx | 100f | 953234.3 | 81.10 | 1091 | 0.1033 | 0.1111 | 0 | 0 | 0 | 249.1 |
| xbrl_parse_bcl_xmlreader | 100f | 1438186.7 | 122.36 | 169 | 0.0687 | 0.0740 | 0 | 0 | 0 | 249.1 |
| xbrl_parse_bcl_xmldoc | 100f | 621110.3 | 52.84 | 913 | 0.1590 | 0.1687 | 0 | 0 | 0 | 249.1 |
| oim_xml_to_json | 100f | 1432623.7 | 121.88 | 939 | 0.0690 | 0.0736 | 0 | 0 | 0 | 249.1 |
| oim_json_to_model | 100f | 540985.0 | 104.31 | 1696 | 0.1827 | 0.1897 | 1 | 0 | 0 | 249.1 |
| xbrl_parse_stx | 5000f | 848187.0 | 70.26 | 1044 | 4.9772 | 9.4993 | 4 | 2 | 0 | 249.1 |
| xbrl_parse_bcl_xmlreader | 5000f | 1539099.3 | 127.50 | 6 | 3.2150 | 3.6323 | 0 | 0 | 0 | 249.1 |
| xbrl_parse_bcl_xmldoc | 5000f | 619879.3 | 51.35 | 703 | 4.9413 | 21.2217 | 3 | 2 | 0 | 249.1 |
| oim_xml_to_json | 5000f | 1844111.1 | 152.77 | 1084 | 2.5409 | 3.2544 | 1 | 0 | 0 | 249.1 |
| oim_json_to_model | 5000f | 612534.9 | 117.32 | 1676 | 7.8754 | 9.2374 | 6 | 3 | 0 | 249.1 |
| xbrl_parse_stx | 50000f | 484882.2 | 40.59 | 1038 | 103.5740 | 122.8413 | 9 | 8 | 1 | 249.1 |
| xbrl_parse_bcl_xmlreader | 50000f | 6159405.4 | 515.66 | 1 | 8.0872 | 8.2678 | 0 | 0 | 0 | 249.1 |
| oim_xml_to_json | 50000f | 1826259.4 | 152.89 | 978 | 26.2774 | 30.0194 | 3 | 0 | 0 | 256.9 |
| oim_json_to_model | 50000f | 417529.8 | 80.35 | 1677 | 122.2504 | 125.9328 | 14 | 7 | 1 | 288.9 |
| ixbrl_extract_stx | 100f | 77156.1 | 9.78 | 7215 | 0.8509 | 2.8057 | 2 | 0 | 0 | 288.9 |
| ixbrl_scan_bcl_xmlreader | 100f | 2215248.3 | 280.70 | 192 | 0.0377 | 0.0666 | 0 | 0 | 0 | 288.9 |
| ixbrl_extract_stx | 5000f | 92984.1 | 11.48 | 7009 | 44.6022 | 77.4258 | 16 | 7 | 0 | 288.9 |
| ixbrl_scan_bcl_xmlreader | 5000f | 1808089.4 | 223.30 | 7 | 2.5862 | 4.1525 | 0 | 0 | 0 | 288.9 |
| taxpkg_zip_dts_load | pkg | 14774.9 | 18.30 | 26352 | 0.0388 | 0.1694 | 0 | 0 | 0 | 288.9 |
| fpml_parse_stx | 100t | 92396.4 | 70.72 | 5806 | 0.9126 | 1.5424 | 2 | 0 | 0 | 288.9 |
| fpml_scan_bcl_xmlreader | 100t | 374405.6 | 286.57 | 317 | 0.2642 | 0.2900 | 0 | 0 | 0 | 288.9 |
| fpml_parse_bcl_xmldoc | 100t | 55366.5 | 42.38 | 2967 | 0.5756 | 3.8532 | 1 | 0 | 0 | 288.9 |
| fpml_parse_stx | 1000t | 61039.5 | 46.64 | 5766 | 16.1275 | 25.3144 | 6 | 3 | 0 | 288.9 |
| fpml_scan_bcl_xmlreader | 1000t | 191838.6 | 146.57 | 32 | 3.7461 | 8.7546 | 0 | 0 | 0 | 288.9 |
| fpml_parse_bcl_xmldoc | 1000t | 98750.6 | 75.45 | 2630 | 5.7981 | 37.7605 | 3 | 2 | 0 | 288.9 |
| fpml_parse_stx | 10000t | 71103.1 | 54.50 | 5766 | 117.9563 | 182.9186 | 14 | 5 | 1 | 288.9 |
| fpml_scan_bcl_xmlreader | 10000t | 698235.0 | 535.19 | 4 | 14.2825 | 14.4012 | 0 | 0 | 0 | 288.9 |

#### .NET 11.0.1 (`RUNTIME 11.0.1 OS=Unix 7.3.9.1`)

| `scenario` | `fixture` | `items_per_s` | `mib_per_s` | `alloc_B_per_item` | `p50_ms` | `p95_ms` | `gen0` | `gen1` | `gen2` | `peak_rss_mb` |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| xbrl_parse_stx | 100f | 703997.3 | 59.89 | 1091 | 0.1408 | 0.1495 | 0 | 0 | 0 | 248.4 |
| xbrl_parse_bcl_xmlreader | 100f | 987215.6 | 83.99 | 170 | 0.1017 | 0.1102 | 0 | 0 | 0 | 248.4 |
| xbrl_parse_bcl_xmldoc | 100f | 486930.8 | 41.43 | 914 | 0.1980 | 0.2157 | 0 | 0 | 0 | 248.4 |
| oim_xml_to_json | 100f | 456329.3 | 38.82 | 931 | 0.1997 | 0.3061 | 0 | 0 | 0 | 248.4 |
| oim_json_to_model | 100f | 152574.9 | 29.42 | 1696 | 0.6351 | 1.1719 | 1 | 0 | 0 | 248.4 |
| xbrl_parse_stx | 5000f | 486327.4 | 40.29 | 1044 | 10.3788 | 22.0892 | 4 | 2 | 0 | 248.4 |
| xbrl_parse_bcl_xmlreader | 5000f | 5908861.7 | 489.49 | 6 | 0.8424 | 0.8791 | 0 | 0 | 0 | 248.4 |
| xbrl_parse_bcl_xmldoc | 5000f | 609182.6 | 50.46 | 703 | 5.4354 | 20.8672 | 3 | 2 | 0 | 248.4 |
| oim_xml_to_json | 5000f | 1957478.4 | 162.16 | 1076 | 2.3400 | 3.8152 | 1 | 0 | 0 | 248.4 |
| oim_json_to_model | 5000f | 381540.9 | 73.08 | 1676 | 13.1475 | 14.7882 | 6 | 3 | 0 | 248.4 |
| xbrl_parse_stx | 50000f | 347283.1 | 29.07 | 1038 | 147.3522 | 200.3168 | 9 | 8 | 1 | 248.4 |
| xbrl_parse_bcl_xmlreader | 50000f | 6183323.2 | 517.67 | 1 | 7.9383 | 8.5643 | 0 | 0 | 0 | 248.4 |
| oim_xml_to_json | 50000f | 1997464.6 | 167.23 | 970 | 24.9510 | 25.4600 | 2 | 0 | 0 | 258.0 |
| oim_json_to_model | 50000f | 458331.6 | 88.20 | 1677 | 106.7611 | 121.9740 | 14 | 7 | 1 | 287.6 |
| ixbrl_extract_stx | 100f | 217702.1 | 27.59 | 7216 | 0.4532 | 0.4700 | 2 | 0 | 0 | 287.6 |
| ixbrl_scan_bcl_xmlreader | 100f | 3457615.4 | 438.13 | 192 | 0.0282 | 0.0333 | 0 | 0 | 0 | 287.6 |
| ixbrl_extract_stx | 5000f | 250260.3 | 30.91 | 7009 | 19.8015 | 21.2510 | 16 | 7 | 0 | 287.6 |
| ixbrl_scan_bcl_xmlreader | 5000f | 3798237.6 | 469.08 | 7 | 1.2946 | 1.4364 | 0 | 0 | 0 | 287.6 |
| taxpkg_zip_dts_load | pkg | 22785.5 | 28.23 | 26608 | 0.0386 | 0.0525 | 0 | 0 | 0 | 287.6 |
| fpml_parse_stx | 100t | 202683.0 | 155.13 | 5806 | 0.4785 | 0.6879 | 2 | 0 | 0 | 287.6 |
| fpml_scan_bcl_xmlreader | 100t | 688456.3 | 526.94 | 317 | 0.1422 | 0.1648 | 0 | 0 | 0 | 287.6 |
| fpml_parse_bcl_xmldoc | 100t | 85392.9 | 65.36 | 2968 | 1.2475 | 1.3913 | 1 | 0 | 0 | 287.6 |
| fpml_parse_stx | 1000t | 244795.9 | 187.03 | 5766 | 3.8138 | 5.0003 | 6 | 3 | 0 | 287.6 |
| fpml_scan_bcl_xmlreader | 1000t | 702513.6 | 536.75 | 32 | 1.4156 | 1.4451 | 0 | 0 | 0 | 287.6 |
| fpml_parse_bcl_xmldoc | 1000t | 227584.6 | 173.88 | 2630 | 2.8050 | 11.1243 | 3 | 2 | 0 | 287.6 |
| fpml_parse_stx | 10000t | 159026.1 | 121.89 | 5766 | 58.6573 | 74.8692 | 14 | 5 | 1 | 287.6 |
| fpml_scan_bcl_xmlreader | 10000t | 696032.3 | 533.50 | 4 | 14.2550 | 14.8199 | 0 | 0 | 0 | 287.6 |

### `System.Text.Xml.GovLegalTax.Benchmarks` — S4.2 Gov/Legal/Tax (`--run`)

- Note: BCL baselines use XmlSchemaSet with xs:any processContents="skip" + XmlReader tag scanning only; STX performs full exact decimal & Schematron xpath2 validation.

#### .NET 10.0.16 (`RUNTIME 10.0.16 OS=Unix 7.3.9.1`)

| `suite` | `workload` | `scale` | `rate` | `rate_unit` | `p50_ms` | `p95_ms` | `alloc_B_per_unit` | `gen0` | `gen1` | `gen2` | `peak_rss_mb` | `peak_live_mb` |
| --- | --- | --- | ---: | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| einvoice | en16931_peppol_stx | 100 | 3413.3 | invoices/s | 0.2856 | 0.3205 | 60070 | 0 | 0 | 0 | 74.9 | 6.6 |
| einvoice | xrechnung_302_stx | 100 | 3205.0 | invoices/s | 0.3100 | 0.3330 | 62918 | 0 | 0 | 0 | 76.4 | 6.9 |
| einvoice | facturx_cii_stx | 100 | 9537.2 | invoices/s | 0.1005 | 0.1238 | 19110 | 0 | 0 | 0 | 76.4 | 2.7 |
| einvoice | ubl_bcl_xsd_reader | 100 | 34938.2 | invoices/s | 0.0280 | 0.0297 | 19054 | 0 | 0 | 0 | 76.4 | 2.7 |
| einvoice | en16931_peppol_stx | 1000 | 7604.9 | invoices/s | 0.1094 | 0.2302 | 59628 | 3 | 0 | 0 | 88.3 | 10.3 |
| einvoice | xrechnung_302_stx | 1000 | 9148.8 | invoices/s | 0.1069 | 0.1144 | 61883 | 3 | 0 | 0 | 89.4 | 12.1 |
| einvoice | facturx_cii_stx | 1000 | 25783.0 | invoices/s | 0.0376 | 0.0441 | 18435 | 1 | 0 | 0 | 89.6 | 2.5 |
| einvoice | ubl_bcl_xsd_reader | 1000 | 24773.2 | invoices/s | 0.0394 | 0.0434 | 19027 | 1 | 0 | 0 | 90.2 | 3.1 |
| einvoice | en16931_peppol_stx | 10000 | 10040.3 | invoices/s | 0.0968 | 0.1113 | 59032 | 35 | 1 | 0 | 90.9 | 5.8 |
| einvoice | xrechnung_302_stx | 10000 | 9124.2 | invoices/s | 0.1066 | 0.1221 | 61880 | 37 | 1 | 0 | 90.6 | 1.3 |
| einvoice | facturx_cii_stx | 10000 | 25845.8 | invoices/s | 0.0374 | 0.0444 | 18432 | 11 | 0 | 0 | 94.5 | 1.3 |
| einvoice | ubl_bcl_xsd_reader | 10000 | 74990.0 | invoices/s | 0.0131 | 0.0165 | 19104 | 11 | 0 | 0 | 94.8 | 7.9 |
| tax | saft20_stx | 10MiB | 134.1 | MiB/s | 74.58 | 74.58 | 579 | 0 | 0 | 0 | 96.6 | 0.9 |
| tax | crs30_stx | 10MiB | 166.3 | MiB/s | 60.13 | 60.13 | 503 | 0 | 0 | 0 | 95.4 | 0.9 |
| tax | fatca201_stx | 10MiB | 227.8 | MiB/s | 43.90 | 43.90 | 494 | 0 | 0 | 0 | 95.4 | 0.9 |
| tax | saft20_bcl_xsd_reader | 10MiB | 185.6 | MiB/s | 53.88 | 53.88 | 2376 | 0 | 0 | 0 | 95.4 | 0.9 |
| tax | saft20_stx | 100MiB | 220.6 | MiB/s | 453.38 | 453.38 | 58 | 0 | 0 | 0 | 95.4 | 0.9 |
| tax | crs30_stx | 100MiB | 230.6 | MiB/s | 433.70 | 433.70 | 50 | 0 | 0 | 0 | 95.4 | 0.9 |
| tax | fatca201_stx | 100MiB | 228.5 | MiB/s | 437.61 | 437.61 | 49 | 0 | 0 | 0 | 95.4 | 0.9 |
| tax | saft20_bcl_xsd_reader | 100MiB | 196.4 | MiB/s | 509.16 | 509.16 | 238 | 0 | 0 | 0 | 95.4 | 0.9 |
| tax | saft20_stx | 500MiB | 220.6 | MiB/s | 2266.91 | 2266.91 | 12 | 0 | 0 | 0 | 95.4 | 0.9 |
| tax | crs30_stx | 500MiB | 223.6 | MiB/s | 2236.54 | 2236.54 | 10 | 0 | 0 | 0 | 95.4 | 0.9 |
| tax | fatca201_stx | 500MiB | 217.1 | MiB/s | 2303.19 | 2303.19 | 10 | 0 | 0 | 0 | 95.4 | 0.9 |
| tax | saft20_bcl_xsd_reader | 500MiB | 187.7 | MiB/s | 2664.20 | 2664.20 | 48 | 0 | 0 | 0 | 95.4 | 0.8 |

#### .NET 11.0.1 (`RUNTIME 11.0.1 OS=Unix 7.3.9.1`)

| `suite` | `workload` | `scale` | `rate` | `rate_unit` | `p50_ms` | `p95_ms` | `alloc_B_per_unit` | `gen0` | `gen1` | `gen2` | `peak_rss_mb` | `peak_live_mb` |
| --- | --- | --- | ---: | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| einvoice | en16931_peppol_stx | 100 | 3138.5 | invoices/s | 0.2920 | 0.4556 | 58254 | 0 | 0 | 0 | 72.8 | 6.4 |
| einvoice | xrechnung_302_stx | 100 | 2837.0 | invoices/s | 0.3282 | 0.4526 | 61222 | 0 | 0 | 0 | 75.4 | 6.7 |
| einvoice | facturx_cii_stx | 100 | 10027.2 | invoices/s | 0.0976 | 0.1088 | 18814 | 0 | 0 | 0 | 75.4 | 2.6 |
| einvoice | ubl_bcl_xsd_reader | 100 | 28835.1 | invoices/s | 0.0300 | 0.0504 | 19126 | 0 | 0 | 0 | 75.4 | 2.6 |
| einvoice | en16931_peppol_stx | 1000 | 6323.3 | invoices/s | 0.1244 | 0.2867 | 57864 | 3 | 0 | 0 | 88.1 | 8.6 |
| einvoice | xrechnung_302_stx | 1000 | 8380.1 | invoices/s | 0.1102 | 0.1686 | 60187 | 3 | 0 | 0 | 89.4 | 10.4 |
| einvoice | facturx_cii_stx | 1000 | 25732.1 | invoices/s | 0.0379 | 0.0407 | 18139 | 1 | 0 | 0 | 89.6 | 2.2 |
| einvoice | ubl_bcl_xsd_reader | 1000 | 24631.5 | invoices/s | 0.0386 | 0.0532 | 19099 | 1 | 0 | 0 | 90.2 | 3.1 |
| einvoice | en16931_peppol_stx | 10000 | 9314.6 | invoices/s | 0.1005 | 0.1418 | 57216 | 34 | 1 | 0 | 91.0 | 4.4 |
| einvoice | xrechnung_302_stx | 10000 | 8755.3 | invoices/s | 0.1083 | 0.1439 | 60184 | 35 | 2 | 0 | 92.4 | 16.6 |
| einvoice | facturx_cii_stx | 10000 | 26362.0 | invoices/s | 0.0371 | 0.0420 | 18136 | 10 | 0 | 0 | 92.5 | 14.5 |
| einvoice | ubl_bcl_xsd_reader | 10000 | 68607.2 | invoices/s | 0.0136 | 0.0223 | 19096 | 11 | 0 | 0 | 96.4 | 7.7 |
| tax | saft20_stx | 10MiB | 137.6 | MiB/s | 72.66 | 72.66 | 579 | 0 | 0 | 0 | 96.5 | 0.8 |
| tax | crs30_stx | 10MiB | 156.3 | MiB/s | 63.98 | 63.98 | 503 | 0 | 0 | 0 | 92.8 | 0.8 |
| tax | fatca201_stx | 10MiB | 228.6 | MiB/s | 43.75 | 43.75 | 494 | 0 | 0 | 0 | 92.7 | 0.8 |
| tax | saft20_bcl_xsd_reader | 10MiB | 184.3 | MiB/s | 54.25 | 54.25 | 2383 | 0 | 0 | 0 | 92.7 | 0.8 |
| tax | saft20_stx | 100MiB | 225.4 | MiB/s | 443.58 | 443.58 | 58 | 0 | 0 | 0 | 92.7 | 0.8 |
| tax | crs30_stx | 100MiB | 222.0 | MiB/s | 450.45 | 450.45 | 50 | 0 | 0 | 0 | 92.7 | 0.8 |
| tax | fatca201_stx | 100MiB | 221.9 | MiB/s | 450.74 | 450.74 | 49 | 0 | 0 | 0 | 92.7 | 0.8 |
| tax | saft20_bcl_xsd_reader | 100MiB | 193.9 | MiB/s | 515.71 | 515.71 | 238 | 0 | 0 | 0 | 92.7 | 0.8 |
| tax | saft20_stx | 500MiB | 226.6 | MiB/s | 2206.44 | 2206.44 | 12 | 0 | 0 | 0 | 92.7 | 0.8 |
| tax | crs30_stx | 500MiB | 226.6 | MiB/s | 2206.21 | 2206.21 | 10 | 0 | 0 | 0 | 92.7 | 0.8 |
| tax | fatca201_stx | 500MiB | 227.6 | MiB/s | 2196.46 | 2196.46 | 10 | 0 | 0 | 0 | 92.7 | 0.8 |
| tax | saft20_bcl_xsd_reader | 500MiB | 202.9 | MiB/s | 2464.24 | 2464.24 | 48 | 0 | 0 | 0 | 92.7 | 0.8 |

### `System.Text.Xml.EnterpriseB2B.Benchmarks` — S4.3 Enterprise/B2B (`--run`)

- Note: peak_rss_mb reports cumulative process-wide Process.PeakWorkingSet64.

#### .NET 10.0.16 (`RUNTIME 10.0.16 OS=Unix 7.3.9.1`)

| `group` | `bench` | `ops_per_s` | `ns_per_op` | `mib_per_s` | `p50_ms` | `p95_ms` | `alloc_B_per_op` | `gen0` | `gen1` | `gen2` | `peak_rss_mb` |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| gc_load_100 | stx_genericode_read | 7400.71 | 135122 | 58.76 | 0.1264 | 0.1989 | 60756 | 1 | 0 | 0 | 200.2 |
| gc_load_100 | sysxml_xmlreader | 16670.49 | 59986 | 132.37 | 0.0571 | 0.0722 | 28613 | 0 | 0 | 0 | 200.3 |
| gc_load_10k | stx_genericode_read | 94.41 | 10591993 | 72.06 | 11.3163 | 23.2635 | 5492462 | 2 | 1 | 0 | 219.1 |
| gc_load_10k | sysxml_xmlreader | 147.30 | 6788653 | 112.43 | 6.6620 | 7.6416 | 1182510 | 0 | 0 | 0 | 218.0 |
| gc_load_100k | stx_genericode_read | 12.88 | 77634733 | 98.28 | 78.7704 | 91.8108 | 54122752 | 4 | 3 | 1 | 285.9 |
| gc_load_100k | sysxml_xmlreader | 42.26 | 23662633 | 322.44 | 23.6844 | 23.9877 | 10873315 | 0 | 0 | 0 | 288.4 |
| gc_lookup_100 | stx_utf8_span_lookup | 65408640 | 15.29 | 0.00 | 0.0000 | 0.0000 | 0 | 0 | 0 | 0 | 288.4 |
| gc_lookup_100 | stx_char_span_lookup | 43552110 | 22.96 | 0.00 | 0.0000 | 0.0000 | 0 | 0 | 0 | 0 | 288.4 |
| gc_lookup_100 | sysxml_dict_string | 79843507 | 12.52 | 0.00 | 0.0000 | 0.0000 | 0 | 0 | 0 | 0 | 288.4 |
| gc_lookup_10k | stx_utf8_span_lookup | 67803505 | 14.75 | 0.00 | 0.0000 | 0.0000 | 0 | 0 | 0 | 0 | 288.4 |
| gc_lookup_10k | stx_char_span_lookup | 44184248 | 22.63 | 0.00 | 0.0000 | 0.0000 | 0 | 0 | 0 | 0 | 288.4 |
| gc_lookup_10k | sysxml_dict_string | 85124495 | 11.75 | 0.00 | 0.0000 | 0.0000 | 0 | 0 | 0 | 0 | 288.4 |
| gc_lookup_100k | stx_utf8_span_lookup | 66381227 | 15.06 | 0.00 | 0.0000 | 0.0000 | 0 | 0 | 0 | 0 | 288.4 |
| gc_lookup_100k | stx_char_span_lookup | 43405604 | 23.04 | 0.00 | 0.0000 | 0.0000 | 0 | 0 | 0 | 0 | 288.4 |
| gc_lookup_100k | sysxml_dict_string | 85342437 | 11.72 | 0.00 | 0.0000 | 0.0000 | 0 | 0 | 0 | 0 | 288.4 |
| ubl24_cva_batch | stx_cva_xpath10 | 32640.80 | 30636 | 81.65 | 0.0292 | 0.0366 | 12701 | 0 | 0 | 0 | 288.4 |
| ubl24_cva_batch | stx_cva_xpath20 | 23216.40 | 43073 | 58.08 | 0.0421 | 0.0460 | 4229 | 0 | 0 | 0 | 288.4 |
| ubl24_cva_batch | sysxml_xpath_nav | 140969.16 | 7094 | 352.63 | 0.0070 | 0.0072 | 6853 | 0 | 0 | 0 | 288.4 |
| wsdl_dto_roundtrip | stx_sourcegen_ser_deser | 460918.70 | 2170 | 67.25 | 0.0020 | 0.0025 | 536 | 0 | 0 | 0 | 288.4 |
| wsdl_dto_roundtrip | sysxml_serializer_ser_deser | 104520.95 | 9567 | 25.12 | 0.0092 | 0.0098 | 15536 | 4 | 0 | 0 | 288.4 |
| wsrm_msg_throughput | stx_codec_and_manager | 164397.43 | 6083 | 41.23 | 0.0058 | 0.0076 | 2896 | 1 | 0 | 0 | 288.4 |
| wsrm_msg_throughput | sysxml_codec_roundtrip | 213701.70 | 4679 | 53.60 | 0.0044 | 0.0051 | 12919 | 7 | 0 | 0 | 288.4 |

#### .NET 11.0.1 (`RUNTIME 11.0.1 OS=Unix 7.3.9.1`)

| `group` | `bench` | `ops_per_s` | `ns_per_op` | `mib_per_s` | `p50_ms` | `p95_ms` | `alloc_B_per_op` | `gen0` | `gen1` | `gen2` | `peak_rss_mb` |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| gc_load_100 | stx_genericode_read | 8343.76 | 119850 | 66.25 | 0.1185 | 0.1243 | 60757 | 1 | 0 | 0 | 200.4 |
| gc_load_100 | sysxml_xmlreader | 17568.29 | 56921 | 139.50 | 0.0564 | 0.0604 | 28616 | 0 | 0 | 0 | 200.7 |
| gc_load_10k | stx_genericode_read | 69.92 | 14301427 | 53.37 | 8.8430 | 31.9864 | 5492462 | 2 | 1 | 0 | 219.5 |
| gc_load_10k | sysxml_xmlreader | 267.25 | 3741773 | 203.98 | 2.2019 | 10.1158 | 1182587 | 0 | 0 | 0 | 218.5 |
| gc_load_100k | stx_genericode_read | 12.63 | 79178133 | 96.36 | 79.9103 | 94.7990 | 54122752 | 4 | 3 | 1 | 285.9 |
| gc_load_100k | sysxml_xmlreader | 43.53 | 22973733 | 332.11 | 23.0744 | 23.1699 | 10873368 | 0 | 0 | 0 | 287.1 |
| gc_lookup_100 | stx_utf8_span_lookup | 56565885 | 17.68 | 0.00 | 0.0000 | 0.0000 | 0 | 0 | 0 | 0 | 287.1 |
| gc_lookup_100 | stx_char_span_lookup | 44342948 | 22.55 | 0.00 | 0.0000 | 0.0000 | 0 | 0 | 0 | 0 | 287.1 |
| gc_lookup_100 | sysxml_dict_string | 28525380 | 35.06 | 0.00 | 0.0000 | 0.0000 | 0 | 0 | 0 | 0 | 287.1 |
| gc_lookup_10k | stx_utf8_span_lookup | 56829483 | 17.60 | 0.00 | 0.0000 | 0.0000 | 0 | 0 | 0 | 0 | 287.1 |
| gc_lookup_10k | stx_char_span_lookup | 42331626 | 23.62 | 0.00 | 0.0000 | 0.0000 | 0 | 0 | 0 | 0 | 287.1 |
| gc_lookup_10k | sysxml_dict_string | 31523367 | 31.72 | 0.00 | 0.0000 | 0.0000 | 0 | 0 | 0 | 0 | 287.1 |
| gc_lookup_100k | stx_utf8_span_lookup | 56931398 | 17.57 | 0.00 | 0.0000 | 0.0000 | 0 | 0 | 0 | 0 | 287.1 |
| gc_lookup_100k | stx_char_span_lookup | 43260080 | 23.12 | 0.00 | 0.0000 | 0.0000 | 0 | 0 | 0 | 0 | 287.1 |
| gc_lookup_100k | sysxml_dict_string | 31809651 | 31.44 | 0.00 | 0.0000 | 0.0000 | 0 | 0 | 0 | 0 | 287.1 |
| ubl24_cva_batch | stx_cva_xpath10 | 31914.21 | 31334 | 79.83 | 0.0304 | 0.0366 | 12701 | 0 | 0 | 0 | 287.1 |
| ubl24_cva_batch | stx_cva_xpath20 | 22647.75 | 44154 | 56.65 | 0.0438 | 0.0454 | 4229 | 0 | 0 | 0 | 287.1 |
| ubl24_cva_batch | sysxml_xpath_nav | 135121.44 | 7401 | 338.00 | 0.0072 | 0.0075 | 6853 | 0 | 0 | 0 | 287.1 |
| wsdl_dto_roundtrip | stx_sourcegen_ser_deser | 472241.64 | 2118 | 68.91 | 0.0020 | 0.0024 | 536 | 0 | 0 | 0 | 287.1 |
| wsdl_dto_roundtrip | sysxml_serializer_ser_deser | 93865.51 | 10654 | 22.56 | 0.0093 | 0.0161 | 15529 | 4 | 0 | 0 | 287.1 |
| wsrm_msg_throughput | stx_codec_and_manager | 158107.27 | 6325 | 39.66 | 0.0057 | 0.0094 | 2896 | 1 | 0 | 0 | 287.1 |
| wsrm_msg_throughput | sysxml_codec_roundtrip | 182542.71 | 5478 | 45.78 | 0.0051 | 0.0077 | 12926 | 7 | 0 | 0 | 287.1 |

### `System.Text.Xml.Publishing.Benchmarks` — S4.4 Publishing/E-Books (`--run`)

- Note: peak_rss_mb reports cumulative process-wide Process.PeakWorkingSet64; ONIX uses zero-backing-array SyntheticOnixStream.

#### .NET 10.0.16 (`RUNTIME 10.0.16 OS=Unix 7.3.9.1`)

| `scenario` | `impl` | `records_per_s` | `B_per_record` | `ms_per_op` | `B_per_op` | `mib_per_s` | `p50_ms` | `p95_ms` | `gen0` | `gen1` | `gen2` | `peak_rss_mb` |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| onix_1k | stx_streaming | 68595 | 1562 | 14.578 | 1562059 | 57.91 | 14.542 | 15.254 | 0 | 0 | 0 | 89.6 |
| onix_1k | bcl_xmlreader | 803232 | 18 | 1.245 | 18133 | 678.08 | 1.242 | 1.262 | 0 | 0 | 0 | 88.1 |
| onix_100k | stx_streaming | 68184 | 1560 | 1466.628 | 156006984 | 57.55 | 1458.864 | 1490.636 | 27 | 0 | 0 | 89.2 |
| onix_100k | bcl_xmlreader | 784073 | 0 | 127.539 | 18715 | 661.76 | 126.272 | 130.965 | 0 | 0 | 0 | 89.5 |
| epub_small | stx_epub | 22873 | 53018 | 0.131 | 159054 | 16.35 | 0.122 | 0.160 | 0 | 0 | 0 | 89.5 |
| epub_small | bcl_zip_xml | 89915 | 30938 | 0.033 | 92814 | 64.28 | 0.032 | 0.038 | 0 | 0 | 0 | 89.5 |
| epub_medium | stx_epub | 29922 | 48500 | 1.671 | 2424986 | 19.57 | 1.647 | 1.850 | 0 | 0 | 0 | 89.5 |
| epub_medium | bcl_zip_xml | 162951 | 19266 | 0.307 | 963306 | 106.59 | 0.304 | 0.328 | 0 | 0 | 0 | 89.5 |
| epub_asset_heavy | stx_epub | 22779 | 52077 | 0.878 | 1041538 | 1442.23 | 0.915 | 0.995 | 0 | 0 | 0 | 89.5 |
| epub_asset_heavy | bcl_zip_xml | 143781 | 21133 | 0.139 | 422666 | 9103.35 | 0.136 | 0.158 | 0 | 0 | 0 | 89.5 |
| dita_100 | stx_dita_resolver | 164870 | 2418 | 0.607 | 241805 | 0.00 | 0.588 | 0.703 | 0 | 0 | 0 | 89.5 |
| dita_2000 | stx_dita_resolver | 161558 | 2422 | 12.379 | 4844096 | 0.00 | 11.852 | 13.326 | 0 | 0 | 0 | 88.1 |

#### .NET 11.0.1 (`RUNTIME 11.0.1 OS=Unix 7.3.9.1`)

| `scenario` | `impl` | `records_per_s` | `B_per_record` | `ms_per_op` | `B_per_op` | `mib_per_s` | `p50_ms` | `p95_ms` | `gen0` | `gen1` | `gen2` | `peak_rss_mb` |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| onix_1k | stx_streaming | 92536 | 1562 | 10.807 | 1562093 | 78.12 | 10.577 | 11.578 | 0 | 0 | 0 | 88.9 |
| onix_1k | bcl_xmlreader | 773856 | 18 | 1.292 | 18102 | 653.28 | 1.288 | 1.304 | 0 | 0 | 0 | 88.0 |
| onix_100k | stx_streaming | 94061 | 1560 | 1063.145 | 156007096 | 79.39 | 1063.308 | 1068.735 | 27 | 0 | 0 | 88.0 |
| onix_100k | bcl_xmlreader | 768043 | 0 | 130.201 | 18880 | 648.23 | 130.375 | 132.569 | 0 | 0 | 0 | 89.0 |
| epub_small | stx_epub | 22463 | 53024 | 0.134 | 159071 | 16.06 | 0.130 | 0.142 | 0 | 0 | 0 | 89.0 |
| epub_small | bcl_zip_xml | 95027 | 29920 | 0.032 | 89759 | 67.94 | 0.030 | 0.037 | 0 | 0 | 0 | 89.0 |
| epub_medium | stx_epub | 27281 | 48501 | 1.833 | 2425053 | 17.85 | 1.834 | 1.852 | 0 | 0 | 0 | 89.0 |
| epub_medium | bcl_zip_xml | 155880 | 19572 | 0.321 | 978597 | 101.96 | 0.317 | 0.333 | 0 | 0 | 0 | 89.0 |
| epub_asset_heavy | stx_epub | 24033 | 52080 | 0.832 | 1041605 | 1521.64 | 0.829 | 0.846 | 0 | 0 | 0 | 89.0 |
| epub_asset_heavy | bcl_zip_xml | 133067 | 21438 | 0.150 | 428757 | 8424.99 | 0.145 | 0.168 | 0 | 0 | 0 | 89.0 |
| dita_100 | stx_dita_resolver | 149240 | 2418 | 0.670 | 241838 | 0.00 | 0.669 | 0.689 | 0 | 0 | 0 | 89.0 |
| dita_2000 | stx_dita_resolver | 151228 | 2422 | 13.225 | 4844208 | 0.00 | 13.229 | 13.257 | 0 | 0 | 0 | 88.0 |

### `System.Text.Xml.AerospaceManufacturing.Benchmarks` — S4.5 Aerospace/Defense/Mfg (`--run`)

- Note: peak_rss_mb reports cumulative process-wide Process.PeakWorkingSet64. Streaming generators allocate zero >500 MiB arrays.
- Note: STEP-XML 10MiB/100MiB build disk-spilled id/ref index (stx_spill_idx/stx_zip_spill); 512MiB streams without full index (buildIndex=false, stx_stream/stx_zip_stream).

#### .NET 10.0.16 (`RUNTIME 10.0.16 OS=Unix 7.3.9.1`)

| `workload` | `size_or_count` | `engine` | `throughput_mib_s` | `dms_per_s` | `p50_ms` | `p95_ms` | `alloc_B_per_op` | `B_per_dm` | `spill_bytes` | `gen0` | `gen1` | `gen2` | `peak_rss_mb` |
| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| ipc2581_revC | 10MiB | stx_stream | 62.23 | 0.00 | 160.70 | 162.51 | 33665640 | 0 | 0 | 2 | 0 | 0 | 75.7 |
| ipc2581_revC | 10MiB | bcl_xmlreader | 212.81 | 0.00 | 46.99 | 89.12 | 24498736 | 0 | 0 | 1 | 0 | 0 | 77.0 |
| ipc2581_revC | 100MiB | stx_stream | 182.92 | 0.00 | 546.68 | 551.74 | 305887328 | 0 | 0 | 18 | 0 | 0 | 77.0 |
| ipc2581_revC | 100MiB | bcl_xmlreader | 332.56 | 0.00 | 300.70 | 304.57 | 244821720 | 0 | 0 | 14 | 0 | 0 | 77.0 |
| ipc2581_revC | 512MiB | stx_stream | 185.01 | 0.00 | 2767.44 | 2775.71 | 1566132288 | 0 | 0 | 93 | 0 | 0 | 77.0 |
| ipc2581_revC | 512MiB | bcl_xmlreader | 331.76 | 0.00 | 1543.27 | 1543.94 | 1253410880 | 0 | 0 | 74 | 0 | 0 | 77.0 |
| step_ap242_stpx | 10MiB | stx_spill_idx | 41.16 | 0.00 | 242.97 | 292.08 | 96906488 | 0 | 7165242 | 5 | 1 | 0 | 85.7 |
| step_ap242_stpx | 10MiB | bcl_xmlreader | 292.26 | 0.00 | 34.22 | 34.61 | 25261344 | 0 | 0 | 1 | 0 | 0 | 83.9 |
| step_ap242_stpxz | 10MiB | stx_zip_spill | 49.06 | 0.00 | 203.85 | 207.47 | 71807784 | 0 | 7165242 | 4 | 1 | 0 | 86.1 |
| step_ap242_stpx | 100MiB | stx_spill_idx | 47.20 | 0.00 | 2118.59 | 2199.33 | 929971616 | 0 | 71652666 | 55 | 12 | 2 | 87.6 |
| step_ap242_stpx | 100MiB | bcl_xmlreader | 291.41 | 0.00 | 343.16 | 343.72 | 252459440 | 0 | 0 | 15 | 0 | 0 | 87.6 |
| step_ap242_stpxz | 100MiB | stx_zip_spill | 50.08 | 0.00 | 1996.92 | 2003.20 | 678380496 | 0 | 71652666 | 40 | 12 | 2 | 87.6 |
| step_ap242_stpx | 512MiB | stx_stream | 145.29 | 0.00 | 3524.03 | 3584.35 | 3006512168 | 0 | 0 | 179 | 0 | 0 | 87.6 |
| step_ap242_stpx | 512MiB | bcl_xmlreader | 281.39 | 0.00 | 1819.53 | 1836.23 | 1292521688 | 0 | 0 | 77 | 0 | 0 | 87.6 |
| step_ap242_stpxz | 512MiB | stx_zip_stream | 171.35 | 0.00 | 2987.99 | 3005.73 | 1718089296 | 0 | 0 | 102 | 0 | 0 | 87.6 |
| s1000d_csdb_brex | 100dms | stx_csdb | 0.00 | 23725.36 | 4.21 | 4.21 | 0 | 81751 | 0 | 0 | 0 | 0 | 87.6 |
| s1000d_csdb_brex | 2000dms | stx_csdb | 0.00 | 33356.57 | 59.96 | 59.96 | 0 | 81713 | 0 | 9 | 1 | 0 | 87.6 |

#### .NET 11.0.1 (`RUNTIME 11.0.1 OS=Unix 7.3.9.1`)

| `workload` | `size_or_count` | `engine` | `throughput_mib_s` | `dms_per_s` | `p50_ms` | `p95_ms` | `alloc_B_per_op` | `B_per_dm` | `spill_bytes` | `gen0` | `gen1` | `gen2` | `peak_rss_mb` |
| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| ipc2581_revC | 10MiB | stx_stream | 48.92 | 0.00 | 204.42 | 239.30 | 30590832 | 0 | 0 | 1 | 0 | 0 | 74.4 |
| ipc2581_revC | 10MiB | bcl_xmlreader | 301.25 | 0.00 | 33.19 | 120.24 | 27203736 | 0 | 0 | 1 | 0 | 0 | 75.6 |
| ipc2581_revC | 100MiB | stx_stream | 195.70 | 0.00 | 510.98 | 519.99 | 305887328 | 0 | 0 | 18 | 0 | 0 | 75.6 |
| ipc2581_revC | 100MiB | bcl_xmlreader | 344.79 | 0.00 | 290.03 | 298.05 | 244821800 | 0 | 0 | 14 | 0 | 0 | 75.6 |
| ipc2581_revC | 512MiB | stx_stream | 200.71 | 0.00 | 2550.96 | 2629.96 | 1566132288 | 0 | 0 | 93 | 0 | 0 | 75.6 |
| ipc2581_revC | 512MiB | bcl_xmlreader | 356.11 | 0.00 | 1437.75 | 1445.29 | 1253410960 | 0 | 0 | 74 | 0 | 0 | 75.6 |
| step_ap242_stpx | 10MiB | stx_spill_idx | 43.73 | 0.00 | 228.66 | 310.53 | 96905832 | 0 | 7165242 | 5 | 1 | 0 | 83.1 |
| step_ap242_stpx | 10MiB | bcl_xmlreader | 301.20 | 0.00 | 33.20 | 33.53 | 25261424 | 0 | 0 | 1 | 0 | 0 | 81.3 |
| step_ap242_stpxz | 10MiB | stx_zip_spill | 48.71 | 0.00 | 205.31 | 210.30 | 71807120 | 0 | 7165242 | 4 | 1 | 0 | 83.9 |
| step_ap242_stpx | 100MiB | stx_spill_idx | 46.73 | 0.00 | 2139.83 | 2177.55 | 929970960 | 0 | 71652666 | 55 | 12 | 2 | 84.5 |
| step_ap242_stpx | 100MiB | bcl_xmlreader | 289.11 | 0.00 | 345.89 | 350.04 | 252459520 | 0 | 0 | 15 | 0 | 0 | 84.5 |
| step_ap242_stpxz | 100MiB | stx_zip_spill | 49.03 | 0.00 | 2039.73 | 2045.98 | 678379832 | 0 | 71652666 | 40 | 12 | 2 | 84.8 |
| step_ap242_stpx | 512MiB | stx_stream | 153.22 | 0.00 | 3341.64 | 3351.45 | 3006512168 | 0 | 0 | 179 | 0 | 0 | 84.8 |
| step_ap242_stpx | 512MiB | bcl_xmlreader | 284.75 | 0.00 | 1798.06 | 1800.76 | 1292521768 | 0 | 0 | 77 | 0 | 0 | 84.8 |
| step_ap242_stpxz | 512MiB | stx_zip_stream | 178.46 | 0.00 | 2868.94 | 2878.97 | 1718089288 | 0 | 0 | 102 | 0 | 0 | 84.8 |
| s1000d_csdb_brex | 100dms | stx_csdb | 0.00 | 20736.56 | 4.82 | 4.82 | 0 | 82599 | 0 | 0 | 0 | 0 | 84.8 |
| s1000d_csdb_brex | 2000dms | stx_csdb | 0.00 | 35997.06 | 55.56 | 55.56 | 0 | 82561 | 0 | 9 | 1 | 0 | 84.8 |

### `System.Text.Xml.Geospatial.Benchmarks` — S4.6 Geospatial/Mapping (`--run`)

- Note: peak_rss_mb reports cumulative process-wide Process.PeakWorkingSet64; peak_rented_bytes reports GmlCoordinateStreamReader scratch.

#### .NET 10.0.16 (`RUNTIME 10.0.16 OS=Unix 7.3.9.1`)

| `scenario` | `bench` | `coords_per_s` | `mib_per_s` | `p50_ms` | `p95_ms` | `alloc_B_per_op` | `gen0` | `gen1` | `gen2` | `peak_rss_mb` | `peak_rented_bytes` |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| gml_10k | stx_gml_stream | 12535177 | 263.17 | 0.796 | 0.803 | 2278 | 0 | 0 | 0 | 73.8 | 65664 |
| gml_10k | bcl_xmlreader_split | 3712235 | 77.94 | 2.554 | 3.162 | 2554668 | 7 | 6 | 6 | 80.8 | 0 |
| gml_1M | stx_gml_stream | 12907401 | 270.81 | 76.647 | 78.263 | 3056 | 0 | 0 | 0 | 80.5 | 65664 |
| gml_1M | bcl_xmlreader_split | 4557835 | 95.63 | 225.178 | 227.555 | 252231723 | 33 | 32 | 10 | 260.4 | 0 |
| gml_10M | stx_gml_stream | 13168598 | 276.29 | 759.381 | 759.381 | 4848 | 0 | 0 | 0 | 260.4 | 65664 |
| gpx_2k | stx_gpx_read | 371235 | 21.19 | 5.363 | 5.660 | 1451154 | 2 | 1 | 0 | 260.4 | 0 |
| gpx_2k | bcl_xmlreader_gpx | 1686350 | 96.27 | 1.184 | 1.211 | 188522 | 0 | 0 | 0 | 260.4 | 0 |
| gpx_2k | stx_gpx_write | 736243 | 42.03 | 2.720 | 2.766 | 346242 | 0 | 0 | 0 | 260.4 | 0 |
| kmz_2k | stx_kmz_read | 4275484 | 17.97 | 0.463 | 0.492 | 411010 | 0 | 0 | 0 | 260.4 | 0 |
| kmz_2k | bcl_zip_xmlreader_kmz | 12997704 | 54.63 | 0.155 | 0.160 | 463642 | 0 | 0 | 0 | 260.4 | 0 |
| iso19115_3 | stx_validate_inspire_xpath2 | 11941 | 20.92 | 0.082 | 0.090 | 22915 | 0 | 0 | 0 | 260.4 | 0 |

#### .NET 11.0.1 (`RUNTIME 11.0.1 OS=Unix 7.3.9.1`)

| `scenario` | `bench` | `coords_per_s` | `mib_per_s` | `p50_ms` | `p95_ms` | `alloc_B_per_op` | `gen0` | `gen1` | `gen2` | `peak_rss_mb` | `peak_rented_bytes` |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| gml_10k | stx_gml_stream | 11983726 | 251.59 | 0.801 | 0.966 | 2294 | 0 | 0 | 0 | 72.7 | 65664 |
| gml_10k | bcl_xmlreader_split | 3594252 | 75.46 | 2.606 | 3.272 | 2554864 | 7 | 6 | 6 | 80.1 | 0 |
| gml_1M | stx_gml_stream | 13111155 | 275.08 | 76.157 | 76.518 | 3168 | 0 | 0 | 0 | 78.6 | 65664 |
| gml_1M | bcl_xmlreader_split | 4218987 | 88.52 | 242.115 | 242.666 | 252235757 | 33 | 32 | 10 | 260.8 | 0 |
| gml_10M | stx_gml_stream | 13243183 | 277.85 | 755.105 | 755.105 | 5184 | 0 | 0 | 0 | 260.8 | 65664 |
| gpx_2k | stx_gpx_read | 343976 | 19.64 | 5.670 | 6.293 | 1451165 | 2 | 1 | 0 | 260.8 | 0 |
| gpx_2k | bcl_xmlreader_gpx | 1688277 | 96.38 | 1.177 | 1.200 | 188535 | 0 | 0 | 0 | 260.8 | 0 |
| gpx_2k | stx_gpx_write | 764295 | 43.63 | 2.618 | 2.701 | 346253 | 0 | 0 | 0 | 260.8 | 0 |
| kmz_2k | stx_kmz_read | 3997548 | 16.80 | 0.494 | 0.518 | 411021 | 0 | 0 | 0 | 260.8 | 0 |
| kmz_2k | bcl_zip_xmlreader_kmz | 11464603 | 48.19 | 0.175 | 0.182 | 459701 | 0 | 0 | 0 | 260.8 | 0 |
| iso19115_3 | stx_validate_inspire_xpath2 | 12305 | 21.56 | 0.080 | 0.087 | 22052 | 0 | 0 | 0 | 260.8 | 0 |

### `System.Text.Xml.Media.Benchmarks` — S4.7 Media/Broadcast (`--run`)

- Note: peak_rss_mb reports cumulative process-wide Process.PeakWorkingSet64.

#### .NET 10.0.16 (`RUNTIME 10.0.16 OS=Unix 7.3.9.1`)

##### DASH LL-DASH MPD + Patch

| `case` | `impl` | `bytes` | `us_per_op` | `mib_per_s` | `p50_ms` | `p95_ms` | `alloc_B_per_op` | `gen0` | `gen1` | `gen2` | `peak_rss_mb` |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| small | stx_dash_reader | 907 | 18.49 | 46.78 | 0.0176 | 0.0216 | 4715 | 0 | 0 | 0 | 136.8 |
| small | bcl_xml_reader | 907 | 11.48 | 75.35 | 0.0112 | 0.0118 | 9051 | 0 | 0 | 0 | 136.8 |
| small | bcl_xdocument | 907 | 16.04 | 53.92 | 0.0152 | 0.0201 | 13883 | 0 | 0 | 0 | 136.8 |
| medium | stx_dash_reader | 4108 | 95.25 | 41.13 | 0.0930 | 0.0992 | 22869 | 0 | 0 | 0 | 136.8 |
| medium | bcl_xml_reader | 4108 | 52.79 | 74.21 | 0.0517 | 0.0560 | 18629 | 0 | 0 | 0 | 136.8 |
| medium | bcl_xdocument | 4108 | 79.38 | 49.35 | 0.0785 | 0.0834 | 52155 | 0 | 0 | 0 | 136.8 |
| large | stx_dash_reader | 60071 | 1358.84 | 42.16 | 1.3442 | 1.3797 | 324459 | 0 | 0 | 0 | 136.8 |
| large | bcl_xml_reader | 60071 | 622.47 | 92.03 | 0.6218 | 0.6277 | 19579 | 0 | 0 | 0 | 136.8 |
| large | bcl_xdocument | 60071 | 1113.95 | 51.43 | 1.1117 | 1.1225 | 533665 | 0 | 0 | 0 | 136.8 |
| medium_patch | stx_patch_model | 314 | 3.00 | 99.82 | 0.0028 | 0.0030 | 6373 | 0 | 0 | 0 | 136.8 |
| medium_patch | stx_patch_utf8 | 4108 | 156.09 | 25.10 | 0.1534 | 0.1629 | 47909 | 0 | 0 | 0 | 136.8 |

##### IMF Streaming Multi-GiB Fixity Hashing (O(1) heap)

| `case` | `impl` | `gib` | `gib_per_s` | `mib_per_s` | `p50_ms` | `p95_ms` | `alloc_B_per_op` | `gen0` | `gen1` | `gen2` | `peak_rss_mb` |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 2GiB_dummy_mxf | stx_imf_sha256 | 2.00 | 2.105 | 2155.6 | 950.08 | 950.08 | 1968 | 0 | 0 | 0 | 136.8 |
| 2GiB_dummy_mxf | bcl_sha256_stream | 2.00 | 2.110 | 2160.2 | 948.05 | 948.05 | 1696 | 0 | 0 | 0 | 136.8 |

##### TTML / IMSC / EBU-TT-D

| `case` | `impl` | `cues` | `bytes` | `cues_per_s` | `b_per_cue` | `mib_per_s` | `p50_ms` | `p95_ms` | `gen0` | `gen1` | `gen2` | `peak_rss_mb` |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1k | stx_ttml_parse_validate | 1000 | 94054 | 555114 | 788.4 | 49.79 | 1.791 | 1.846 | 1 | 0 | 0 | 136.8 |
| 1k | bcl_xml_reader | 1000 | 94054 | 3838821 | 30.5 | 344.33 | 0.258 | 0.282 | 0 | 0 | 0 | 136.8 |
| 1k | bcl_xdocument | 1000 | 94054 | 769442 | 607.5 | 69.02 | 1.278 | 1.376 | 1 | 0 | 0 | 136.8 |
| 50k | stx_ttml_parse_validate | 50000 | 5017054 | 530941 | 822.7 | 50.81 | 99.047 | 102.071 | 10 | 9 | 3 | 155.2 |
| 50k | bcl_xml_reader | 50000 | 5017054 | 4517882 | 1.7 | 432.33 | 10.947 | 11.352 | 0 | 0 | 0 | 155.2 |
| 50k | bcl_xdocument | 50000 | 5017054 | 1207133 | 603.9 | 115.51 | 35.364 | 57.873 | 6 | 5 | 1 | 155.2 |

#### .NET 11.0.1 (`RUNTIME 11.0.1 OS=Unix 7.3.9.1`)

##### DASH LL-DASH MPD + Patch

| `case` | `impl` | `bytes` | `us_per_op` | `mib_per_s` | `p50_ms` | `p95_ms` | `alloc_B_per_op` | `gen0` | `gen1` | `gen2` | `peak_rss_mb` |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| small | stx_dash_reader | 907 | 13.81 | 62.62 | 0.0135 | 0.0140 | 4715 | 0 | 0 | 0 | 135.3 |
| small | bcl_xml_reader | 907 | 10.30 | 84.02 | 0.0101 | 0.0105 | 9052 | 0 | 0 | 0 | 135.3 |
| small | bcl_xdocument | 907 | 17.71 | 48.85 | 0.0171 | 0.0219 | 13901 | 0 | 0 | 0 | 135.3 |
| medium | stx_dash_reader | 4108 | 81.05 | 48.34 | 0.0805 | 0.0848 | 22869 | 0 | 0 | 0 | 135.3 |
| medium | bcl_xml_reader | 4108 | 52.86 | 74.11 | 0.0523 | 0.0558 | 18709 | 0 | 0 | 0 | 135.3 |
| medium | bcl_xdocument | 4108 | 98.03 | 39.96 | 0.0973 | 0.1018 | 52175 | 0 | 0 | 0 | 135.3 |
| large | stx_dash_reader | 60071 | 1204.94 | 47.54 | 1.1999 | 1.2189 | 324459 | 0 | 0 | 0 | 135.3 |
| large | bcl_xml_reader | 60071 | 504.12 | 113.64 | 0.5025 | 0.5086 | 19659 | 0 | 0 | 0 | 135.3 |
| large | bcl_xdocument | 60071 | 1243.82 | 46.06 | 1.2437 | 1.2552 | 533693 | 0 | 0 | 0 | 135.3 |
| medium_patch | stx_patch_model | 314 | 2.91 | 102.76 | 0.0027 | 0.0028 | 6373 | 0 | 0 | 0 | 135.3 |
| medium_patch | stx_patch_utf8 | 4108 | 146.01 | 26.83 | 0.1448 | 0.1512 | 47909 | 0 | 0 | 0 | 135.3 |

##### IMF Streaming Multi-GiB Fixity Hashing (O(1) heap)

| `case` | `impl` | `gib` | `gib_per_s` | `mib_per_s` | `p50_ms` | `p95_ms` | `alloc_B_per_op` | `gen0` | `gen1` | `gen2` | `peak_rss_mb` |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 2GiB_dummy_mxf | stx_imf_sha256 | 2.00 | 2.124 | 2175.3 | 941.50 | 941.50 | 1968 | 0 | 0 | 0 | 135.3 |
| 2GiB_dummy_mxf | bcl_sha256_stream | 2.00 | 2.123 | 2173.7 | 942.15 | 942.15 | 1696 | 0 | 0 | 0 | 135.3 |

##### TTML / IMSC / EBU-TT-D

| `case` | `impl` | `cues` | `bytes` | `cues_per_s` | `b_per_cue` | `mib_per_s` | `p50_ms` | `p95_ms` | `gen0` | `gen1` | `gen2` | `peak_rss_mb` |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1k | stx_ttml_parse_validate | 1000 | 94054 | 325792 | 788.4 | 29.22 | 2.249 | 4.513 | 1 | 0 | 0 | 135.3 |
| 1k | bcl_xml_reader | 1000 | 94054 | 4702563 | 30.5 | 421.81 | 0.211 | 0.220 | 0 | 0 | 0 | 135.3 |
| 1k | bcl_xdocument | 1000 | 94054 | 634492 | 607.5 | 56.91 | 1.556 | 1.883 | 1 | 0 | 0 | 135.3 |
| 50k | stx_ttml_parse_validate | 50000 | 5017054 | 589474 | 822.7 | 56.41 | 90.575 | 92.573 | 10 | 9 | 3 | 152.0 |
| 50k | bcl_xml_reader | 50000 | 5017054 | 4698851 | 1.7 | 449.65 | 10.631 | 10.744 | 0 | 0 | 0 | 152.0 |
| 50k | bcl_xdocument | 50000 | 5017054 | 1159160 | 603.9 | 110.92 | 37.706 | 58.458 | 6 | 5 | 1 | 152.0 |

### `System.Text.Xml.BuildTools.Benchmarks` — S4.8 Build Systems/Tooling (`--run`)

- Note: peak_rss_mb reports cumulative process-wide Process.PeakWorkingSet64.

#### .NET 10.0.16 (`RUNTIME 10.0.16 OS=Unix 7.3.9.1`)

| `corpus_files` | `total_bytes` | `engine` | `files_per_s` | `mib_per_s` | `p50_ms` | `p95_ms` | `alloc_B_per_file` | `gen0` | `gen1` | `gen2` | `peak_rss_mb` |
| ---: | ---: | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 100 | 27439 | stx_minimal_diff | 130898.6 | 34.25 | 0.759 | 0.798 | 4452 | 0 | 0 | 0 | 81.9 |
| 100 | 27439 | xdocument_preserve_ws | 83736.9 | 21.91 | 1.165 | 1.438 | 14530 | 1 | 0 | 0 | 84.2 |
| 100 | 27439 | xmldocument_preserve_ws | 64684.8 | 16.93 | 1.500 | 1.697 | 13237 | 0 | 0 | 0 | 86.5 |
| 5000 | 1392909 | stx_minimal_diff | 87709.7 | 23.30 | 57.402 | 57.793 | 4486 | 4 | 0 | 0 | 86.5 |
| 5000 | 1392909 | xdocument_preserve_ws | 70686.3 | 18.78 | 76.999 | 79.536 | 14647 | 13 | 0 | 0 | 86.5 |
| 5000 | 1392909 | xmldocument_preserve_ws | 70907.7 | 18.84 | 67.353 | 84.048 | 13224 | 11 | 10 | 0 | 91.7 |

#### .NET 11.0.1 (`RUNTIME 11.0.1 OS=Unix 7.3.9.1`)

| `corpus_files` | `total_bytes` | `engine` | `files_per_s` | `mib_per_s` | `p50_ms` | `p95_ms` | `alloc_B_per_file` | `gen0` | `gen1` | `gen2` | `peak_rss_mb` |
| ---: | ---: | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 100 | 27439 | stx_minimal_diff | 127948.1 | 33.48 | 0.769 | 0.828 | 4452 | 0 | 0 | 0 | 77.5 |
| 100 | 27439 | xdocument_preserve_ws | 59876.4 | 15.67 | 1.494 | 2.092 | 14548 | 1 | 0 | 0 | 83.2 |
| 100 | 27439 | xmldocument_preserve_ws | 54292.3 | 14.21 | 1.675 | 1.994 | 13295 | 0 | 0 | 0 | 85.1 |
| 5000 | 1392909 | stx_minimal_diff | 74214.3 | 19.72 | 67.067 | 72.505 | 4486 | 4 | 0 | 0 | 85.1 |
| 5000 | 1392909 | xdocument_preserve_ws | 60755.1 | 16.14 | 83.126 | 87.072 | 14659 | 13 | 0 | 0 | 85.1 |
| 5000 | 1392909 | xmldocument_preserve_ws | 56321.9 | 14.96 | 85.303 | 106.197 | 13225 | 11 | 10 | 0 | 91.1 |
