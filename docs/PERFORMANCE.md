# Performance probes

## Post-#450 & `XmlByteReader` optimization update (`#450` / `#5`)

**Environment:** SDK `10.0.300`, runtime `.NET 10.0.8 (10.0.8, 10.0.826.23019)` `X64 RyuJIT x86-64-v3`, Concurrent Workstation GC, Linux CachyOS, AMD Ryzen 9 5900X (`12 cores / 24 logical`), sequential CPU 2 affinity (`taskset -c 2`), `DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1`, BDN `--job short`.

### 1. Fast-path write scalar expansion (`#450`, PR `#451`, `62d9976`)

Expanding `FastUtf8Buffer.WriteFormat` and `XmlSerializerGenerator.IsWriteSupportedScalar` to cover `long`, `float`, `decimal`, `DateTime`, `DateTimeOffset`, `TimeSpan`, and `Guid` moved `NestedBench.GeneratedDefaultWrite` (`Order`, which contains `decimal Total` and `DateTime CreatedAt`) off the reflection/metadata fallback onto the one-pass UTF-8 fast path:

| Benchmark (`NestedBench`) | `507f78d` (pre-`#450`) | Post-`#450` (`--job short`) | Same-run `NativeWrite` | Ratio vs Native |
| --- | ---: | ---: | ---: | ---: |
| `GeneratedDefaultWrite(Items=3)` | metadata fallback | **`0.906 µs` / `3.38 KB`** | `4.861 µs` / `8.98 KB` | `0.24×` time, `0.38×` alloc |
| `GeneratedDefaultWrite(Items=10)` | `92.7–133.9 µs` | **`4.007 µs` / `5.98 KB`** | `11.180 µs` / `10.01 KB` | `0.39×` time, `0.60×` alloc |
| `GeneratedDefaultWrite(Items=256)` | `3,275 µs` / `176.8 KB` | **`37.7–73.4 µs` / `101.31 KB`** | `152.9–206.8 µs` / `77.31 KB` | `0.36–0.40×` time, `1.31×` alloc |
| `GeneratedDefaultWrite(Items=32768)` | metadata fallback | **`8.22–8.68 ms` / `12.81 MB`** | `11.65–27.45 ms` / `11.01 MB` | `0.37–0.71×` time, `1.16×` alloc |

*(Note: `SerializerBench<T>.GeneratedDefaultWrite` writes to a fresh `MemoryStream`, so `Items=256` reflects `~81.5 KB` `MemoryStream` growth plus the `19.8 KB` `TrySerialize` byte buffer; a future `IBufferWriter<byte>` / `Stream` `TrySerialize` overload can eliminate the intermediate `byte[]`.)*

### 2. `XmlByteReader` reflection-read allocation fix (`#5`)

Eliminating per-element scratch collection allocations, converting `ElementFrame`/`AttributeInfo` to `readonly record struct`, atomizing element/attribute names directly from UTF-8 (`ReaderAtomTable.AddUtf8`), matching end tags without decoding, using pairwise duplicate checks for `<= 8` attributes, and replacing multi-pass `StringBuilder`/per-entity `Substring` unescaping with single-pass stack/pooled UTF-8 decoding (also fixing astral character-reference corruption) resolved all three `507f78d` reflection-read allocation regressions and improved well below the pre-`XmlByteReader` `a6f8eca` baseline:

| Benchmark (`ReflectionRead`) | `a6f8eca` (pre-byte-reader) | `507f78d` (regressed) | Post-`XmlByteReader` fix | Delta vs `507f78d` | Same-run Native alloc |
| --- | ---: | ---: | ---: | ---: | ---: |
| `FlatBench.ReflectionRead` | `13,760 B` | `8,272 B` | **`5,792 B`** (`3.35 µs` median) | **`-30.0%`** (`-57.9%` vs `a6f8eca`) | `4,377 B` (`1.32×`) |
| `NestedBench.ReflectionRead(Items=10)` | — | — | **`14.10 KB`** (`27.23 µs` vs Native `33.06 µs`) | faster than Native | `10.41 KB` (`1.35×`) |
| `NestedBench.ReflectionRead(Items=256)` | `351,720 B` | `942,432 B` (`15.25×` Native) | **`175.95 KB`** (`180,173 B`) | **`-80.9%`** (`-48.8%` vs `a6f8eca`) | `60.34 KB` (`2.92×`) |
| `LongTextBench.ReflectionRead(Plain)` | `~77 KB` | `~53 KB` | **`53.17 KB`** (`32.03 µs` vs Native `60.27 µs`) | `0.53×` time, `0.59×` alloc vs Native | `90.64 KB` (`0.59×`) |
| `LongTextBench.ReflectionRead(Escaped)` | `257,352 B` | `932,904 B` | **`70.26 KB`** (`71,946 B`) | **`-92.3%`** (`-72.0%` vs `a6f8eca`) | `82.18 KB` (`0.85×`) |
| `LongTextBench.ReflectionRead(Unicode)` | `~85 KB` | `~60 KB` | **`60.43 KB`** | `0.65×` alloc vs Native | `93.05 KB` (`0.65×`) |
| `DictionaryBench.ReflectionRead(256)` | `465,752 B` | `778,528 B` | **`104.33 KB`** (`106,834 B`) | **`-86.3%`** (`-77.1%` vs `a6f8eca`) | non-comparable |
| `DictionaryBench.ReflectionRead(4096)` | `7,292,020 B` | `12,458,556 B` | **`1,670.61 KB`** (`1,710,705 B`) | **`-86.3%`** (`-76.5%` vs `a6f8eca`) | non-comparable |

