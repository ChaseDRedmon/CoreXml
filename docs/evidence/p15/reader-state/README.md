# Allocations in the streaming reader

[Bounded decoding and segmented text](../segments/README.md) addressed large scratch buffers
for [#627](https://github.com/ChaseDRedmon/System.Text.Xml/issues/627). At 4 KiB the new
path initially cost an extra 672–808 B per non-UTF-8 HTTP read compared with #597.
The measurements below isolate that fixed cost and repeat the large-input checks.

## Fixed cost of a 4 KiB HTTP read

[Timed observations](timed.csv) are median managed bytes per operation for
`StreamContent.ReadFromXmlAsync` with a forward-only source returning at most 997 bytes.
Each entry matched across .NET 10.0.8 and 11.0.1, using both reflection and generated
metadata. The fixture has eight short values and a longer final value. Each label uses
4,096 bytes of XML, plus a two-byte BOM for generic UTF-16. Equal byte counts can encode
different text lengths. Compare the same row across revisions.

| Charset | #597 pooled chars | #644 segmented | #650 final text | Parser state | Root plans | Pipe | Stream lease | Change from #650 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| UTF-8 | 34,200 | 9,720 | 9,720 | 9,448 | 9,320 | 9,320 | 9,320 | −400 |
| ISO-8859-1 | 9,272 | 10,080 | 10,080 | 9,808 | 9,504 | 9,176 | 9,064 | −1,016 |
| Windows-1252 | 9,240 | 9,912 | 9,912 | 9,640 | 9,512 | 9,184 | 9,072 | −840 |
| US-ASCII | 9,304 | 10,056 | 10,056 | 9,784 | 9,480 | 9,152 | 9,040 | −1,016 |
| UTF-16LE | 5,008 | 5,816 | 5,816 | 5,544 | 5,416 | 5,088 | 4,976 | −840 |
| UTF-16BE | 5,008 | 5,816 | 5,816 | 5,544 | 5,416 | 5,088 | 4,976 | −840 |
| UTF-16 | 5,008 | 5,816 | 5,816 | 5,544 | 5,416 | 5,088 | 4,976 | −840 |

The table follows code changes. The independent process batches ran in the order
`bulk`, `stream`, `state`, `plans`, `pipe`, `tail`, `reuse`. The [verification script](verify.py)
pins each column to its full commit. `tail` is the immediate parent of `state`.

1. **Parser state** at `c90609f` saves 272 B in all 28 cases. The leased read workspace
   owns a mutable struct passed by reference, resets it on disposal and releases transient
   metadata, partial values and model references. The reader compares names directly and
   shares the default immutable stream reader options.
2. **Root plans** at `f451e9a` save 128 B in all 28 cases. Ordinary roots reuse the frozen
   options cache. Explicit and polymorphic contracts retain their own handling. HTTP reads
   of Latin-1 and ASCII save a further 176 B by supplying the code page to the strict
   decoder selected after BOM detection. Writes still use strict encoder fallback.
3. **Pipe** at `0759907` saves 328 B in the 24 transcoded cases. With default buffering
   a single operation alternates writing one decoded block and consuming available input.
   There is no independent producer. A flush therefore cannot wait for that same reader
   ([thresholds](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.IO.Pipelines/src/System/IO/Pipelines/PipeOptions.cs)).
   Both ends complete before [reset](https://learn.microsoft.com/dotnet/api/system.io.pipelines.pipe.reset?view=net-11.0).
   If buffered input exceeds 128 KiB the workspace drops its reference to this pipe.
   Custom buffer sizes retain the existing stream reader. UTF-8 bypasses this pipe.
4. **Stream lease** at `5ea739b` saves another 112 B per transcoded read. One thread-local
   spare is removed before use. Disposal releases pooled buffers and clears the input,
   decoder, offsets and any pending output. Overlapping operations get independent state.
   The isolated decoder microbenchmark still constructs a fresh adapter.

[Allocation samples](samples.csv) support the attribution. Across the twelve traces per
stage, #650 recorded 1,042 ticks for a 200 B parser and 271 for 40 B stream options.
Neither type occurred in the parser-state stage. The pipe stage still recorded 427 ticks
for 112 B transcoding streams. The lease stage recorded none for that type. UTF-8 still
uses a stream reader. EventPipe samples are statistical, include initialization and warmup,
and cannot establish a byte count or prove that a site never allocates. The separate
untraced differences in the table measure each group of changes.

## Latency and collections

Median µs/read for the .NET 11 generated binder in the same isolated 4 KiB runs follow.
The per-process [table](timed.csv) also includes both .NET 10 binders and .NET 11 reflection.

| Charset | #597 | #650 | Stream lease |
| --- | ---: | ---: | ---: |
| UTF-8 | 14.761 | 13.380 | 13.661 |
| ISO-8859-1 | 5.898 | 16.995 | 16.046 |
| Windows-1252 | 10.247 | 19.671 | 18.961 |
| US-ASCII | 5.193 | 15.256 | 14.622 |
| UTF-16LE | 4.205 | 15.481 | 16.844 |
| UTF-16BE | 8.435 | 18.906 | 20.093 |
| UTF-16 | 4.233 | 15.460 | 16.508 |

The streaming path still spends more time on non-UTF-8 input than #597. These runs
prioritize allocation and bounded decoding. Stages were measured separately with one
process per cell. Small timing differences need confirmation. Over 1,146,880 timed
operations per stage, Gen 0/1/2 collection counts were 756/26/0 for #597, 576/28/0
for #650 and 500/34/0 with stream leases. Gen 1 counts increased in this comparison.
Warm bytes alone cannot predict GC pause time, process memory or server throughput.

## Cross-checks at 4 KiB and 1 MiB

The [core matrix](core.csv) compares the pre-milestone tree `f11b2b4` with `5ea739b`.
All 48 previously supported Stream and PipeReader pairs allocated less. The other 32
observations are newly supported Latin-1 and Windows-1252 inputs with an explicit option.
The [HTTP matrix](read.csv) compares #597 with `5ea739b`. It includes 19,600 matched calls
per revision and 2,450 additional decoder-only calls on the candidate.

| Runtime | HTTP pairs | Lower B/op | Equal B/op | Higher B/op |
| --- | ---: | ---: | ---: | ---: |
| .NET 10.0.8 | 112 | 106 | 3 | 3 |
| .NET 11.0.1 | 112 | 108 | 4 | 0 |

The 28 decoder-only rows stayed at 40 B for the UTF-8 source control, 152 for ASCII,
208 for Latin-1 and 216 for Windows-1252 or UTF-16 at both sizes. The full model still
allocates strings and collections proportional to the result. The parser can retain input
for an incomplete token. A warm pool can hide large rentals from allocation counters.

### .NET 11.0.1 chunked HTTP content, 1 MiB

| Workload | #597 B/op | Stream lease B/op | #597 µs/op | Stream lease µs/op |
| --- | ---: | ---: | ---: | ---: |
| Generated UTF-8 | 6,778,024 | 2,155,592 | 3,009 | 2,502 |
| Generated ISO-8859-1 | 2,159,624 | 2,159,416 | 1,496 | 2,633 |
| Generated Windows-1252 | 2,159,592 | 2,159,424 | 2,741 | 3,205 |
| Generated US-ASCII | 2,167,816 | 2,167,552 | 1,221 | 2,515 |
| Generated UTF-16LE | 1,110,880 | 1,110,848 | 990 | 2,692 |
| Generated UTF-16BE | 1,110,880 | 1,110,848 | 1,933 | 3,613 |
| Generated UTF-16 | 1,110,880 | 1,110,848 | 986 | 2,711 |
| Scalar ISO-8859-1 enumeration | 8,518,336 | 4,084,901 | 186,956 | 9,056 |

Scalar enumeration consumed 997 bytes before the first Latin-1 result, down from
1,048,576. Median time to first item fell from 291.4 to 20.1 µs. Process peak RSS
fell from 119,908 to 89,208 KiB in these separate runs. This preserves the
[streaming contract](../encoding/README.md). A malformed
suffix can fail after a consumer receives earlier items. The complete enumeration
figures include all the yielded strings.

### UTF-8 controls

Both allocation and elapsed time were lower for all 16 Stream and PipeReader
pairs against the pre-milestone baseline. Against #597, the 24 HTTP chunked,
bounded and enumeration pairs also used fewer bytes and less time. The eight
UTF-8 single-model reads from known-length byte content used the same number of
bytes in seven cases and 11 B/op fewer in one. Four of those eight were slower.
The largest observed increase was 4.1% for the .NET 11 generated 1 MiB model.
That short comparison cannot establish a zero latency regression across all inputs.

### Follow-up on three .NET 10 results

The original large-input matrix uses five samples of three operations. Two Windows-1252
chunked reads increased by 387–469 B/op. Known-length ASCII with reflection increased
by 2,005 B/op. All three individual runs also had intervals below the corresponding
#597 median. The [longer repeat](large.csv) keeps the original fixtures and checks both
labels in both transport shapes, both binders and both runtimes. Four pairs of fresh
processes alternate which version goes first. Each process warms up for 128 calls and
records five intervals of 128 calls. Each reported value is the median of four process
medians. The range covers all 20 measured intervals per version.

| .NET 10 case | Short change B/op | Longer #597 B/op | Longer streaming B/op | Longer change B/op |
| --- | ---: | ---: | ---: | ---: |
| Windows-1252 chunked, generated | +469 | 2,160,150 | 2,159,940 | −211 |
| Windows-1252 chunked, reflection | +387 | 2,160,124 | 2,159,963 | −160 |
| ASCII known length, reflection | +2,005 | 2,167,828 | 2,168,217 | +389 |

Differences use the unrounded medians. Across the 16 longer pairs, Windows-1252 saved
127–281 B/op and ASCII cost 142–389 B/op. The largest ASCII increase is under 0.02%
of allocated bytes. All 16 recorded more Gen 2 collections in the streaming candidate.
These sustained measurements are separate from the 4 KiB and short large-input runs.

In the short UTF-8 measurements, all 16 core pairs, all 16 chunked HTTP read pairs
(including bounded reads) and all eight enumeration pairs used fewer bytes and had lower
elapsed medians. Known-length HTTP reads showed seven ties on allocation and one saving
of 10.67 B/op. Four of those eight took longer, with the largest increase at 4.1%.
The [pressure study](#constrained-gc-and-transport) below used more calls and a different
payload. The timing direction depends on the workload.

### Why can a smaller read cost more in a sustained run?

The [per-call probe](calls.patch) records changes in the thread allocation counter and
all three GC counters for 640 consecutive calls after 128 warmups. Two trials per side
alternate order. The [individual process summaries](calls.csv) cover 40,960 calls.
The [histograms](histograms.csv) use a separate observed minimum for each version,
runtime, charset and transport, combining the two binders and trials. The known-length
and chunked minima always differ by 16 B.

| Label | Version | Minimum B, known length | Above the corresponding minimum | Mean excess B/call, .NET 10 | Mean excess B/call, .NET 11 |
| --- | --- | ---: | ---: | ---: | ---: |
| ASCII | #597 | 2,167,800 | 1,002 / 10,240 | 241 | 268 |
| ASCII | Stream lease | 2,167,536 | 1,449 / 10,240 | 666 | 696 |
| Windows-1252 | #597 | 2,159,576 | 842 / 10,240 | 537 | 553 |
| Windows-1252 | Stream lease | 2,159,408 | 1,356 / 10,240 | 514 | 530 |

The minimum fell by 264 B for ASCII and 168 B for Windows-1252. On ASCII the extra
counter movement more than offset the saving. Individual readings reached 8,192 B
above the minimum. Of the 1,449 higher ASCII readings in the streaming version,
1,360 saw no change in `GC.CollectionCount` during the call. A background collection
can overlap many calls. Unchanged counters alone cannot exclude GC activity.

### What the thread counter includes

In CoreCLR [11.0.1](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/vm/comutilnative.cpp#L858-L868)
and [10.0.8](https://github.com/dotnet/runtime/blob/v10.0.8/src/coreclr/vm/comutilnative.cpp#L919-L929),
`GC.GetAllocatedBytesForCurrentThread` subtracts the unused part of the current
allocation context. At the end of [background marking](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/gc/background.cpp#L2272-L2280)
the GC [clears the allocation pointers](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/gc/allocation.cpp#L1149-L1165).
The corresponding .NET 10 code is in [the marker](https://github.com/dotnet/runtime/blob/v10.0.8/src/coreclr/gc/gc.cpp#L39332-L39338)
and [the allocation context visitor](https://github.com/dotnet/runtime/blob/v10.0.8/src/coreclr/gc/gc.cpp#L8025-L8041).
After that change the counter no longer subtracts the unused space. This provides a
possible explanation for excess bytes on individual calls. A counter difference cannot
identify an allocated object. Losing unused space also carries a real cost.

The [controlled repeat](background.py) varies only
[background GC](https://learn.microsoft.com/en-us/dotnet/core/runtime-config/garbage-collector#background-gc)
in copies of the runtime configuration. The two modes use the same binaries for
each revision. Within each runtime, binder, charset and transfer combination, we
reverse both the revision and GC order on the second pass. Each mode covers 64
fresh processes and 40,960 measured calls. Separate [traces](background.csv)
check the GC type during ASCII reads. The trace samples establish neither the
cause of each counter change nor exact counts of allocated objects. Disabling
background GC here is an experimental control. The library leaves GC policy to the host.

All 16 minima (two revisions, two runtimes, two labels and both transfer modes)
were identical across the original run and both GC settings. Chunked content added
16 B in each case. The table counts calls above the corresponding minimum out of
5,120 per cell. The last column shows the average excess across **all** calls in the
background-on repeat.

| Runtime | Label | Revision | Original | Background on | Background off | Mean excess B/call, on |
| --- | --- | --- | ---: | ---: | ---: | ---: |
| .NET 10 | ASCII | #597 | 503 | 517 | 0 | 199 |
| .NET 10 | ASCII | Stream lease | 719 | 749 | 0 | 730 |
| .NET 10 | Windows-1252 | #597 | 419 | 424 | 0 | 564 |
| .NET 10 | Windows-1252 | Stream lease | 667 | 693 | 0 | 556 |
| .NET 11 | ASCII | #597 | 499 | 520 | 0 | 226 |
| .NET 11 | ASCII | Stream lease | 730 | 756 | 0 | 747 |
| .NET 11 | Windows-1252 | #597 | 423 | 427 | 0 | 555 |
| .NET 11 | Windows-1252 | Stream lease | 689 | 703 | 0 | 534 |

With background GC [on](on.csv), 4,789 of 40,960 reads exceeded the minimum.
With it [off](off.csv), zero did. Relative to #597 the ASCII mean rose by 267 B/op
on .NET 10 and 256 B/op on .NET 11 with background GC on. With it off, the mean
fell by 264 B/op on both runtimes.

On .NET 11 the ASCII traces show 90 → 115 Gen 2 starts with background GC on,
of which 88 → 113 were background collections. With background GC off, Gen 2
starts rose from 67 to 157. Each of the eight traces recorded 775 allocation ticks
for strings of at least 1,000,000 B across the process, 772 with a serializer
frame. The smaller minimum thus coexists with greater collection pressure.

## Constrained GC and transport

[Pressure data](pressure.csv) compare #650 with the stream-lease candidate, one CPU and
a 64 MiB managed heap limit. The [same driver](../segments/Control/Program.cs) runs four
processes per side in alternating order. Each warms up with 512 small requests, measures
the first large request separately, warms up with 256 large requests and measures 5 × 256
more. Each row covers 5,120 measured 1 MiB requests per side. Committed bytes in the CSV
are snapshots at the last GC. The limit applies to the managed heap only.

| Operation | Warm B/op | Median µs/op | Gen 2 | GC pause µs/op |
| --- | ---: | ---: | ---: | ---: |
| Kestrel .NET 10 reflection | 2,111,648 → 2,111,560 | 1,524 → 1,494 | 1,213 → 1,253 | 52.14 → 53.94 |
| Kestrel .NET 10 generated | 2,112,734 → 2,112,214 | 1,501 → 1,486 | 1,242 → 1,338 | 54.63 → 54.07 |
| Kestrel .NET 11 reflection | 2,112,687 → 2,112,604 | 1,519 → 1,626 | 1,342 → 1,326 | 47.73 → 49.14 |
| Kestrel .NET 11 generated | 2,113,462 → 2,113,012 | 1,532 → 1,576 | 1,392 → 1,345 | 49.67 → 49.00 |
| Direct .NET 11 generated, plain | 2,098,050 → 2,097,616 | 465 → 527 | 485 → 528 | 24.19 → 36.32 |
| Direct .NET 11 generated, trailing comment | 2,098,033 → 2,097,612 | 464 → 583 | 484 → 542 | 28.15 → 40.74 |

Kestrel includes the loopback client, MVC formatter and controller. Allocation ranges
overlap in all four Kestrel pairs. The median first-large allocation fell by 360 B in
all 12 direct comparisons. Direct timings on .NET 11 regressed for both plain and trailing-comment inputs. Their generated
mean times across all equal-length intervals rose by 82 and 106 µs/op. The additional
GC pause time accounts for about 12 and 13 µs/op respectively. The larger slowdown
remains unexplained by those pauses alone.

[Plain](plain.csv) and [trailing-comment](partial.csv) GC traces reuse the identical
assemblies. They include startup, warmup and the measured phase. These whole-process
counts sum two runs per side, separately from the four untraced pairs above. All 32
traces reported zero events lost, 1,537 large serializer string ticks each and no
large serializer byte or character array ticks. For .NET 11 generated plain text,
Gen 2 starts rose from 291 to 317. Large allocations triggered 284 and 311. For the
comment case the corresponding counts were 291 → 312 and 283 → 302. The [trigger
definitions](https://learn.microsoft.com/dotnet/fundamentals/diagnostics/runtime-garbage-collection-events#gcstart_v2-event)
distinguish large allocations from running out of large-object space. This workload
requires a large returned string. Reducing small per-read objects did not eliminate
that allocation.

## Final buffer and character quotas

The direct 1 MiB case includes a large, segmented final buffer. The token reader has
already validated that buffer when the deserializer checks its character budget.
Each [UTF-8 scalar](https://learn.microsoft.com/dotnet/standard/base-types/character-encoding-introduction#utf-8-and-utf-32)
uses at least as many bytes as UTF-16 code units. When even the byte count fits
the remaining budget, a second pass to count UTF-16 units cannot change the result.
This shortcut applies only at end of input. Earlier reads carry the exact count
forward. Tight quotas still use the existing BOM and character accounting.

The [new pressure comparison](final-pressure.csv) repeats the same 64 MiB test from
#650 to the final version, including Kestrel. A separate [direct control](quotas.csv)
compares #650, the stream lease and the final version in all six orders. Each batch
pairs background GC on and off, alternating which runs first. The latter control
reuses the stream-lease binaries from the first pressure study and the final
binaries from the second study.

The table reports median µs per generated read. Each cell is the median of six
process medians. Each process takes five 256-operation measurements.

| Runtime | Input | Background GC | #650 | Stream lease | Final | Faster than lease | Faster than #650 |
| --- | --- | --- | ---: | ---: | ---: | ---: | ---: |
| .NET 10 | Plain | On | 545.7 | 600.3 | 579.7 | 5/6 | 1/6 |
| .NET 10 | Plain | Off | 594.8 | 600.1 | 580.2 | 6/6 | 6/6 |
| .NET 10 | Comment | On | 568.1 | 611.1 | 549.6 | 5/6 | 4/6 |
| .NET 10 | Comment | Off | 599.6 | 601.5 | 583.0 | 6/6 | 6/6 |
| .NET 11 | Plain | On | 463.5 | 540.5 | 537.8 | 2/6 | 0/6 |
| .NET 11 | Plain | Off | 255.8 | 256.5 | 241.7 | 6/6 | 6/6 |
| .NET 11 | Comment | On | 438.2 | 528.8 | 478.8 | 4/6 | 0/6 |
| .NET 11 | Comment | Off | 257.6 | 266.9 | 242.9 | 6/6 | 6/6 |

Across **both** binders the final version beat the stream lease in 47/48 pairs
with background GC off and 29/48 with it on. Relative to #650 those counts are
46/48 and 13/48. Skipping the last scan helps most consistently in the off
control. It leaves a measurable .NET 11 regression against #650 under the
64 MiB limit with background GC enabled.

In the separate pressure run, median warm bytes fell in all 16 comparisons
with #650. Direct first-large medians fell by 360 B in each of the 12 comparisons.
The four Kestrel warm allocation ranges overlapped. .NET 11 generated Kestrel
measurements moved from 2,113,817 to 2,113,329 B/request and 1,655 to 1,520 µs/request.
Reflection moved from 2,112,615 to 2,112,546 B/request and 1,516 to 1,561 µs/request.
First-large Kestrel allocations varied more, including a 111,468 B increase for
.NET 11 reflection. The earlier comparison against the stream lease showed a
slowdown in generated Kestrel instead. Both comparisons use #650 as the baseline.

### Heap size and process costs

A follow-up [study](heap.csv) uses the generated .NET 11 reader on 1 MiB UTF-8
inputs. The [driver](heap.py) changes only argument parsing and the heap-limit
check in the [original control](../segments/Control/Program.cs). It checks the
actual limit on startup. The [limits](https://learn.microsoft.com/dotnet/core/runtime-config/garbage-collector#heap-hard-limit)
are 64, 128 and 256 MiB. Each of the three code revisions runs in each position
twice. Each GC mode runs first three times in each group. Direct calls read 997-byte
segments from an existing sequence after a 17-byte first segment. Kestrel adds
loopback HTTP, the MVC formatter, a controller and a client.

This study uses workstation GC on CPU 2 and the process-wide
`GC.GetTotalAllocatedBytes(true)` counter, including the loopback client for
Kestrel. Each reported warm latency and byte count is the median of six process medians, with
5 × 256 measured requests per process. Gen 2 counts total the 7,680 warm requests.
The process columns come from [Linux resource accounting](https://man7.org/linux/man-pages/man2/getrusage.2.html)
for separate children. They include startup and warmup. A minor fault was serviced
without disk I/O. The counter identifies neither a particular .NET object nor
which part of the process made the access. CPU time includes GC threads.

With background GC enabled we observed the following warm measurements. The last
version here is `4cf4f0e`, which includes all the reader changes through the
quota check. Each of the three timing columns is in µs/request.

| Path | Limit | #597 | #650 | After quota | B/request, #597 → after quota | Gen 2, #597 → after quota |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Kestrel | 64 MiB | 2,566 | 1,533 | 1,449 | 8,411,333 → 2,112,929 | 3,474 → 2,019 |
| Kestrel | 128 MiB | 2,306 | 1,680 | 1,548 | 8,410,119 → 2,113,146 | 3,435 → 2,023 |
| Kestrel | 256 MiB | 2,214 | 1,527 | 1,408 | 8,422,842 → 2,112,987 | 3,263 → 2,007 |
| Direct | 64 MiB | 598 | 452 | 587 | 2,101,116 → 2,097,653 | 810 → 784 |
| Direct | 128 MiB | 517 | 431 | 415 | 2,101,110 → 2,097,390 | 598 → 698 |
| Direct | 256 MiB | 517 | 442 | 416 | 2,101,060 → 2,097,387 | 614 → 676 |

Relative to #597, the new reader was faster in all 36 Kestrel pairs with both
GC settings combined. With the 64 MiB limit and background GC on, Kestrel
pause time fell from 282.8 to 49.3 µs/request. This comparison spans the
intervening changes to the MVC formatter, decoding and segmented text. The
small difference between #650 and the quota version shows why the full gain
cannot be credited to the quota check.

The direct path shows a tradeoff. At 64 MiB with background GC on, the new
reader beat #597 in three of six pairs and #650 in none. The difference
against #650 coincided with more minor faults and system CPU time.

| Limit and GC mode | Minor faults/process, #650 → after quota | System ms/process | User ms/process |
| --- | ---: | ---: | ---: |
| 64 MiB, on | 212,396 → 339,572 | 277 → 414 | 537 → 536 |
| 128 MiB, on | 168,276 → 178,959 | 237 → 231 | 538 → 521 |
| 256 MiB, on | 171,883 → 172,818 | 248 → 234 | 542 → 515 |
| 64 MiB, off | 10,211 → 10,143 | 66 → 59 | 454 → 436 |

At 64 MiB with background GC off both direct cases had 3,840 Gen 2
collections. Median times were 259 → 244 µs. At 128 and 256 MiB with it
on, the newer reader beat #650 in 11 of the 12 direct pairs. The sensitivity
to configuration and the additional system time explain why comparing managed
bytes alone gives a poor latency prediction. This study cannot attribute the
page faults to a specific allocation or predict behavior in a different container.

### Known-length UTF-8

The [longer comparison](known.csv) uses `ByteArrayContent` and the same XML
as the short UTF-8 runs. It checks `GC.GetAllocatedBytesForCurrentThread` and
rejects operations that suspend. Compare this series within its own table. For each binder, runtime and size we ran 12 pairs
in alternating order. Each process warmed up for one full interval and took
five more. That gives 1,966,080 measured 4 KiB calls and 15,360 measured
1 MiB calls per side for each binder and runtime. The table compares #597
with `4cf4f0e` after the quota change. Time changes are the medians of the
12 paired changes, so they can differ from the ratio of medians.

| Runtime | Binder | Input | #597 B/read | After quota B/read | Paired time change | Faster pairs |
| --- | --- | --- | ---: | ---: | ---: | ---: |
| .NET 10 | Reflection | 4 KiB | 9,032 | 9,032 | −0.99% | 8/12 |
| .NET 10 | Generated | 4 KiB | 9,032 | 9,032 | +0.63% | 4/12 |
| .NET 11 | Reflection | 4 KiB | 9,032 | 9,032 | −0.07% | 7/12 |
| .NET 11 | Generated | 4 KiB | 9,032 | 9,032 | −0.91% | 8/12 |
| .NET 10 | Reflection | 1 MiB | 2,155,490 | 2,155,475 | +1.79% | 0/12 |
| .NET 10 | Generated | 1 MiB | 2,155,470 | 2,155,468 | +1.75% | 0/12 |
| .NET 11 | Reflection | 1 MiB | 2,155,399 | 2,155,475 | +3.75% | 0/12 |
| .NET 11 | Generated | 1 MiB | 2,155,444 | 2,155,468 | +1.31% | 2/12 |

All four large cases slowed down. The two .NET 11 large reads also showed
small increases in measured bytes. This content takes the contiguous UTF-8
path. The segmented parser's final character check cannot remove work from
that path. Most of this 1 MiB fixture is one long ASCII value. It also includes
2,048 short values with a non-ASCII character. The result contains 2,049 strings.

### Plain UTF-8 text in the synchronous reader

The [literal text reader](../../../../src/System.Text.Xml/Internal/FastPath/FastXmlReader.cs)
used to search separately for `]]>` and then for references and line endings.
Every [forbidden delimiter in character data](https://www.w3.org/TR/xml/#syntax)
contains `]`. One search for `]`, `&` or carriage return identifies the common
case where none of that work is needed. A bracket still takes the full check,
even if it is legal. Bracket-heavy input can see an additional scan.

The [strict decoder](../../../../src/System.Text.Xml/Internal/FastPath/Utf8XmlPrimitives.cs)
already checks whether all bytes lie in `0x20–0x7F`. In that subset,
[UTF-8](https://www.rfc-editor.org/rfc/rfc3629#section-3) has one byte per
character, with the same code points as Latin-1. We use the runtime's exact-length
widening operation for just that subset. [CoreCLR 10.0.8](https://github.com/dotnet/runtime/blob/v10.0.8/src/libraries/System.Private.CoreLib/src/System/Text/Latin1Encoding.cs#L549-L615)
and [11.0.1](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/System/Text/Latin1Encoding.cs#L550-L616)
can allocate the result with the known length. All other bytes still require
the UTF-8 and XML checks. This change does not enable a legacy charset on the wire.

The [three-way comparison](literal.csv) uses the same fixture and interval
lengths. It runs all six revision orders twice per cell. `bulk` identifies #597,
`quota` the intermediate reader at `4cf4f0e`, and `literal` the follow-up.
Each paired percentage compares the follow-up against the indicated reference.
The separate [GC control](literal_gc.csv) uses the same binaries for 1 MiB
inputs in both GC modes. It runs all six orders once, reversing the GC order
between trials. Each group covers 7,680 reads across six fresh processes.
Minimum and maximum bytes are interval averages. The GC control records
process medians and does not measure the footprint of individual objects.

| Runtime | Binder | Input | #597 B/read | Final B/read | vs #597 time | Faster pairs | vs quota time | Faster pairs |
| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| .NET 10 | Generated | 1 MiB | 2,155,483 | 2,155,458 | −7.00% | 12/12 | −8.65% | 12/12 |
| .NET 10 | Generated | 4 KiB | 9,032 | 9,032 | −8.73% | 12/12 | −8.98% | 12/12 |
| .NET 10 | Reflection | 1 MiB | 2,155,485 | 2,155,482 | −5.40% | 12/12 | −6.67% | 12/12 |
| .NET 10 | Reflection | 4 KiB | 9,032 | 9,032 | −9.02% | 12/12 | −8.40% | 12/12 |
| .NET 11 | Generated | 1 MiB | 2,155,442 | 2,155,364 | −5.24% | 12/12 | −5.77% | 12/12 |
| .NET 11 | Generated | 4 KiB | 9,032 | 9,032 | −6.42% | 12/12 | −5.94% | 12/12 |
| .NET 11 | Reflection | 1 MiB | 2,155,435 | 2,155,356 | −5.22% | 11/12 | −8.65% | 12/12 |
| .NET 11 | Reflection | 4 KiB | 9,032 | 9,032 | −5.66% | 12/12 | −6.95% | 12/12 |

For the 1 MiB controls, these are the lowest interval average followed by
the median of the six process medians, in bytes per call. Values in both
tables are rounded to the nearest byte.

| Runtime | Binder | Background GC | #597 min / median | Quota min / median | Final min / median |
| --- | --- | --- | ---: | ---: | ---: |
| .NET 10 | Generated | off | 2,155,304 / 2,155,304 | 2,155,304 / 2,155,304 | 2,155,304 / 2,155,304 |
| .NET 10 | Generated | on | 2,155,400 / 2,155,462 | 2,155,401 / 2,155,483 | 2,155,377 / 2,155,459 |
| .NET 10 | Reflection | off | 2,155,304 / 2,155,304 | 2,155,304 / 2,155,304 | 2,155,304 / 2,155,304 |
| .NET 10 | Reflection | on | 2,155,434 / 2,155,512 | 2,155,395 / 2,155,505 | 2,155,401 / 2,155,489 |
| .NET 11 | Generated | off | 2,155,304 / 2,155,304 | 2,155,304 / 2,155,304 | 2,155,304 / 2,155,304 |
| .NET 11 | Generated | on | 2,155,395 / 2,155,487 | 2,155,394 / 2,155,472 | 2,155,349 / 2,155,435 |
| .NET 11 | Reflection | off | 2,155,304 / 2,155,304 | 2,155,304 / 2,155,304 | 2,155,304 / 2,155,304 |
| .NET 11 | Reflection | on | 2,155,412 / 2,155,493 | 2,155,428 / 2,155,510 | 2,155,357 / 2,155,455 |

Across the eight input, runtime and binder combinations, the median paired
time fell by 5.2–9.0% against #597 and by 5.8–9.0% against the quota change.
The final revision was faster in 95 of 96 pairs against #597 and all 96
against the quota change. This result applies to the plain-text fixture.

With background GC disabled, every 1 MiB interval recorded 2,155,304 B/read.
With it enabled, the small differences varied across runs and revisions.
The 76 B increase in the earlier .NET 11 reflection comparison did not persist
at that size. These controls support treating the allocation cost as effectively
flat for this workload. They cannot assign the variation to a specific object.

## Reproduction and scope

Use the [encoding](../encoding/README.md) and [pressure](../segments/README.md) prerequisites
with SDK 11.0.101 on Linux. The 4 KiB run also needs `patch`, `dotnet-trace` (10.0.750501
in this run), a fixed logical CPU and a new output directory each time.
Use clean worktrees at the hashes in `verify.py`. Its `QUOTA` pair gives
`quota_commit` and `quota_tree`. The `LITERAL` pair gives `literal_commit`
and `literal_tree`. Keep the probes from this directory
and its siblings constant, including when measuring older worktrees.
The archived `known.py` checks a Git patch whose index lines used seven
digits. Set that width for just those two commands so a fresh clone can
reproduce the checksum.

```bash
# From docs/evidence/p15/reader-state, set worktree and output paths first.
python3 -I -B verify.py
bash run.sh ../encoding "$stage_worktree" "$new_stage_directory" 2
# With all seven directories named exactly as below, pass their full paths.
python3 -I -B report.py "$new_report" "$out"/{bulk,stream,tail,state,plans,pipe,reuse}
bash ../encoding/pair.sh core "$main" "$reuse" "$new_core" 2
bash ../encoding/pair.sh read "$bulk" "$reuse" "$new_read" 2
python3 -I -B ../encoding/summary.py core "$new_core" "$new_core.csv"
python3 -I -B ../encoding/summary.py read "$new_read" "$new_read.csv"
bash large.sh ../encoding "$bulk" "$reuse" "$new_large" 2
python3 -I -B calls.py ../encoding "$bulk" "$reuse" "$new_calls" 2 > "$new_calls.csv"
python3 -I -B background.py ../segments/gc "$new_calls" "$new_bg" > "$new_bg.csv"
bash ../segments/pressure.sh "$tail" "$reuse" "$new_pressure" 2
python3 -I -B ../segments/pressure.py "$new_pressure" > "$new_pressure.csv"
GIT_CONFIG_COUNT=1 GIT_CONFIG_KEY_0=core.abbrev GIT_CONFIG_VALUE_0=7 \
  python3 -I -B known.py ../encoding "$bulk" "$quota" "$known" 2 "$quota_commit" "$quota_tree" > "$known.csv"
bash ../segments/pressure.sh "$tail" "$quota" "$new_final" 2
python3 -I -B ../segments/pressure.py "$new_final" > "$new_final.csv"
python3 -I -B quota.py ../segments "$new_pressure" "$new_final" "$perms" > "$perms.csv"
python3 -I -B heap.py .. "$bulk" "$tail" "$quota" "$new_heap" > "$new_heap.csv"
GIT_CONFIG_COUNT=1 GIT_CONFIG_KEY_0=core.abbrev GIT_CONFIG_VALUE_0=7 \
  python3 -I -B known.py ../encoding "$bulk" "$quota" "$new_literal" 2 "$quota_commit" "$quota_tree" \
  "$literal" "$literal_commit" "$literal_tree" > "$new_literal.csv"
python3 -I -B literal_gc.py "$new_literal/literal.json" "$new_lgc" > "$new_lgc.csv"
python3 -I -B diagnose.py ../segments/gc "$new_pressure" "$new_gc" 2
```

[The interval patch](intervals.patch) only extends the warmup and sample size of the
existing probe for the 4 KiB study. Each process checks the model, warms up 8,192 times,
takes five intervals of 8,192 calls, and checks again. The thread-local allocation counter
requires synchronous completion. The probe fails on suspension. The runs used workstation
GC, tiered compilation, PGO and one logical processor. Code page registration is common
to both sides. These in-memory HTTP content reads exclude sockets and the ASP.NET Core
pipeline. Kestrel measurements use a separate process-wide counter.

The JSON archives retain the measured outputs, input identities, assembly hashes and
processed trace data. Raw `.nettrace` files are represented by digests only. `verify.py`
restores the archived inputs in a temporary directory, checks the manifests and rebuilds
all nineteen CSV files for byte comparison. The [encoding probe](../encoding/Probe/Program.cs)
and the [pressure driver](../segments/pressure.sh) describe the payloads and counters.
Unsupported historical cases remain blank. Only matched operations support a before/after
comparison. The measurements use synthetic data and give no estimate of charset prevalence
on healthcare networks.
