# Typed MTOM attachment reads (#624)

Reading a 64 MiB ITI-41 document into an owned byte array allocated **42.6% fewer managed bytes** on the source-generated server path. The median server interval fell 20.1%. All three large uploads still triggered a generation 2 collection. The [raw Stream operations](../streaming/README.md) are separate contracts with different buffering behavior.

## What changed

The original synchronous loops doubled a pooled byte array whenever fewer than 4,096 bytes were free. They recopied the entire prefix on every growth and made the growth decision before checking for the terminal zero read. In the original [typed document study](../streaming/data/samples.ndjson) the generated server allocated a median 473,170,704 B per 64 MiB submission.

The [accumulator](../../../../src/System.Text.Xml/Internal/Reader/Base64Accumulator.cs) shares the logic for ordinary elements and binary text. It fills one 8 KiB segment first. At a full segment, it probes for more bytes with a small 4 KiB rental, then acquires additional segments only if data arrived. Segment requests grow up to 1 MiB. The final contiguous array copies each segment once. Only the small probe payload needs an additional copy. The caller owns the result, and both byte and reference rentals are cleared and returned in finally blocks, including when the reader throws. The non-binary reader fallback is unchanged.

Temporary space is still proportional to the decoded payload. The cap applies to **individual scratch requests**. It does not cap total memory, the DTO, concurrent requests, transport buffers or pool retention. This work does not change the binding's size policy. Finite reader quotas are tracked separately in #616.

## Paired measurements

Both checkouts used the unchanged [two-process harness](../../../../tools/DocumentStreaming) from #623. Baseline `af20738`, candidate `3005ce8`. [Build identities](data/builds.json) include the commit, tree and SHA-256 of every measured assembly. Linux x64, Ryzen 9 5900X, CPUs 2–5, SDK 11.0.101, .NET 11.0.1, CoreWCF 1.9.2. The harness requested workstation GC and four processors. General setup, including the warm transfer, 128 MiB receive limit and 400 ms pause, follows the [streaming methods](../streaming/README.md). Each case uses separate fresh server and client processes. The body is buffered SOAP 1.2 MTOM with WS-Addressing 1.0.

The script alternates checkout order and rotates formatter order. The following are server medians across three untraced flow processes per cell. Gen 2 shows total collections across those three transfers. Paused live bytes come from a separate single forced-GC observation at a service or sink pause, relative to the collected warm baseline. Peak is process lifetime PeakWorkingSet64 observed after the transfer. The [matrix](data/matrix.csv) retains signed changes too, including small negative deltas from OS sampling. The server interval includes waiting for the client. The two intervals overlap.

| MiB | Formatter | Allocated B before → after | Gen 2 | ms | Paused live increase B | Peak RSS MiB |
|---:|---|---:|---:|---:|---:|---:|
| 1 | stock | 14,129,200 → 13,978,912 | 3 → 3 | 12.711 → 12.747 | 4,734,888 → 4,850,184 | 113.34 → 113.21 |
| 1 | reflection | 6,797,744 → 4,757,104 | 1 → 0 | 16.747 → 14.874 | 6,862,432 → 3,983,976 | 112.04 → 110.19 |
| 1 | generated | 7,685,888 → 4,472,304 | 2 → 0 | 12.730 → 10.662 | 6,831,744 → 3,774,704 | 100.92 → 98.06 |
| 64 | stock | 877,188,800 → 877,142,904 | 15 → 15 | 334.626 → 348.812 | 335,611,720 → 335,608,480 | 649.42 → 649.36 |
| 64 | reflection | 473,226,112 → 271,737,200 | 3 → 3 | 198.138 → 161.199 | 469,869,456 → 268,552,320 | 433.56 → 305.12 |
| 64 | generated | 473,139,528 → 271,616,680 | 3 → 3 | 194.427 → 155.285 | 469,821,928 → 268,504,208 | 422.09 → 293.19 |

The stock reference stayed near 877 MB allocated for a 64 MiB upload. Downloads exercise the writer. For the same 64 MiB ITI-43 response the generated server allocated 358,042,184 → 358,473,184 B and took 129.90 → 131.87 ms. These small shifts do not establish a write-side change. The matrix also covers reflection, both sizes and the client. Timing is descriptive for this host and excludes the trace and pause runs.

## Independent checks

[144 transfers](data/samples.ndjson) include 24 wire checks, 72 timed transfers, 24 pause runs and 24 separately traced transfers. All payloads matched the independently generated SHA-256 and exact length. The wire checks also follow the multipart Content-ID reference. Multipart envelopes contain per-request identifiers, so compare the selected part's digest across builds.

[48 allocation traces](data/stacks.json) include zero lost events. The reporter groups sampled objects of at least 1 MiB by type, size and stack. In the 64 MiB generated upload the baseline shows 1, 2, 4, 8, 16, 32, 64 and 128 MiB scratch arrays in `ReadTextElementBase64`. The candidate shows 63 one-MiB segments under `ReadNextSegment` and one 64 MiB result under `ToArray`. CoreWCF's separate 128 MiB input allocation appears in both traces. Samples include object overhead and cannot count all rentals. The additional 192 MiB of old scratch accounts for nearly all of the observed 201,522,848 B reduction.

The [focused regressions](../../../../tests/System.Text.Xml.Tests/Base64AccumulatorTests.cs) cover ordinary and text members, memory types, fragmented calls, exact boundaries, invalid input, errors, empty content and the following sibling. The [lease probe](Leases/Program.cs) checks the [runtime's rent and return events](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/System/Buffers/ArrayPoolEventSource.cs) on its calling thread for controlled success and injected failure, including failures after an exact boundary. It checks matching pool and buffer IDs, size limits and distinct results. IDs are runtime hashes. It does not read memory after return.

## Reproduce on Linux

Run from the documentation checkout after regression and Release build. Use the pinned SDK, .NET 10 and 11 runtimes, Python 3, git, util-linux with unprivileged user/network namespaces, iproute2 and `dotnet-trace`. Give the harness two clean checkouts. The reproduction writes to fresh directories only.

```bash
set -euo pipefail
here=$PWD/docs/evidence/p13/base64
(cd "$here/data" && sha256sum --check sha256.txt)
python3 -I -B "$here/report.py"
out=$(mktemp -d)
cp -R "$here/Leases" "$out/"
products=$PWD/src/System.Text.Xml/bin/Release
dotnet build "$out/Leases" -c Release -p:Products="$products"
for tfm in net10.0 net11.0; do
    cmp "$products/$tfm/System.Text.Xml.dll" "$out/Leases/bin/Release/$tfm/System.Text.Xml.dll"
    dotnet "$out/Leases/bin/Release/$tfm/Leases.dll"
done
git worktree add --detach "$out/base" af2073800a97badeab5c50ec06804a020b943815
git worktree add --detach "$out/candidate" 3005ce856a7e5108d1522ded379cfb5372257b0e
bash "$here/measure.sh" "$out/base" "$out/candidate" "$out/run" 2-5
```