## Post-R1/R2 verified baseline (`507f78d`, #160 / #285)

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

**Derived 117-row CSV:** [p4-r2-post-optimization-summary.csv](evidence/p4-r2-post-optimization-summary.csv) (SHA-256 `0759e3a9884ac824e1c70632c7ce147d8c7c585c0ecac2497cb9aeacdd36e28f`).

It records exact commit, SDK/runtime/OS/CPU/affinity, `core_sha256`, `mean_ns`, `median_ns`, `error_ns`, `sample_sd_ns`, `retained_n`, 99.9% CI, `managed_B_per_op`, `Gen0/1/2` per 1,000 ops, `documents_per_second`, `MiB_per_second`, comparator identity (`comparison_kind`, `comparison_case`), and latency/allocation ratios across 9 representative families (`NamespaceTokenBench`, `SuspendedTokenWriteBench`, `SuspendedTokenReadBench`, `ScalarRootBench`, `FlatBench`, `NestedBench` `Items=10,256`, `LongTextBench`, `DictionaryBench`, `DefaultNamespaceBench`).

> **Important methodological note (`--job short` vs `DefaultJob`):** BDN `ShortRun` (`IterationCount=3, WarmupCount=3`) finishes before TieredPGO/Tier1 JIT reaches steady state on sub-millisecond methods and yields wide `N=3` 99.9% confidence intervals. Even unchanged `NativeRead` controls measure ~`2–3×` slower here than in the `DefaultJob` `a6f8eca` campaign (while longer-running `NamespaceTokenBench.NativeWrite(40000/100000)` matches within `1–2%`). Use managed `B/op` (allocation deltas are clock/JIT-count invariant) and same-run Native ratios directly; do **not** compare `ShortRun` latencies directly against `DefaultJob` latencies in [P4-FINAL](PERFORMANCE-P4-FINAL.md) as a cross-revision timing delta.

Key post-R1/R2 verified outcomes on `507f78d`:

1. **Source generator & one-pass fast path (`#409–#416`, PR `#441`):** `GeneratedDefault` on eligible flat, scalar, plain/escaped/Unicode long-text, and nested read contracts now outperforms both native `XmlSerializer` and reflection/metadata routes by large margins:
   - `FlatBench`: `GeneratedDefaultRead` `0.350 µs / 1,088 B` (`0.070×` Native time, `0.245×` Native alloc, `2,853,832 docs/s`, `187.79 MiB/s`; allocation `-12,736 B` vs `a6f8eca`). `GeneratedDefaultWrite` `0.137 µs / 928 B` (`0.102×` Native time, `0.112×` Native alloc, `7,295,865 docs/s`, `480.09 MiB/s`).
   - `NestedBench`: `GeneratedDefaultRead` runs `14.957 µs / 4,592 B` at `Items=10` (`0.459×` Native time, `0.431×` Native alloc) and `73.466 µs / 120,816 B` at `Items=256` (`0.149×` Native time, `257.21 MiB/s`; allocation `-230,968 B` vs `a6f8eca`).
   - `LongTextBench`: `GeneratedDefaultRead` Plain `1.659 µs / 20,824 B` (`0.027×` Native time, `0.224×` Native alloc, `5,774.30 MiB/s`), Escaped `175.901 µs / 155,912 B` (`0.828×` Native time), Unicode `92.929 µs / 20,824 B` (`0.219×` Native alloc). `GeneratedDefaultWrite` drops allocations `64–78%` vs `a6f8eca` (`10,776 / 28,272 / 18,272 B`).
