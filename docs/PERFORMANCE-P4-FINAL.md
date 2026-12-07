# P4 measured coverage — final local campaign

**Measured source:** `a6f8eca939c5f6ca8d59f772891ad80ed6b6247a`, tree `20ecd33344d5b7c7189c6805710635f434f85e09`. Shipping source tree `4ef81f3fa1372867cbc7db81c298f0365634f178` is identical to integrated main `77875227249403e10e3f4f35aef9b4d6be971803`. Both proposed final product optimizations were rejected; this campaign adds measurement coverage and correctness witnesses, not a new shipping performance gain. Measurements identify their actual revision; subsequent documentation-only qualification is separate. **Native-performance and controlled regression-budget acceptance remain open.**

## Reproduction and evidence

Release, BenchmarkDotNet 0.15.8 out-of-process DefaultJob, SDK 10.0.300, runtime .NET 10.0.8, CachyOS Linux x64, AMD Ryzen 9 5900X (24 logical/12 physical cores), sequential launcher on CPU2, concurrent workstation GC. Actual child environment observations: `DOTNET_TieredCompilation=1`, `DOTNET_TieredPGO=1`, `DOTNET_TC_QuickJit=1`, `DOTNET_TC_QuickJitForLoops=0`, `DOTNET_ReadyToRun=1` (matching COMPlus settings where present). Affinity is not dedicated hardware, frequency or concurrent-load isolation. See [harness/reproduction commands](../benchmarks/System.Text.Xml.Benchmarks/README.md#benchmarkdotnet-comparable-public-serializer-operations-p4).

Actual source-mode 57 fixture preflights; **361 unique Dry and 361 actual warm cases**, exact prior349 +12 (two suspended token read, four scalar root, six case-insensitive nested read). Dry global177.58s; actual BDN5174.99s (supervisor5176.55s), all child exits successful, no missing/duplicate identities. Retained N12–100; two rows sample SD/mean >5%, none >10%. No timing from setup/Dry. Every actual case has a matched child preflight receipt and an independently recomputed document throughput; UTF-8 byte rates use actual native write bytes where lexical spellings differ, common input bytes on reads, and string rows use UTF-16 document units with no MiB/s. Completed operation boundaries and literal/value/ordered-event oracles are in the harness; native comparators do not bypass their ordinary lifecycle. Generated reads remain metadata-driven.

**Complete per-case numeric summary:** [361-row CSV](evidence/p4-final-warm-summary.csv) SHA-256 `1c769672989d0f4bab7e8ffe16a60bce19ba99bcc3fb48b5e811b0c82d8a9927`. Columns retain case identity, fixture pins/units, mean/margin/sample SD/retained N/99.9% interval, managed B/op, GC collections per 1000 operations, docs/s and MiB/s, and explicit comparator identity and ratios (case divided by comparator; lower latency/allocated-byte ratios are better). The fixture's Default write-handler flag is setup metadata, not proof of direct dispatch for each method; e.g. borrowed/string paths use their actual options. 305 rows have a native comparator (including native baseline rows), 10 public push rows compare span versus sequence without a native push peer, and 46 library-only rows have no native comparator. `PublicStreamWrite` completed-memory async versus native synchronous owned output is explicitly cross-API; no equivalent native async object routes, dictionary members or case-insensitive option are fabricated. Do not aggregate ratios across configurations/operations.

Private local raw roots under `/var/tmp/` (not public downloads):

| Evidence | Location |
|---|---|
|Full warm/Dry, commands, raw JSON/CSV/Markdown, source/child receipts, per-case throughput|`stx-p4-final-closure01-evidence/measurement/{actual,dry}`; `actual/verified-rows.json`, `actual/artifacts/20261207-005403/`, `full-state.json`|
|Actual compiler/PE/PDB and runtime provenance|`stx-p4-final-closure01-evidence/measurement/actual-provenance.json`, `retained-complete/`, parent/child binlogs|
|Peak RSS, cold and retention|`stx-p4-final-closure01-evidence/measurement/{peak-rss,cold-flat,cold-nested,nested-retention}`|
|Four local package-consumer lanes and package benchmark correctness|`stx-p4-final-closure01-evidence/{packages,package-benchmark}`|
|Final combined and isolated optimization rejections|`stx-p4-milestone-final01-evidence/selection-receipt.md`, `stx-p4-milestone-cache-only01-evidence`, `stx-p4-cache-confirmation01-evidence`|
|Private async allocation/peak witness|`stx-p4-async-peak-private01-evidence/observations`, `private-instrumentation.patch`, `actual-provenance.json`|

Independent actual review reconciled all 361 raw retained Result means, SDs, Ns, GC/allocated bytes and rate arithmetic with actual setup receipts. Actual warm child Core SHA-256 `6CBD081406012285F21E3CE912997771A184211E038B81FB84C68BB380F97132`. Nine Csc invocations (4 parent,5 child), 1,893 precompile input occurrences and 218 matching PE-bound portable-PDB document hashes; 18 SDK globalconfig/SourceLink entries observed only at endpoints, including actual command paths. 361 actual runtime observation identities; `System.Private.Xml.dll` mapped in 214 observations, not all routes. Child job directories can be reused; actual PE/source/compiler receipts were archived before reuse. This is trusted local observed provenance, not signed/race-proof source-to-binary attestation or per-method Tier1/PGO execution proof. The CSV is a derived numeric summary of synthetic benchmarks, not a redistribution of private licensed corpus, build images or raw artifacts.

## Current warm comparisons

Representative rows from the full CSV. Values are **elapsed mean µs / managed B/op** (not CPU time, peak or retained memory). Full uncertainties/rates/GC counts in the CSV and private raw reports. The tables are not cross-revision A/B comparisons.

### Token layer (#157)

Each size is the independently pinned namespace-aware ordered-event/escaped Unicode fixture. Read routes materialize complete arrays, write routes return complete owned output. Native streams are genuine `System.Xml`. Separate public span and 31-byte segmented sequence push operations have no native push peer.

| Size / bytes | Read: native Stream | Read: public Stream | Public Stream/native ratio | Write: native owned | Write: public owned | Public/native ratio |
|---|---:|---:|---:|---:|---:|---:|
|40,000 /4,320,037|51157.623 /26303934|62979.234 /35966936|1.231|10106.043 /16909126|30036.444 /21099688|2.972|
|100,000 /10,800,037|137186.098 /72005824|149632.974 /86188792|1.091|22086.259 /35975920|74295.342 /44356024|3.364|

Full ladder includes 2,160,10,000 items. At 100k, read throughput75.078 versus68.833 MiB/s; owned write466.341 versus138.632 MiB/s. Public completed-memory async Stream write88470.094µs/44360336B,116.420 MiB/s versus synchronous native owned write (ratio4.006), not a native async equivalence claim. At 40k and 100k public sequence/span time ratios1.052 and1.060; span/native push not comparable. No strip-validation comparison.

Synthetic one-suspension read/write pair (160 items,17,317B and963 events), same reused strict memory transport with actual naturally pending nonempty transfer, unique queued release and full settlement. Native async genuinely supported for these token routes. Includes scheduler/controller and materialized event array/owned result copy, not real physical I/O or sustained backpressure.

| Operation | Native µs / B | Public µs / B | Public/native time | Native/public MiB/s |
|---|---:|---:|---:|---:|
|Read|209.516 /419246|186.497 /148321|0.890|78.824 /88.553|
|Write|54.928 /85280|136.727 /23632|2.489|300.662 /120.787|

The current bounded read is favorable in this synthetic route; the write is not. No inference to all native readers or real asynchronous transport.

### Object/scalar layer (#158)

Scalar-root 28-byte `<String>` escaped Unicode literal: cached genuine native XmlSerializer with explicit matching root, public built-in scalar dispatch, no generated distinction.

| Operation | Native µs / B | Public µs / B | Public/native time | Native/public MiB/s |
|---|---:|---:|---:|---:|
|Read|1.065 /3856|3.464 /12272|3.254|25.083 /7.709|
|Write|0.431 /8192|0.826 /2376|1.914|61.890 /32.342|

Selected complete owned byte/span object operations. R=reflection, D=generated Default, M=generated Metadata; Flat D write is eligible direct, both generated nested paths metadata-driven. Full CSV includes Nested10/256, attributes, nullable and nil/non-nil, escaped/Unicode/plain long text, text members, namespace, omission, indentation, wide/integral widths, required-present/init-only, borrowed and string carriers; same positive model values and independent wire oracles. Required-present comparison does not prove native required-policy enforcement. Dictionary members/nullable value attributes and ordinary async paths remain explicitly library-only where native peers unavailable; case-insensitive nested reads use same input and separate alias correctness witnesses, not a native option-equivalent row.

| Fixture / bytes | Operation | Native | R | D | M |
|---|---|---:|---:|---:|---:|---:|
|Flat /69|Read|1.563 /4368|6.731 /13760|6.605 /13824|6.483 /13824|
|Flat /69|Write|0.620 /8296|2.136 /2824|0.815 /1040|2.053 /2888|
|Nested3 /494|Read|5.711 /8320|29.695 /22872|28.216 /22936|28.070 /22936|
|Nested3 /494|Write|2.356 /9192|12.059 /4808|11.594 /4872|11.791 /4872|
|Nested32768 /2,632,314|Read|25970.436 /5790910|150386.849 /42493040|144306.077 /42493104|143003.406 /42493104|
|Nested32768 /2,632,314|Write|11960.985 /11272353|54960.155 /14940452|53757.126 /14941028|52256.686 /14940192|

Flat direct D write is1.314× native elapsed and about0.125× allocated bytes. Largest Nested metadata read5.506× time (96.663 native vs17.555 public MiB/s), write4.369× (209.880 vs48.039 MiB/s); both allocate more than native. Smaller library writes reduce allocation but still take longer. These results plainly do not meet generalized native parity. The full CSV also contains actual warm document/s, allocated B/op, native ratios and no-native rows for all supported finite families; no inferred direct generated deserializer.

## Process-fresh observations (separate from BDN)

### Cold first operation (#158)

Actual40 Flat processes (five/route) and48 Nested processes (three/size/route), rotated order. Literal/model prepared outside interval, selected backend construction and one first public operation inside, verified retained result after. No repeat operation used as oracle. Medians [min–max] elapsed **ms** and allocated **calling-thread bytes**, not total process allocation, OS-cold startup, CPU time or peak memory. Raw per-child receipts preserve all samples; small N descriptive only.

| Shape | Route | ms median [min–max] | B median [min–max] |
|---|---|---:|---:|
|Flat69|native write|30.358 [30.025–32.355]|313272 [313272–313272]|
|Flat69|reflection write|52.593 [52.336–55.765]|52160 [52160–52160]|
|Flat69|Default write|27.556 [27.291–27.594]|13256 [13256–13256]|
|Flat69|Metadata write|38.098 [37.102–40.635]|15120 [15120–15120]|
|Flat69|native read|31.828 [31.293–33.918]|303720 [303720–303720]|
|Flat69|reflection read|99.421 [99.167–100.403]|67728 [67728–80064]|
|Flat69|Default read|87.469 [87.371–87.935]|37048 [30856–37048]|
|Flat69|Metadata read|87.860 [86.913–88.439]|36688 [30496–36688]|
|Nested10|native write|33.623 [31.699–38.476]|538240 [538240–550576]|
|Nested10|reflection write|53.244 [52.537–53.851]|116368 [116368–116368]|
|Nested10|Default write|39.900 [39.742–40.179]|31160 [31160–31160]|
|Nested10|Metadata write|39.322 [39.013–39.458]|31160 [31160–31160]|
|Nested10|native read|36.340 [36.166–36.465]|532776 [532776–532776]|
|Nested10|reflection read|95.844 [95.800–99.775]|165184 [152848–165184]|
|Nested10|Default read|83.900 [83.531–84.229]|67048 [67048–67048]|
|Nested10|Metadata read|83.523 [83.293–84.022]|67048 [67048–67048]|
|Nested256|native write|31.577 [31.165–32.128]|612432 [612432–624768]|
|Nested256|reflection write|53.760 [53.379–54.549]|226304 [226304–226304]|
|Nested256|Default write|40.153 [40.110–40.989]|141192 [141192–141192]|
|Nested256|Metadata write|40.192 [39.838–40.784]|141192 [141192–141192]|
|Nested256|native read|36.380 [36.306–36.540]|581336 [581336–593672]|
|Nested256|reflection read|106.297 [105.607–106.442]|532264 [519928–532264]|
|Nested256|Default read|95.160 [94.218–95.664]|434224 [434224–434224]|
|Nested256|Metadata read|94.849 [94.526–94.905]|434224 [434224–434224]|

### Retention (#158)

24 distinct Nested32768 fresh children (eight routes ×3), selected backend cached, five warmups then twenty operations, explicit full blocking GC/finalizer settlement at both observations. Signed approximate `GC.GetTotalMemory(false)` delta B (after minus warmed baseline): Default write3072/3072/0, every other route0/0/0. Heap size delta0..6192B, fragmentation0..3120B, committed−36,622,336..8,298,496B. All1800 sampled weak witnesses had zero survivors at respective observations. Results include fixture/harness/cache/runtime roots and nonexhaustive weak samples; no proof of no retention/leak, no peak heap, exact retained amount or per-op allocation inference.

### Incremental, process-lifetime RSS (#157)

Separate ordinary synchronous native/public incremental file-read routes, no accumulated event array. Full ordered events independently checked, EOF/counters and borrowed-open, identical pinned bytes, fresh direct wait4 child. 12 successful observations, three rotated launches each; process RSS high-water KiB (entire child startup/runtime/JIT/receipt inclusive, not phase-isolated or managed heap, physical I/O rate or bounded-memory proof).

| Items / bytes | Native samples KiB (median) | Public samples KiB (median) |
|---|---|---|
|40,000 /4,320,037|61100/60724/60824 (60824)|59976/59948/59920 (59948)|
|100,000 /10,800,037|61040/61124/61164 (61124)|59812/59920/59928 (59920)|

### Private async process allocation and peak RSS (#159)

Separate private diagnostic `fc08f5b8c8119cbceba0ffa12f74266d6604cb7f`, tree `a0212034a9b23e286c131342f517db5223d6f27c`, based on measured a6f8eca. Instrumentation patch SHA-256 `b84e716a0b0570a58bb509de9cc05cebab618609dbcf75926fe7eeccbe913dbb`, retained private source; no shipping source or existing timed method changes. Actual one-suspension token native/public read/write methods unchanged, same strict synthetic memory transport, scaled40k pinned literal/events, selected route only per fresh process (not the160-item BDN timing row). Exact same-PE parent preflight authenticates independent event hash; child streaming oracle equality or exact output/lifecycle checks occur after interval. Precise `GC.GetTotalAllocatedBytes(true)` delta across invocation through full await/settlement/owned result includes process-wide managed activity/scheduling in interval; does not include native allocations or isolate exact method attribution. Entire child wait4 RSS includes startup, fixture setup, returned result, validation and receipt. No elapsed/timing or managed-peak claim. Actual 4 Csc/842 inputs/108 matching PE-bound PDB docs/8 late endpoint-only, 12 distinct successful direct children and assembly endpoints independently checked; three rotated launches per route.

| Route | Allocated interval B (samples; median) | Whole-child peak RSS KiB (samples; median) |
|---|---|---|
|Native read|66748056/66742640/66749472; **66748056**|97528/97556/97848; **97556**|
|Public read|35992464/35987528/35987024; **35987528**|103640/103824/103824; **103824**|
|Native write|4414080/4414080/4414080; **4414080**|65668/65652/65660; **65660**|
|Public write|4343152/4343152/4343152; **4343152**|64832/64924/65024; **64924**|

Public read −46.08% managed interval allocation but +6.43% whole-child RSS; public write −1.61% and −1.12% respectively. Route contrasts in this finite synthetic operation, not own-base optimization deltas, sustained physical backpressure or regression budget. This adds the missing asynchronous process-wide allocation/peak witness to #159's earlier qualified attribution/optimization evidence.

## Package and correctness boundaries

All four local package consumer configurations (RR/RD/DR/DD) on exact measured source succeeded including pinned negative controls. Separate exact-version offline `0.0.0-local` benchmark package mode: source/PE/analyzer private-feed provenance,57 preflights each Release/Debug,12 Dry new-family cases (4 scalar,6 insensitive,2 suspended read), no new package warm timing claim. Earlier actual package measurements remain exact revision-qualified (PR334 in [PR338 supplement](PERFORMANCE-P4-PR338.md)). Public API/product unchanged; no publication/deployment or new AOT qualification claim. Earlier direct source and package/deployment acceptance and documented exceptions remain distinct.

## Earlier accepted own-base improvements and terminal holds (#159/#160)

Representative accepted matched own-base improvements (different exact revisions/measurement windows): PR306 attributed generated write2.25441→0.77259µs/5792→1408B; PR321 plain10k reflection read558.017→11.996µs (−776B); PR329 complete buffered names all15 library read means −10.27–21.64%, same B; PR338 additional integral widths3.068→1.043µs/4272→1320B. Accepted scope/tradeoffs and exact pre/post identities/raw evidence are preserved in [PR322](PERFORMANCE-P4-PR322.md), [PR327](PERFORMANCE-P4-PR327.md), [PR338](PERFORMANCE-P4-PR338.md), [PR344](PERFORMANCE-P4-PR344.md). Do not compound percentages or compare those historical windows with current361 as a controlled cumulative gain. Actual read/write trace and allocation attribution summarized in PR344 (sampled types/stacks, not exact type bytes or CPU time); original accepted changes independently qualified correctness/ownership/conformance and applicable package/deployment. Historical audited direct-read/byte-reader PRs are not current shipping implementations.

Final unselected proposals:

- Combined cache + finite Double UTF-8 formatting, baseline `e3a03108283266b03f6a0e69a876bea773d50f1b` versus `7a050adf873887b31d04754f35afd2d4e29bc2d8`,34+34 actual. Nested32768 reflection write54.744→59.326ms, −1,301,224B/op,1.08369× time fails predeclared1.05; native large write +122B/op exceeds64B control. **HOLD**. Conservatively discard Double; not a measured Double-only failure or causal attribution.
- Isolated cache `c612dced713f06d0c4f22b191147f8d2769cd94a` versus same baseline,18+18 actual. Enabled nested256 −68,464B/op, but unchanged native FlatWrite control0.55574150× fails0.95–1.05 with noisy baseline. One predeclared candidate-first reversal18+18 actual: all point estimates pass, but NativeRead256 retained ratio1.04536 (early unstable actual intervals; all-Actual diagnostic1.07945) and insensitive Metadata256 1.03704 with unresolved phase instability; no independent clear conclusion. **Terminal reject** under predeclared inconclusive/noisy rule, no retrospective confidence gate, no third attempt or averaging-away initial failure. Not proof cache caused regression. Private negative evidence retained; both production patches reverted.

## Original criterion disposition and remaining owner decision

The full local campaign and finite measurements are actual independently reviewed evidence. Final exact report-candidate full regression/build and hosted integration remain separate. Conditional scoped decisions, not automatic issue closure:

- #156 durable harness foundation already closed. Independent review supports scoped closure of #157 token and #158 object/scalar finite supported route measurements after verified integration, including cold/retention/package evidence and explicit noncomparables; neither closes broader #9 nor claims native parity. For #159, independent scope review reconciled earlier qualified profile/optimization evidence with the finite async allocation/RSS witness and supports scoped closure after final verified integration. No additional actual profiling/memory run is required for that finite scope; broader read/write/native-performance and controlled regression goals remain separate.
- #263–274 raw-token proposals, #279 direct generated read, #281/#282/#289/#290/#293/#294 shape/option history, #284/#285 broad read/write gaps retain residuals. Current finite direct writers and metadata correctness are not generalized direct-read implementation. #275/#276 documented negative investigations, #283 explicit alternative rationale (wrong raw-reader backend premise), #293 specific nullable-unwrapping regression and #296 obsolete speculative-fallback correctness defect may receive only scoped verified dispositions; old #278/#292 HTTP/fairness history is not a confirmed current HTTP baseline or merged external branch. Prior exact historical PRs #277/#280/#288/#291/#295/#297 remain HOLD without current merge approval; preserve unique evidence. Exactly-once effects remain a mandatory future #279 constraint.
- **#160 and parent #5 remain open.** The [controlled regression procedure](PERFORMANCE-P4-PR322.md#regression-acceptance-still-open) is a proposal, not an approved timing gate. Owner-controlled repeatable hardware/noise controls, replicated baseline/workload matrix, numeric per-workload latency/allocation/throughput and maximum-regression budgets, variance/independent-rerun/exception authority, then actual qualification are still needed. Current host control failures demonstrate why a one-run CPU-affinity campaign cannot establish release budgets. No blanket percentage, unsupported release claim or native superiority inferred. Ordinary hosted CI gates build/regression/preflight and package correctness, not timings.
