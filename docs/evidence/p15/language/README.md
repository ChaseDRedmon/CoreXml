# Generated language attributes and optional elements

Issue [#620](https://github.com/ChaseDRedmon/System.Text.Xml/issues/620) needs
`xml:lang` on localized names and absent optional elements on the wire. Both
shapes previously forced the entire example graph off the generated paths.
The XML namespace has a [fixed implicit binding](https://www.w3.org/TR/xml-names/#ns-decl).
The reader matches the namespace URI and local name. An unqualified `lang` is
a different attribute. The writer uses the reserved prefix. The generator
accepts string `xml:lang` and member-level `WhenWritingNull` on eligible
optional reference elements. Other qualified attributes, required members,
converters and value types keep their previous eligibility rules.
[XML language semantics](https://www.w3.org/TR/xml/#sec-lang-tag), including
inheritance and validity of language tags, remain the application's concern.

## Measurement

This is a synchronous UTF-8 microbenchmark with a synthetic list of localized
labels, escaped values and an optional comment. It measures the combined
generator change. The comment exercises omission and is specific to this probe.
See the separate ITI-38/39/80 tests for the actual contracts and transport.

| Runtime | Entries | Input bytes | Read B/op before → after | Write B/op before → after |
| --- | ---: | ---: | ---: | ---: |
| 10.0.8 | 1 | 130 | 3,968 → 480 | 3,816 → 160 |
| 10.0.8 | 250 | 20,565 | 77,645 / 78,561.25 → 38,872 | 105,376 → 20,592 |
| 11.0.1 | 1 | 130 | 3,968 → 480 | 3,816 → 160 |
| 11.0.1 | 250 | 20,565 | 76,672 → 38,872 | 105,376 → 20,592 |

These are context overloads. Direct generated dispatch declined in A
(`4cb2bd2badd824540f4190b647ee2ba061ade750`) and succeeded in B
(`4890fdf713240bac7b6459716e95d6b6d2e9fa6a`). A and B loaded byte-identical
runtime library assemblies for each target. Only the analyzer and its emitted
consumer differ. Each cell reports AB and BA separately where they differ.

On 11.0.1 the 250-entry read took 305 → 169 µs in AB and 303 → 161 µs in BA.
The write took 238 → 68 µs and 243 → 49 µs respectively. For each order the
1,280 measured reads incurred 6 → 4 Gen 0 collections and the 1,280 writes
8 → 2, with zero Gen 2. Control timings varied considerably even though the
library was identical. For example, reflection writes in BA took 428 vs
690 µs on that same input, both at 105,376 B/op. Treat elapsed times as
directional. These local results cannot predict end-to-end request latency.

## Reproduction

On Linux with SDK 11.0.101 and both runtimes installed, from this directory,
supply two clean worktrees in the same repository at the above revisions
and a fresh output path. Use four available logical CPUs (4–7 here).

```bash
bash pair.sh /path/to/A /path/to/B /path/to/new-run 4-7
python3 -I -B summary.py /path/to/new-run
python3 -I -B summary.py | diff - data/summary.csv
```

The script uses Release, workstation GC, tiered compilation and dynamic PGO.
For each runtime and size it starts fresh processes in AB, BA, AB, BA order.
Each process measures reflection and context reads and writes. Each operation
checks all decoded fields or compares every serialized byte. These checks are
timed. Two warmup windows precede five measured windows of 8,192 operations
for one entry and 128 for 250 entries, totaling 2,662,400 measured operations.
The numerator is process-wide `GC.GetTotalAllocatedBytes(true)` delta.
[Summary](data/summary.csv) reports the median of the two process medians
per order and totals collection counts and operations. The verifier checks
sample hashes, order, loaded identities, generated eligibility, input sizes
and digests. Assembly and generated-source hashes are build receipts. The
binary and intermediate build directories stay local.