2. **XML 1.0 reader, DTD budgets, & stream bulk decoding (`#417–#423`, PR `#440`) and `XmlByteReader` span reflection path (PR `#288`/`#284`):**
   - Small/flat `ReflectionRead` allocations dropped significantly vs `a6f8eca`: `FlatBench.ReflectionRead` `13,760 → 8,272 B` (`-39.9%`), `DefaultNamespaceBench.ReflectionRead` `14,888 → 9,624 B` (`-35.4%`), `ScalarRootBench.PublicRead` `12,272 → 4,936 B` (`-59.8%`), `LongTextBench.ReflectionRead(Plain/Unicode)` `-23,864 / -24,696 B`.
   - Tradeoffs/residuals on larger reflection/metadata graphs: `NestedBench.ReflectionRead(256)` increased from `351,720 → 942,432 B` (`15.252×` Native alloc), `LongTextBench.ReflectionRead(Escaped)` `257,352 → 932,904 B`, and `DictionaryBench` reads (`256/4096` entries) increased from `465,752 / 7,292,020 B` to `778,528 / 12,458,556 B`.
3. **UTF-8 token reader/writer conformance, quotas, & optimizations (`#424–#429`, PR `#442`; PR `#277` `#263–#272, #274`; `#430–#434`, PR `#443`):**
   - `NamespaceTokenBench` span/sequence/stream reads reduced allocations by `~15–17%` at `160–100,000` items (e.g., `PublicStreamRead(100,000)`: `86,188,792 → 74,990,432 B`, `1.041×` Native `72,009,509 B`; `PublicSpanRead(100,000)`: `71,979,496 → 60,781,635 B`). `PublicStreamWrite` saves `3,424 B` across all sizes.
   - `SuspendedTokenReadBench` (`160` items, `17,317 B`, `963` events, synthetic 1-suspension async): `PublicRead` achieves `1.001×` Native latency (`670.280 µs` vs `669.738 µs`) at `0.330×` Native allocations (`132,040 B` vs `400,530 B`). `SuspendedTokenWriteBench.PublicWrite`: `397.205 µs / 20,208 B` (`1.873×` time, `0.237×` alloc vs Native `212.040 µs / 85,280 B`).
   - Quick `--tokens` probe (`equivalent-utf8-token-probe-v1`): `tiny` (2 items, `209 B`) `public write` `650.73 ns / 1,600 B` vs `native write` `896.02 ns / 8,056 B`, `public read` `1,765.83 ns / 3,512 B` vs `native read` `1,804.94 ns / 4,671.2 B`; `medium` (160 items, `15,693 B`) write `35.47 µs / 49,480 B` vs native `28.43 µs / 66,336 B`, read `94.72 µs / 89,304 B` vs native `83.50 µs / 102,112 B`; `large` (10,000 items, `980,013 B`) write `2.686 ms / 3,078,328 B` vs native `2.931 ms / 4,127,128 B`, read `6.528 ms / 5,451,240 B` vs native `6.295 ms / 5,476,320 B`.
   - Incremental `--token-peak` (`wait4 ru_maxrss KiB`, 3 rotated children per size/route): `40,000` items (`4,320,037 B`) median `61,088 KiB` (`[61024, 61088, 61412]`) vs Native `61,004 KiB` (`[60964, 61004, 61024]`); `100,000` items (`10,800,037 B`) median `61,108 KiB` (`[60876, 61108, 61236]`) vs Native `61,056 KiB` (`[61028, 61056, 61140]`). Memory stays constant (~`61 MiB` total process RSS) across the 2.5× payload jump.
   - Explicit noncomparables retained in CSV: `DictionaryBench` (`native-not-comparable`, no native `IDictionary` support; reflection/default/metadata write at 4,096 entries allocates `1,387,031–1,387,095 B`, `-360 KB` vs `a6f8eca`), `NamespaceTokenBench.PublicSpanRead`/`PublicSequenceRead` (`public-span (no native push peer)`), `NamespaceTokenBench.PublicStreamWrite` (`native-sync-owned-write (public stream async completed)`), and `SuspendedToken*Bench` (`native-synthetic-async`).
