# P4 measurement supplement through PR344

Acceptance snapshot: PR344 tested `694fc0ea87760d91b438d93cb4a6fb82dbf7b6c1`, tree `93d69681c8f5bcb6dd0eaa81bfd6cc93ee2a7789`, integrated `5b07730594da3a6329ea86aedad118a095b2d99b`.

This revision-specific coverage supplement follows [PR338](PERFORMANCE-P4-PR338.md), [PR327](PERFORMANCE-P4-PR327.md) and [PR322](PERFORMANCE-P4-PR322.md). No additional shipping optimization has been accepted since PR338. Shipping source tree remains `4ef81f3fa1372867cbc7db81c298f0365634f178` (qualified product `12fd5282046026e2fc2b1aa2ec7243b1e92dd2b5`). Generated reads remain metadata-driven. This is a descriptive acceptance snapshot, not a controlled cumulative speedup or milestone closure.

## Accepted benchmark and observation coverage

| PR | Tested head / integrated commit | Evidence root under `/var/tmp/` | New coverage |
|---|---|---|---|
|340|`5e10d0d038ef85e917438b67e3006bc9cb84ae20` / `b1b742cf9a5cfefcac4d137df017a8bb4b1ab2bd`|`stx-p4-init-required-bdn01-evidence`|8 init-only/required-present public owned-byte operations, both generated modes metadata.|
|341|`f38d8fb86ae61afa30cf3819c8909ab6cac5762e` / `a93477384252a05b72c278a0a92af7204be0aa62`|`stx-p4-nested-retention01-evidence`|24 fresh processes post-full-GC observations, separate from timing.|
|342|`11afca4b6f9d980b3235ccf80e5228335097c422` / `6e2c1821010e79360fae25e4a4cf4d9cb0ec41c9`|`stx-p4-deferred-flush-bdn01-evidence`|3 synthetic deferred-transfer + deferred-flush writes.|
|343|`bb7190fb531db2ad2eb6432fbfd2b795b887959d` / `26e60536da704a6eb6597abd10a443b9bb206d0f`|`stx-p4-cold-nested01-evidence`|48 process-fresh Nested10/256 first-operation observations (16 routes × 3).|
|344|`694fc0ea87760d91b438d93cb4a6fb82dbf7b6c1` / `5b07730594da3a6329ea86aedad118a095b2d99b`|`stx-p4-two-stage-read01-evidence`|1 library-only staged two-deferred-input scalar read.|

Each tested and integrated tree matches; actual local source/package receipts, raw records, independent review, exact-head hosted Release/Debug and readbacks in the named evidence roots. The durable harness has 330 cases / 50 fixture-carrier preflights and separate cold-flat (8), cold-nested (16), and retention (8) untimed verification routes. Same shipping source as the genuine accepted RR package; these package smoke cases verify correctness and actual compiler/PE/analyzer provenance, not package timing. No redundant local product full suites were claimed for nonshipping-only changes; hosted regression/builds passed.

Warm BDN 0.15.8 DefaultJob, SDK10.0.300/runtime10.0.8, Linux x64 Ryzen9 5900X, sequential CPU2 affinity. Raw full reports/intervals/iterations, commands, actual execution-child identity and setup oracles remain in the evidence roots. Mean elapsed µs and managed B/op are not CPU counters, peak heap or retained bytes. Setup and Dry are correctness, not timing.

### Init-only and required-present positive document (PR340)

93 UTF-8 bytes, exact literal SHA `3c2dce8f0f840f149b6100b7b9ec7a4ffd922e7d6ef51ba73506ebdea101c563`, complete values (42, "Ω & Co", true). Native comparison is for the same ordinary all-present document only; not native enforcement of `XmlRequired`, C# `required`, or constructor/callback ordering. Both generated modes metadata; no direct handler. Eight actual source means µs / B:

| Operation | Native | Reflection | Default | Metadata |
|---|---:|---:|---:|---:|
|Read|1.618 /4440|5.439 /14016|5.255 /14080|5.285 /14080|
|Write|0.658 /8320|1.790 /2848|1.749 /2912|1.738 /2912|

Native faster all; library allocation higher for reads and lower for writes. No product optimization delta. Source13/package12 receipts, 326 full Dry /48 preflights,8 package Dry.

### Nested post-full-GC observations (PR341)

Same Nested32768 fixture 2,632,314B (SHA `1ed3bf4a1465d0edf36dbb59bd6c565551f4970885ac0f90c93eb2874d303a7a`). Separate 24 fresh processes, three rotated rounds of the eight genuine routes, selected cached backend only, five warmup and twenty subsequent complete operations per process, every literal/value and input checked. Two explicit full-blocking-GC observations with noninlined output lifetime and sampled weak identity witnesses. No elapsed measurement. Signed approximate `GC.GetTotalMemory(false)` deltas, bytes (after minus warmed baseline):

