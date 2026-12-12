# Bounded decoding and segmented XML text

See the [reader follow-up](../reader-state/README.md) for the fixed costs of
4 KiB reads, the remaining UTF-8 controls and paired .NET 11 Kestrel and direct
measurements with 64, 128 and 256 MiB managed heaps.


[#627](https://github.com/ChaseDRedmon/System.Text.Xml/issues/627) has two separate memory costs.
The streaming decoder converts the requested charset into UTF-8. Then the asynchronous binder has
to construct model values from XML tokens that can span multiple input segments.

The [encoding baseline](../encoding/README.md) introduced `XmlTranscodingReadStream` in #634.
Core Stream and PipeReader reads, HTTP content reads and enumeration (#636), and the ASP.NET
Core input formatter (#640) use that decoder. It retains decoder state over short reads and split
UTF-16 scalars, applies strict fallback, and handles the applicable BOM and declaration rules.
ASCII blocks of Latin-1, Windows-1252 and US-ASCII can bypass conversion.
The [transport traces](../mvc/README.md) still showed large transient arrays when a long text
token crossed input segments. The common cause was in the binder after the decoder.

## What changed after #640

Before, the binder rented a contiguous buffer for a split token. Escaped values could also need
separate raw and expanded buffers. These pool operations can be invisible in warm managed-byte
counts. This patch changes the following paths.

1. Walk segment boundaries, bridging an incomplete UTF-8 scalar in up to four bytes.
   Normalize escaped text in fixed blocks up to 2 KiB each for input and output. Keep entity,
   CRLF and CDATA rules. Base64 retains its padding state across blocks.
2. When a complete text value ends immediately before the close tag, size the decoded string,
   then use `string.Create` to fill it directly. Count validated UTF-8 continuation bytes and
   four-byte leads with a vectorized loop and a scalar tail. Validation remains in the reader.
3. Keep interrupted text in cleared pool pages. A 4,096-character first page grows into
   32,768-unit pages. ASCII pages stay narrow until necessary. Only initialized contents are
   copied on promotion. The result string remains a real allocation.

The **decoder's staging space is bounded**. The whole deserialization is not constant-space.
The reader can retain input for a token. An interrupted value may need pages and a page
directory proportional to that value until its element ends. Models, returned strings, binary
values and enumerated items also need memory. This change removes the extra contiguous
document-sized rentals in the measured paths. It is no guarantee about every possible XML shape.

## Measurements

All runs used SDK 11.0.101 and .NET 10.0.8 or 11.0.1 on Linux with workstation GC, tiering
and dynamic PGO. The three comparisons have different baselines. Only the direct and pressure
runs isolate this patch from #640. CSVs contain both runtimes and both binding modes where
applicable. There is no aggregate claim of zero time, allocation or GC regression.

### Encoding controls

[Core](core.csv) compares `f11b2b4` with `2b54c18`. [HTTP](read.csv) compares the pooled
reader in #597 (`2700259`) with `2b54c18`. These repeat the [earlier protocol](../encoding/README.md)
with 997-byte source chunks, one CPU, five measured intervals and 4 KiB or 1 MiB inputs.
The old core has no matching async legacy declaration profile. Those rows and the decoder-only
controls have empty baseline cells.

| Warm decoder and its source, B/op | 4 KiB input | 1 MiB input |
| --- | ---: | ---: |
| UTF-8 source alone | 40 | 40 |
| US-ASCII | 152 | 152 |
| ISO-8859-1 | 208 | 208 |
| Windows-1252 | 216 | 216 |
| UTF-16 with BOM, UTF-16LE, UTF-16BE | 216 | 216 |

The decoder-only destination is a caller-owned 4 KiB buffer. Rows agree across both runtimes.
Full operations include their returned values.

- All 48 matched core rows allocated less, including all 16 UTF-8 rows. The UTF-8 savings
  ranged from 10,568 to 1,091,072 B/op. The 32 UTF-16 pairs saved 13,152 to 552,752 B/op.
- Across 32 HTTP UTF-8 pairs, 24 allocated less and eight known-length reads were unchanged.
  Across the 48 combined UTF-8 pairs, 46 median times were lower.
- All 48 non-UTF-8 enumeration pairs allocated less. In the .NET 11 chunked Latin-1 1 MiB case,
  allocations fell from 8,518,336 to 4,084,888 B/op. The first item arrived after reading 997
  bytes instead of 1,048,576. The first-item timing is separate from the full enumeration.
- **Non-UTF-8 HTTP objects** cost an extra 672–1,195 B/op in all 144 matched rows. Median
  candidate/base time ratios across rows were 1.68 for known length, 2.14 for chunked and
  2.29 for bounded chunked. A pooled whole-document array can be cheap to reuse. Streaming
  avoids that array but adds incremental transport and binding work. The decoder-only result
  does not cancel this cost.

### Direct segmented reads with longer warmup

The probe verifies each decoded value. The first segment ends inside a supplementary scalar,
then segments are 997 bytes. Text begins with `β😀` and is padded with ASCII. The escaped
case adds an entity, a supplementary numeric reference and CRLF. Each timed process runs on
four logical CPUs. A separate process observes `ArrayPool` BufferRented events after verifying
a 131,072-element canary. Element counts and allocated bytes measure different things.

[Short run](final.csv) used 1,024 or 64 warmups per case. The two longer runs used 65,536
or 1,024, then five intervals of 16,384 or 256 reads. Each order measured 665,600 reads per
revision. [Base first](long-ab.csv) and [candidate first](long-ba.csv) both compare #640
against the same final commit. Medians below summarize the eight case ratios for each size
and shape across runtime, binder and execution order.

| Input | Median time ratio, candidate/base | Warm B/op | Largest rental in elements, base → candidate |
| --- | ---: | --- | ---: |
| Plain 4 KiB | 0.722 | Same | 4,096 → 1,024 |
| Escaped 4 KiB | 0.848 | Same | 4,096 → 1,024 |
| Plain 1 MiB | 0.780 | Lower | 1,048,576 → 1,024 |
| Escaped 1 MiB | 0.227 | Lower | 1,048,576 → 1,024 |

No large rental was observed in the eight instrumented reads per case on the candidate.
The 1 MiB base recorded eight such rentals for plain and 24 for escaped text. The warmed
allocation difference was only 28–65 B/op on those large inputs. The full-size result string
dominates. Thirty of 32 measured elapsed times fell. The .NET 11 plain generated 1 MiB and
plain reflection 4 KiB cases regressed in base-first order and improved in reverse order.
There is no stable speedup to report for those two. Full collections increased on the 1 MiB
cases, for example from 320 to 427 per 1,280 generated .NET 11 plain reads in base-first order.

### One CPU and a 64 MiB managed heap limit

[Pressure run](pressure-f.csv) uses 128 processes with verified workstation GC, processor count
and heap limit. Trial order alternates AB, BA, AB, BA. Each process warms on 512 small inputs,
records its first large input separately, runs 256 more large operations, then measures five
intervals of 256. Kestrel calls include the client in process. The limit covers the managed
heap, not the container or process RSS. Committed memory is the median of per-process medians of
last-GC snapshots. It is neither peak memory nor a measure of the live model.
Collections and pause time cover 5,120 measured requests per side of each pair.

| .NET 11 generated, 1 MiB | First large B | Warm B/op | Time µs/op | Gen 2 | GC pause µs/op | Committed B |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Plain base | 5,246,456 | 2,098,220 | 528.7 | 568 | 33.06 | 38,440,960 |
| Plain final | 2,097,552 | 2,098,092 | 496.6 | 492 | 29.82 | 34,084,864 |
| Escaped base | 7,343,632 | 2,098,580 | 2,238.9 | 885 | 39.93 | 24,659,968 |
| Escaped final | 2,097,528 | 2,098,130 | 673.8 | 537 | 33.09 | 37,242,880 |
| Interrupted base | 5,246,768 | 2,098,025 | 429.6 | 489 | 26.43 | 37,292,032 |
| Interrupted final | 3,148,920 | 2,098,120 | 559.3 | 518 | 34.35 | 40,847,360 |
| Kestrel base | 6,376,548 | 2,113,460 | 1,558.0 | 914 | 36.96 | 32,854,016 |
| Kestrel final | 3,637,684 | 2,113,574 | 1,552.7 | 1,321 | 50.72 | 19,918,848 |

First-large allocation fell in all 16 pairs. A comment before the end tag forces the
interrupted path. It retains pages and can be slower. Across the four Kestrel pairs,
committed snapshots fell but Gen 2 collections and pause time rose. Even with nearly flat
warm B/op, a reduction in large pooled buffers does not guarantee less garbage collection.

[.NET 11 allocation trace summary](profile-f.csv) repeats the [MVC diagnostic](../mvc/README.md).
Each untraced case measures 480 requests. Separate traces lost zero events per the receiver.
The base Kestrel samples include a large segment join in each mode and the new samples include
none. Allocation ticks are sampled. The string column counts only stacks containing
`FrameTextBuffer.Extract`. Direct materialization can move a final string outside that filter.

### Intermediate experiments and reproduction

The included JSON files each map relative paths to the original UTF-8 logs and manifests.
They exclude compiled binaries and raw EventPipe streams. Detailed tab-separated trace exports,
assembly and capture digests, and process samples are retained. Run `python3 -I -B verify.py`
from this directory with Python 3.11+ and GNU patch. It rebuilds both probe variants in temporary
directories, verifies source and sample manifests, checks commit pairing and process order, and
recomputes all 18 CSVs using the same analyzers as the runs. It does not require the original machine.

| Candidate | Change | Evidence |
| --- | --- | --- |
| `247752e` | Bounded normalization and split scalar handling | [Direct](bounded.csv) |
| `201fbc0` | Fill complete output strings directly | [Direct](direct.csv), [MVC](profile-c.csv) |
| `e24b160` | Compact interrupted ASCII pages | [Direct](compact.csv), [MVC](profile-d.csv), [pressure](pressure-d.csv) |
| `d1624d2` | Count complete UTF-8 ranges | [Multilingual AB](mixed-e-ab.csv), [BA](mixed-e-ba.csv) |
| `2b54c18` | Vectorized validated-byte counts | [Multilingual AB](mixed-f-ab.csv), [BA](mixed-f-ba.csv), final runs above |

Multilingual probes replace most padding with repeated French, Japanese, Korean, Greek and
supplementary characters. Both variants use `e24b160` as base. All 32 time comparisons improved
for the vectorized change in these two orders. These inputs exercise a different text distribution
from the ASCII-heavy direct runs.

For new runs, use clean checkouts, distinct external output directories, and the same CPUs for
each side. Here `base` is #640 (`00b42f1`), `candidate` is `2b54c18`, and `out` is new.
The probes need Linux, the SDK and runtimes above, and `taskset`. Run from this directory.

```bash
mkdir "$out"
python3 -I -B verify.py long "$out/long"
mkdir "$out/ab" "$out/ba"
bash "$out/long/run.sh" "$base" "$out/ab/base" 2-5 base
bash "$out/long/run.sh" "$candidate" "$out/ab/candidate" 2-5 candidate
bash "$out/long/run.sh" "$candidate" "$out/ba/candidate" 2-5 candidate
bash "$out/long/run.sh" "$base" "$out/ba/base" 2-5 base
python3 -I -B "$out/long/report.py" "$out/ab"
python3 -I -B "$out/long/report.py" "$out/ba"
bash pressure.sh "$base" "$candidate" "$out/pressure" 2
python3 -I -B pressure.py "$out/pressure"
bash ../mvc/diagnose.sh "$base" "$candidate" "$out/profile" 2-5
python3 -I -B ../mvc/profile.py "$out/profile"
```

Use the unmodified `run.sh` and `report.py` here for the shorter paired run, or
`python3 -I -B verify.py mixed "$out/mixed"` for the multilingual source. Repeat
`../encoding/pair.sh` and `../encoding/summary.py` with `core` or `read`, the relevant
earlier baseline above, the final candidate and CPU 2 as in the encoding guide.
The focused final regression included 6,228 passing checks across core, HTTP and MVC in
Debug and Release on both frameworks, followed by separate builds.

## Follow-up for final text with trailing markup

A comment or processing instruction can come between the final text and the closing
tag. See [XML 1.0 comments](https://www.w3.org/TR/xml/#sec-comments) and
[processing instructions](https://www.w3.org/TR/xml/#sec-pi).
On the first text token of at least 4,096 bytes the binder can now look up to 512
already available bytes ahead for this pattern. A separate cursor does this without
requesting more data or skipping validation. The XML reader still processes the
original markup and checks quotas. Additional text, CDATA, or an incomplete suffix
keeps the incremental path.

[Pressure results](pressure-tail.csv) and [inputs](pressure-tail.json) compare
`60ebf6599c8205aaee908c49e53b952fdbfd59bf` (#644) with
`a45912ef3d61b1928762cb85e74afcbc296af79a` using the same `pressure.sh` and
`pressure.py` commands above. The `partial` workload puts `<!--end-->` immediately
before the end tag of a 1 MiB value. Each side has four processes per row, 5,120
measured warm operations, one logical CPU and a 64 MiB managed heap limit.

| Runtime | Binder | First large read, B | Warm B/op | Warm µs/op | Gen 2 count | GC pause µs/op |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| 10.0.8 | Reflection | 3,148,928 → 2,097,616 | 2,098,170 → 2,098,066 | 708.5 → 593.0 | 542 → 501 | 29.1 → 33.3 |
| 10.0.8 | Generated | 3,148,928 → 2,097,616 | 2,098,139 → 2,098,074 | 668.0 → 569.3 | 527 → 499 | 29.9 → 34.9 |
| 11.0.1 | Reflection | 3,148,920 → 2,097,608 | 2,098,098 → 2,098,051 | 567.0 → 477.8 | 500 → 474 | 32.2 → 28.0 |
| 11.0.1 | Generated | 3,149,928 → 2,097,608 | 2,098,125 → 2,098,062 | 560.0 → 450.5 | 499 → 486 | 34.2 → 26.8 |

The first large read avoids about 1 MiB of page rentals. Warm allocation ranges
overlap in each pair. On .NET 10 the measured GC pause time increased despite
the decrease in Gen 2 collections. The plain, escaped and Kestrel controls do
not contain this suffix. Their variation is in the same CSV. For example,
.NET 11 generated Kestrel Gen 2 counts rose from 1,265 to 1,347 and warm time
from 1,442 to 1,588 µs/op. See the [separate GC trace study](gc/README.md)
for why Gen 2 counts rose in the earlier #640 to #644 Kestrel comparison.

The follow-up passed 6,312 focused checks for core, HTTP and MVC across both
configurations and runtimes, then four separate builds. Run `python3 -I -B verify.py`
here to recalculate all 18 reports. The GC trace study has its own replay command.