4. **Process-fresh cold probes (`--cold-flat`, `--cold-nested`):**
   - `--cold-flat` (40 fresh processes, 5 launches/route, medians `[min–max]`): `default-read` **`9.857 ms / 3,760 B`** (`[9.795–10.042]`) and `default-write` **`9.109 ms / 2,840 B`** (`[9.063–9.243]`) — both ~`2.9–3.0×` faster and `81–111×` lower calling-thread allocations than Native (`28.366 ms / 307,168 B` read, `26.992 ms / 316,720 B` write), and sharply down from `a6f8eca` (`87.469 ms / 37,048 B` and `27.556 ms / 13,256 B`). `metadata-read` `28.361 ms / 24,440 B`, `metadata-write` `30.787 ms / 16,512 B`, `reflection-read` `36.876 ms / 62,856 B`, `reflection-write` `40.008 ms / 54,928 B`.
   - `--cold-nested` (48 fresh processes, 3 launches/size/route): at `Items=10`, `default-read` **`10.975 ms / 6,536 B`** vs Native `33.476 ms / 532,904 B` (`metadata-read` `30.441 ms / 79,552 B`, `reflection-read` `38.388 ms / 170,864 B`); writes remain metadata-driven (`default-write` `33.669 ms / 39,728 B`, `metadata-write` `33.060 ms / 39,152 B`, `reflection-write` `41.153 ms / 128,864 B` vs Native `27.669 ms / 538,368 B`). At `Items=256`, `default-read` **`11.636 ms / 122,664 B`** vs Native `33.263 ms / 581,464 B`; `default-write` `35.857 ms / 212,728 B` vs Native `27.495 ms / 612,560 B`.
5. **Reflection & metadata write evaluation (`#285`):**
   - `--write-cost` (`524,288` iterations/batch, `111 B` wire): `generated metadata string API` **`1,864.22 ns / 4,152.0 B`** vs `hand-written fixed-model writer` (`BCL XmlWriter`) **`746.13 ns / 14,584.0 B`** (`2.50×` latency, `0.28×` alloc).
   - `--generated-write-cost`: `generated metadata string API` **`1,879.26 ns / 4,152.0 B`** vs `build-time generated direct writer` **`739.44 ns / 14,584.0 B`** (`2.54×` latency, `0.28×` alloc).
   - `XmlSerializer` / `FifthEditionXmlWriter` (`CoreXmlWriterSettings`) carries no redundant BCL `XmlWriterSettings.Clone()` allocation on the current write path (matching `#285` findings on `.NET 10.0.8`), alongside the R1 `#429` (`Utf8XmlWriter`/`Utf8XmlNamespaceScope` allocations and quotas) and `#434` (serializer allocation bottleneck) improvements.
   - In BDN, `FlatBench.GeneratedDefaultWrite` (`0.137 µs / 928 B`) proves direct generated UTF-8 writers eliminate metadata dispatch overhead on eligible flat models, and `DefaultNamespaceBench.GeneratedDefaultWrite` (`8.268 µs / 2,696 B`, generated `SerializeHandler` with `namespaceMode: true` scope overhead) outperforms `DefaultNamespaceBench.ReflectionWrite` / `GeneratedMetadataWrite` (`12.675–13.062 µs / 4,176–4,240 B`, metadata/object-writer bound). By contrast, `FlatBench.ReflectionWrite` (`13.810 µs / 3,144 B`), `FlatBench.GeneratedMetadataWrite` (`13.788 µs / 3,208 B`), and `NestedBench` writes (`92.7–133.9 µs` at `Items=10`, `3,275–3,356 µs` and `176 KB` at `Items=256`, `~16×` Native latency) remain metadata/object-writer bound. `#285` remains open for generalized reflection/metadata and nested write optimization, coordinated with the `#279` direct-handler handoff.

## Regression acceptance budgets & variance/repeat policy (#160)

### Gate separation: CI preflight vs. controlled Release benchmarks

- **Ordinary CI preflight gate (every PR, Debug & Release):** Executes `--verify-only`, `--verify-generated-utf8`, `--bdn-verify` (58/58), `--cold-flat-verify` (8/8), `--cold-nested-verify` (16/16), `--nested-retention-verify` (8/8), and `--token-peak-verify` (4/4). Verifies literal-byte/string, typed-value, ordered-event oracles, and loaded-Core identity. **No timing gate in shared/virtualized CI.**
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
3. **Exception authority:** Intentional latency-for-allocation or conformance-for-speed tradeoffs (such as `#424–#434` compliance guards) require a predeclared written rationale, matched before/after receipt archive, owner approval, and explicit baseline re-pin—never silent threshold relaxation.
4. **`.NET 11` runtime-async coordination:** Cross-runtime `.NET 11` runtime-async evaluations remain coordinated with deferred **P7 (`#130`/`#138`)** and are out of scope for the current `.NET 10.0.8` (`SDK 10.0.300`) baseline gates.

## Durable BenchmarkDotNet harness (#156/#158/#160)