| Operation | Native rounds | Reflection rounds | Default rounds | Metadata rounds |
|---|---:|---:|---:|---:|
|Read|0/0/0|0/0/0|6144/0/0|0/0/0|
|Write|0/0/0|6168/24/6168|3072/3072/3072|0/3072/3072|

Other deltas: heap −5512..12336 B, fragmentation −11656..6168 B, committed −37670912..4194304 B. All 1800 sampled weak witnesses had zero survivors at their respective observation. This is not proof of whole-graph reclamation or absence of retention; fixture/cache/harness/runtime roots remain, committed bytes are not live bytes. No exact retained amount, leak threshold, peak/RSS/unmanaged size, per-op allocation, pause or timing conclusion. Source15/package14 receipts, 326 full Dry /48 preflights, eight separate retention verify and eight package Dry.

### Deferred write transfer and flush (PR342)

Three complete Flat69B library-only public async writes. Observe one incomplete nonempty pending transfer, queue release, await settlement, then independently observe public incompletion at pending flush before second queued release; await operation and issued releases. Setup twice each verifies exact bytes, truncation/position/length, both settlements and borrowed-open. Actual generated writes metadata-driven. No native async peer.

| Route | Mean µs | 99.9% interval µs | N | B/op |
|---|---:|---:|---:|---:|
|Reflection|5.339|5.234–5.444|78|6400|
|Default|5.369|5.234–5.503|94|6464|
|Metadata|5.321|5.191–5.451|94|6464|

Intervals overlap, no speedup claim. These are synthetic staged deferred memory operations including scheduling and continuations, not physical I/O, real backpressure, exact actual await-registration counts, cancellation or cross-thread allocation attribution. Not a controlled ratio against the earlier single-suspension observations. Source15/package14 receipts,329 full Dry /49 preflights,3 package Dry.

### Process-fresh nested first operation (PR343)

48 fresh processes, 3 per size/route rotated order. Fixture/model and literal prepared outside interval; selected backend construction and complete first public operation inside, including genuine native array-item override setup, native read excludes unrelated writer settings. Validate retained first result after timing (not a repeated operation); input identity before/after. Generated paths metadata-driven. Median [min–max] elapsed milliseconds and median calling-thread B (range where varied):

| Items / bytes | Route | ms median [min–max] | B median [min–max] |
|---|---|---:|---:|
|10 /908|Native write|34.145 [33.917–40.664]|538208|
|10 /908|Reflection write|36.444 [36.403–36.452]|116344|
|10 /908|Default write|28.998 [28.865–29.100]|31136|
|10 /908|Metadata write|28.890 [28.876–29.099]|31136|
|10 /908|Native read|43.275 [40.417–44.936]|532744 [532744–545080]|
|10 /908|Reflection read|50.792 [50.663–50.900]|152824|
|10 /908|Default read|43.769 [43.743–43.930]|60832 [60832–67024]|
|10 /908|Metadata read|43.683 [43.605–43.702]|67024 [60832–67024]|
|256 /19814|Native write|35.399 [34.424–39.445]|612400 [612400–624736]|
|256 /19814|Reflection write|38.784 [38.587–38.840]|226280|
|256 /19814|Default write|31.029 [30.801–31.232]|141168|
|256 /19814|Metadata write|31.194 [31.125–31.272]|141168|
|256 /19814|Native read|44.735 [40.214–45.305]|581304|
|256 /19814|Reflection read|58.945 [58.566–59.807]|519904 [519904–532240]|
|256 /19814|Default read|52.206 [52.189–52.237]|428008 [428008–434200]|
|256 /19814|Metadata read|52.178 [52.036–52.629]|434200 [428008–434200]|

Within interval includes JIT/loader and selected backend construction, not runtime startup, OS-cold/cache-reset, CPU counters, peak or total process allocation. Small n descriptive, no controlled warm/cold or general performance threshold. Source17/package16 receipts,329 Dry/49 preflights,16 new cold verification both configurations and modes,8 Nested256 package Dry. Initial compiler-log matcher expected a host-exec command instead of the actual csc apphost: successful build, evidence validation failed, preserved first epoch, corrected matcher for exact pinned apphost/host-exec binding and fresh rebuild. Final actual compiler invocation and loaded CoreLib hashes verified; no independent full native-module or BDN child compiler-executable attestation.

### Two independently deferred input transfers (PR344)

Same positive String28B document as the one-suspension read, full result “Ω & Co”. First pending nonempty memory transfer returns at most four bytes, then independently pending second read while the public operation remains incomplete. Both queued releases and complete operation awaited, memory cleared before each completion, remaining reads complete to EOF. Setup twice verifies four positive transfers, exact values/input identity/EOF/position/length/reset and borrowed-open. Existing single-suspension bodies unchanged. Public async scalar read, neither distinct generated binder nor native async peer.

