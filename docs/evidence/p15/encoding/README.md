# XML transport allocation investigation
For the follow-up on large split XML text values and the 64 MiB managed heap limit, see the [segmented read experiments](../segments/README.md).

These experiments isolate the decoder, object binding, and scalar enumeration in #611, #613 and #627. The measured inputs are synthetic. No network timing, patient data or deployment capacity estimates enter these numbers. The [HTTP contract](../../../../src/System.Net.Http.Xml/README.md) covers charset priority, strict failures and early results. See [RFC 7303 §3.2](https://www.rfc-editor.org/rfc/rfc7303.html#section-3.2) and [XML 1.0 §4.3.3](https://www.w3.org/TR/xml/#charencoding).

## What changed

| Paired results | Before | After | Question |
|---|---|---|---|
| [Core decoder](data/core/summary.csv) | `f11b2b4` | `de6ebc8` | Does sharing the streaming decoder change Stream or PipeReader allocation? |
| [First HTTP implementation](data/read/summary.csv) | `2700259` (#597) | `19f532d` | What does replacing whole-document char staging with incremental binding cost? |
| [HTTP text buffering](data/read-final/summary.csv) | `2700259` | `9c5af71` | Can we avoid temporary strings and oversized text accumulators? |
| [Core text buffering](data/core-parser/summary.csv) | `f11b2b4` | `9c5af71` | Does the same parser change help outside HTTP? |
| [Final HTTP](data/read-pooled/summary.csv) | `2700259` | `aad2470` | What remains when readers reuse small workspaces? |
| [Final core](data/core-pooled/summary.csv) | `f11b2b4` | `aad2470` | Check both core entry points again. |

### .NET 11.0.1 examples

Medians of five intervals. Bytes include the returned model or enumerated items. Times are microseconds per operation, rounded. In these examples the content is 1 MiB before any BOM.

| Path | Managed B/op before | Managed B/op after | µs before | µs after |
|---|---:|---:|---:|---:|
| Core Stream, UTF-16BE, generated | 1,639,952 | 1,087,200 | 4,589 | 4,369 |
| HTTP chunked UTF-8, generated | 6,778,024 | 2,155,992 | 2,979 | 2,465 |
| HTTP chunked Latin-1, generated | 2,159,624 | 2,160,432 | 1,469 | 2,643 |
| HTTP chunked Latin-1, generated, uniform items | 2,135,016 | 2,135,824 | 1,019 | 2,937 |
| HTTP chunked Latin-1, scalar enumeration | 8,518,336 | 4,083,813 | 177,596 | 9,034 |

- All 48 paired core cases allocated less. Legacy declarations were unsupported in the old async profile and have candidate-only measurements. Of 32 HTTP UTF-8 controls, 24 allocated less and 8 known-length object cases were unchanged. The median elapsed ratio across the eight known-length UTF-8 object cases was 1.007. Timing noise precludes a claim of identical throughput.
- All 48 non-UTF-8 enumeration cases allocated less. The chunked Latin-1 example yielded after 997 bytes instead of waiting for 1,048,576. Time to first item fell from 278 to 22 µs. Malformed trailing input can now fail a later iteration. Consume to EOF before accepting a complete message.
- **Cost of incremental object binding.** All 144 non-UTF-8 HTTP object cases allocated slightly more than #597, a median 808 B/op (range 672–1,389). The generated chunked Latin-1 4 KiB case went from 9,272 to 10,080 B/op. The corresponding 1 MiB case had the same 808-byte increase. Median elapsed ratios were 1.67× for known lengths, 2.13× for chunked and 2.40× for uniform chunked. The old bulk path could reuse a rented document-sized char array. Allocation counters alone hide the length-dependent storage it had to acquire.
- The decoder-only check uses a caller-owned 4 KiB destination. Warmed non-UTF-8 adapters and their source used 152–216 B/op at both document sizes. UTF-8 uses the source directly. The adapter bounds staging with pooled chunks and an ASCII fast path for single-byte inputs. Cold rentals, retained pool capacity, unfinished tokens, scalar text, union replay and output objects are separate costs. The parser keeps one small cleared workspace per returning thread at most and discards oversized ones.

### Where the large allocations came from

For chunked generated Latin-1 on .NET 11, the first implementation allocated 6,787,704 B/op. The [allocation samples](data/read/traces/frames.csv) include 20 large `Char[]` objects at `StreamingDeserializer.ExtractFrameText` (maximum 1,506,152 bytes) alongside 20 large strings there. They also show 186 char-array ticks and 166 StringBuilder ticks at `HandleTextToken`. A large trailing item was split, decoded into temporary strings, appended to a builder and copied out. Reducing the builder's capacity could allocate another large backing array. Returning the large string is part of the contract.

The reader now decodes split text into pooled character pages, joins it once, and directly reuses a single complete text chunk. Buffered printable ASCII characters are scanned in batches in async scalar reads. The text change took the same case to 2,163,496 B/op. Reusing frame and namespace storage removed another 3,064 B/op. Tests cover split scalar boundaries, quotas, cancellation and nested readers after a failed parse.

In the [final samples](data/read-pooled/traces/frames.csv), that path retained 20 large output string ticks at `FrameTextBuffer.Extract` and no large array ticks. The largest sampled char array in a matched candidate stack was 65,560 bytes. Across 98 final trace processes (42 baseline and 56 candidate), EventPipe reported 20,840 baseline and 15,711 candidate allocation ticks, zero lost events. Of the candidate ticks, 12,715 matched the stack filters in `ticks.py`. The only matched candidate objects of at least 85,000 bytes were strings in the long-item cases. No such objects appeared on matched stacks in the bounded or decoder-only cases. Tick counts sample allocation sites. They do not count all objects or establish a memory bound by themselves.

## Reproduction and limits

Use Linux with Python 3.11 or later, SDK 11.0.101, runtimes 10.0.8 and 11.0.1, and a free logical CPU (here CPU 2). Each row in the table above references two clean checkouts. Find the full revision and tree IDs in `data/<run>/{base,candidate}/identity.txt`. Use the matching pair via the two checkout variables below. Each output directory must be new. The scripts build a standalone probe externally against project references, compare the loaded library hashes with the build outputs and verify complete samples.

```bash
bash pair.sh read "$BASE_CHECKOUT" "$CANDIDATE_CHECKOUT" "$NEW_PAIR" 2
python3 -I -B summary.py read "$NEW_PAIR" "$NEW_PAIR/summary.csv"
bash trace.sh "$NEW_PAIR" "$NEW_TRACES" 2
python3 -I -B ticks.py "$NEW_PAIR" "$NEW_TRACES" "$NEW_PAIR/traces"
```

- For core use `core` in the first two commands. The trace commands require `dotnet-trace` and run separately from timing. The checked-in hashes identify the local EventPipe captures and parsed events. The repository includes the stack breakdown, counts and extraction code. The binary traces and build directories stay outside Git.
- Each case uses its own Release process on one logical processor with workstation GC and tiered PGO. The baseline and candidate share opt-in code-page registration because the older HTTP library requires it. Dedicated tests cover local provider lookup. Payloads are either known-length byte arrays or non-seekable streams returning up to 997 bytes. Inline async completion is mandatory because `GC.GetAllocatedBytesForCurrentThread` excludes other threads. This isolates allocations under warmed pools. It does not exercise socket suspension or sustained concurrent service load.
- Each HTTP read pair covers 19,600 measured baseline calls and 22,050 candidate calls. Each core pair covers 4,200 and 7,000. The initial and final calls verify decoded values or exact bytes. A further 12 warmups precede 5 × 32 calls at 4 KiB, 3 warmups precede 5 × 3 at 1 MiB. Process-wide collection counts are summed over these intervals. Peak working set is a process high-water mark including setup. These short probes prioritize allocation and first-item behavior. For whole-service numbers use the end-to-end benchmarks.
- `bounded-chunked` and core results use similarly sized items. `read-*` and `enumerate-*` deliberately include a large last item. The `size` field excludes the BOM and `wire_bytes` includes it. `decoder` bypasses binding and compares the decoded UTF-8 to expected bytes. Generated object rows pass the generated context and may use its metadata in the streaming binder.
- To verify the committed raw timing data without building, run `python3 -I -B summary.py read data/read-pooled "$NEW_FILE"` and compare the output byte-for-byte with `data/read-pooled/summary.csv`. The same procedure applies to each pair with the corresponding mode.

## HTTP writes and value-type attributes

Issue #628 replaces whole-document string staging in `XmlContent` for normal reflection and source-generated writes. [RFC 7303 section 3.3](https://www.rfc-editor.org/rfc/rfc7303.html#section-3.3) governs the BOM. The strict encoder writes bounded chunks and finalizes only when serialization succeeds. A late error can leave a prefix. The [HTTP contract](../../../../src/System.Net.Http.Xml/README.md) includes the handwritten string-only context exception. The bounded adapter does not put a size limit on user models, individual attributes, converter output or the serializer's pending tags.

All three pairs use `b070f45` (#596) as the baseline. Each phase covers 224 cases, 19,880 timed operations. The input model, expected encoded bytes and reusable destination stream are created outside the intervals. Each operation creates an `XmlContent`, copies it synchronously or asynchronously and checks length. The initial and final verification compare every byte. The 50-entry directory batch is 5 × 32 operations after 12 warmups. The 500-entry batch is 5 × 4 after 4 warmups. Both use the same synthetic fixture, including its existing ASCII content. Separate tests cover non-ASCII values, stateful encodings and split supplementary characters.

1. [First incremental writer](data/write-first/summary.csv), `6eadbf6`. The [sampled stacks](data/write-first/traces/frames.csv) show 190 Boolean and 178 decimal allocations on matched candidate paths. Most were getter boxes under `ReflectionFastWrite.WriteAttributes`. Their 24- and 32-byte objects explain the 25,200 B increase across 450 additional entries for a non-UTF-8 directory. The generated context supplies metadata on this stream path.
2. [Typed getters](data/write-typed/summary.csv), `b569cc8`. On JIT-capable runtimes a direct non-nullable scalar attribute getter can bind a typed writer once. The fast path checks the exact generated delegate shape. Custom computations, multicast delegates and unsupported shapes keep normal metadata dispatch. [Matched allocation samples](data/write-typed/traces/frames.csv) retained ten Boolean ticks, all in metadata discovery, and zero decimal ticks. These measurements do not establish AOT performance.
3. [Recheck after integrating #636](data/write-merged/summary.csv), `50abc70`. All 224 candidate allocation medians matched the typed-getter experiment. Non-UTF-8 writes used fewer managed bytes in all 192 comparisons. UTF-8 used fewer in eight and the same in 24. Across the 192 non-UTF-8 cases the sum of process Gen 2 collection deltas was 700 before and zero after. The sum includes different sizes and batch lengths.

### Representative .NET 11.0.1 writes

| Path | Encoding | Size | B/op before | B/op after | µs before | µs after |
|---|---|---|---:|---:|---:|---:|
| Async generated | ISO-8859-1 | 50 entries | 173,352 | 1,024 | 229 | 364 |
| Async generated | ISO-8859-1 | 500 entries | 1,724,344 | 1,024 | 2,227 | 3,526 |
| Async reflection | ISO-8859-1 | 500 entries | 1,752,368 | 784 | 3,473 | 4,437 |
| Sync generated | UTF-16BE | 500 entries | 1,724,168 | 1,008 | 4,112 | 4,755 |
| Async generated | ISO-8859-1 | 1 MiB list | 2,097,800 | 1,040 | 1,093 | 325 |

All 56 comparisons of 50 versus 500 entries had identical candidate allocations at both sizes for the same mode, encoding and runtime. This is a warm-pool result for those contracts. The cost varies with the workload. Across non-UTF-8 directory rows the median elapsed ratios were 1.58× for generated and 1.38× for reflection. Across the separate 4 KiB and 1 MiB list workloads they were 0.60× and 0.57× respectively.

The [second trace pass](data/write-typed/traces/counts.csv) includes all 500-entry combinations plus the 1 MiB Latin-1 list. There were 5,211 allocation ticks in 64 baseline processes, 3,609 in 64 candidate processes, and no lost events. Of those, 3,095 and 1,520 respectively matched the `XmlContent` stack filter. The baseline had 1,440 sampled large objects on these stacks. The candidate had zero and the largest sampled object on a matched stack was 32,792 bytes. The probe still preallocates an entire comparison buffer outside measured writes. Use `write` in place of `read` in the reproduction commands above.