See [the benchmark program documentation](../benchmarks/System.Text.Xml.Benchmarks/README.md#benchmarkdotnet-comparable-public-serializer-operations-p4)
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
[document/byte throughput and optional compiler/runtime capture](../benchmarks/System.Text.Xml.Benchmarks/README.md#compiler-and-runtime-capture-156).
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

Raw private evidence: `/var/tmp/stx-p4-bdn-provenance01-evidence/receipt.md`.
This is a bounded configured-profile observation, not a historical speedup,
cryptographic attestation, per-method JIT proof or controlled regression budget.
The same harness can opt into exact-version
local Core and SourceGeneration packages using the [package-consumer mode](../benchmarks/System.Text.Xml.Benchmarks/README.md#package-consumer-benchmark-mode-158);
actual child package/PE/analyzer provenance is required for package-consumer measurements.
The separate process-fresh Flat and Nested10/256 probes cover selected initialization
plus one first public operation per child, excluding runtime startup; see the
[cold-flat](../benchmarks/System.Text.Xml.Benchmarks/README.md#process-fresh-flat-first-operation-probe-158)
and [cold-nested documentation](../benchmarks/System.Text.Xml.Benchmarks/README.md#process-fresh-nested-first-operation-probe-158).
The separate [incremental token read peak-memory probe](../benchmarks/System.Text.Xml.Benchmarks/TOKENS.md#incremental-token-read-process-peak-memory-157)
uses full event validation without a materialized result array, and direct Linux
child resident high-water observations for both multi-MiB sizes. The current
12-child actual measurements are reported in the [final local campaign](PERFORMANCE-P4-FINAL.md#incremental-process-lifetime-rss-157),
not managed heap peaks or controlled release budgets.
A separate bounded [Nested32768 post-full-GC observation](../benchmarks/System.Text.Xml.Benchmarks/README.md#managed-retention-observations-158)
checks sampled weak identities, not whole-graph retention or peak memory. Broader cold, incremental/raw and peak-memory
coverage, real transport/backpressure, expanded model/profile and repeatable-hardware regression policies remain open; this
harness is not a library-wide performance acceptance or a controlled release baseline.

See the [accepted per-revision P4 measurement snapshot through PR322](PERFORMANCE-P4-PR322.md),
[supplement through PR327](PERFORMANCE-P4-PR327.md), [supplement through PR338](PERFORMANCE-P4-PR338.md),
and [supplement through PR344](PERFORMANCE-P4-PR344.md) for individual matched results, raw evidence pointers, native controls, carrier/package
baselines, held experiments, and the remaining controlled regression-gate work.
The [final local measured campaign](PERFORMANCE-P4-FINAL.md) adds the complete
361-case warm numeric summary, current cold/retention and incremental RSS evidence,
private asynchronous allocation/RSS witness, and terminal optimization dispositions.
It is revision-qualified descriptive evidence, not controlled release acceptance.

## Historical equivalent-XML string benchmark correctness foundation (#5)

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
Full allocation medians and raw sample metadata are recorded in the
[evidence summary](evidence/equivalent-benchmark-summary.json); raw local JSON remains ignored.

Three real benchmark verify attempts exited134 before measurement and remain preserved:
(1) negative self-check assumed valid controls, masking an actual mismatch; (2) corrected preflight
revealed empty-tag byte inequality; (3) bare XNode.DeepEquals also distinguished null versus empty
content. Verified .NET10 XContainer source explains that last distinction; explicit comparison-only
normalization fixes it. Final self-check rejects changed Id/order/model fields, exact-wire tampering,
measurement before all preflights, and incorrect median. Final verify and smoke run exit0; six
intentional invalid-CLI probes exit134. All2016 unfiltered tests pass; separate Release build0/0.
See verification checkpoint38. No core/project/dependency/test-source change or #5 completion claim.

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

- Closed/delivered foundation & finite measurements: `#156` durable harness, `#157`/`#158`/`#159` finite token/object/profiling witnesses, `#409–#416` generated one-pass fast path (`FlatBench`, `NestedBench`, `LongTextBench` `GeneratedDefault`), `#263–#274` / `#424–#429` UTF-8 token optimizations, and `#284` (`XmlByteReader` span reflection reader).
- Open under `#160` / `#5`: automated dedicated-hardware `DefaultJob` CI runner integration and historical `DictionaryBench`/`NestedBench` metadata allocation reduction (`#285` generalized reflection/metadata & nested write optimization).
- Coordinated with deferred **P7 (`#130`/`#138`)**: `.NET 11` runtime-async evaluations, true physical async transport/backpressure benchmarks, and NativeAOT publish-and-run throughput baselines.