Actual source mean **12.257 µs**, 99.9% interval **12.015–12.500 µs**, N78, **19,960 B/op**. Includes synthetic memory coordination and scheduling; not physical I/O, real backpressure/cancellation, exact await-registration counts, cross-thread attribution, peak memory or a controlled ratio to the earlier one-suspension case. Source17/package16 receipts,330 full Dry /50 preflights, one actual source and one package Dry, prior cold/retention/legacy checks. Exact compiler/ref/analyzer/generated/child provenance, no independent full native-module or BDN child compiler-executable attestation.

## Held optimization evidence (not shipping gains)

These are distinct post-PR338 experiments with exact raw evidence and decisions under `/var/tmp/`. None was integrated. No unchanged retries after final HOLD; no general latency budget inferred.

| Experiment / evidence root | Initial observation | Disposition |
|---|---|---|
|Retired reader frame `stx-p4-reader-retired-frame01-evidence`|Large nested −4.719MB/op (~11.1%); Flat Reflection +22.07%, long plain Reflection +16.58%.|Strict opposite-order full40/phase criterion failed 3/8 paired and12/32 stability; final HOLD.|
|Complete buffered atom hit `stx-p4-complete-buffered-atom-hit01-evidence`|Large −8.38MB/op (~19.72%), large means lower; Flat Reflection +24.68%, Attribute Default +57.85% only8B saved.|Final HOLD, no justified repeat.|
|Fixed structural literal bytes `stx-p4-structural-literal-bytes01-evidence`|No allocation gain, Flat Reflection +43.12%, Default +36.09%; large Reflection lower.|Final HOLD, no additional full matrix crossover.|
|Indexed reader Populate guard `stx-p4-indexed-reader-populate01-evidence`|Large −~1.049MB/op (~2.47%), mixed small controls: Flat Metadata +16.10%, long plain Metadata +31.40%.|Final HOLD.|
|Nullable additional integral widths `stx-p4-nullable-integral-width01-evidence`|Default present4.642→1.424µs/3952→1432B; nil8.817→5.015µs/9777→6088B. Old Attr D+8.60%, Nested10 R+8.52%, D+15.92%.|Strict full40 discriminator 2/16 pair +18/64 phase failures, final HOLD.|
|Nonnullable Guid direct writer `stx-p4-guid-write01-evidence`|Default2.132→0.828µs/3984→1368B; old Nested10 D+12.78%, M+12.31%, allocations unchanged.|Equal-exposure16384 ops, ordered C/B/B/C, fixed20 warmup40 actual. All6 paired medians and16 generated phase ratios pass, but6 native phase ratios fail the predeclared conjunction. Final HOLD; no native exception, late-tail selection or third attempt.|
|Redundant reader idle gate `stx-p4-reader-reentrant-gate01-evidence`|Flat R/D/M −26.42/−29.74/−20.30%; Nested32768 R+4.81%, D+24.13%, M+23.83%, native −4.03%, no material B gain.|Final HOLD; no evidence of invalid measurement, no unchanged retry.|

Guid full40 paired N/D/M ratios (opposite orders): 0.996277/1.017215/0.996161 and 1.045066/0.999199/1.018969. Native phase failure range 1.418898–2.643299; all raw observations in `crossover/decision.md` and block logs. Equal sampled invocation exposure is not equal JIT phase history; do not infer causality or broad neutrality. Nullable-width strict decision retained in its separate `crossover/decision.md`. All adverse rows and failed/held evidence remain preserved.

## Refreshed diagnostic attribution and remaining acceptance

Accepted large reflection writer profile (`stx-p4-large-nested-write-profile01/receipt.md`) used the same 2,632,314B nested fixture on accepted12fd528 product, separate240/60 complete writes, 5942 managed stack samples and2698 allocation ticks, no missing/lost. String1336/Int32530/Byte[]478/Double354 sampled ticks; repeated type classification did not establish a material optimization opportunity. Not exact type bytes or CPU time.

Accepted retained-trace reanalysis `stx-p4-large-nested-read-attribution01/receipt.md` (no new capture) preserves original120/40 reads, all aggregate fields and markers. 964 monitor leaf samples over32 paths, all immediate caller XmlStreamTextReader.Read. This locates a sampled path, not a particular acquisition or contention time. 14928 ticks,13 type labels/28 sampled paths, no missing/unknown: String4926 = buffered name constructor2910 + name builder309 + text builder1707; Node5588 and ElementFrame2335 under ReadStartElementAsync; boxed Double376/Int32317 via Scalar.Parse; bool[]384 and member enumerator291 under ReadObject. Not exact type bytes, object counts, CPU time or gain. Existing numeric typed reader APIs still materialize strings and differ in conversion/cursor order, so no drop-in span substitution. Held name/frame/metadata experiments are not replayed.

The [controlled regression procedure](PERFORMANCE-P4-PR322.md#regression-acceptance-still-open) remains a proposal, not approved general budgets. Repeated measured phase variability and held controls require workload-specific repeat/variance/exception authority on controlled hardware. Ordinary hosted gates correctness, not timing. Broader cold shapes, real transport/backpressure, peak memory and native comparison targets remain open. These observations do not imply package publication, production deployment, or library-wide native acceptance.
