# Why did Gen 2 collections rise with fewer large buffers?

The [untraced comparison](../pressure-f.csv) measured more Gen 2 collections and longer
total pauses in Kestrel under a 64 MiB managed heap limit after #644. For .NET 11 source
generation, it recorded 914 → 1,321 collections over 5,120 measured 1 MiB requests.
The median first large request fell from 6,376,548 to 3,637,684 managed bytes. Warm medians
were 2,113,460 and 2,113,574 B/request. These include both the application and loopback client.

To investigate, the [collector](run.sh) reused those exact Release binaries. Each pair ran
once in each order on one logical CPU with workstation GC. EventPipe covered **the entire
process**, including startup, 512 small warmups, one first large request, 256 large warmups
and five intervals of 256 large requests. All 16 traces reported zero events lost. Keep
their collection counts separate from the timed intervals above.

| Runtime | Binder | Gen 2 starts | Triggered by a large allocation | Triggered by lack of large object space |
| --- | --- | ---: | ---: | ---: |
| 10.0.8 | Reflection | 510 → 711 | 508 → 711 | 1 → 0 |
| 10.0.8 | Generated | 479 → 781 | 475 → 777 | 3 → 0 |
| 11.0.1 | Reflection | 459 → 793 | 453 → 791 | 5 → 0 |
| 11.0.1 | Generated | 520 → 841 | 516 → 838 | 3 → 0 |

Numbers sum both whole processes on each side. The [GCStart event definition](https://learn.microsoft.com/en-us/dotnet/fundamentals/diagnostics/runtime-garbage-collection-events#gcstart_v2-event)
distinguishes reason 4 from reason 6. The former accounted for almost all Gen 2 starts.

- Every trace recorded 1,537 large string allocation ticks of at least 2,000,000 bytes
  with a serializer frame. The model requires the decoded text. The request begins with
  non-ASCII characters and mostly contains ASCII, so the UTF-16 result alone is about 2 MiB.
- In the same stack filter, large byte array ticks fell from 12–16 per run to
  zero. Neither side recorded a large char array tick in that filter.
  The [reader](Reader/Program.cs) retains samples with object size ≥ 85,000 B and
  strips parameter types when matching method names. Sampling cannot prove an allocation
  never occurred.
- Across processes, the upper median of per-heap large object history `ObjSizeAfter`
  was 11,108,608–13,205,880 B before and 5,341,176 B after. The corresponding `Budget`
  medians fell from 7,345,616–9,173,400 B to 3,145,728 B. These values describe the
  large object generation in the traces. They differ from the process working set,
  total committed memory and the configured managed heap limit.

The smaller observed budget and similar stream of large result strings are consistent with
more frequent allocation-triggered collections. These measurements do not isolate how the
runtime selected the budget. Reducing pooled storage can help memory headroom while increasing
pause cost. Check both on the target host and GC configuration.

## Reproduce

Run from this directory with Python 3.11+ and assertions enabled. The
[summary](summary.csv) is reproducible from the committed per-process exports. The script
checks process order, assembly digests from each process, interval counts, and the hashes
of the logs and JSON exports. [Original digests](data/receipts.sha256) include the local
build log and raw traces, which are omitted. Event extraction requires a fresh capture.

```bash
sha256sum --check diagnostics.sha256
out=$(mktemp -d)
python3 -I -B summarize.py data "$out/replay.csv"
cmp "$out/replay.csv" summary.csv
```

Use clean checkouts of the full commit IDs in [base.txt](data/base.txt) and
[candidate.txt](data/candidate.txt). The second lines identify the trees. Use Linux with
[these tools](data/versions), .NET runtimes 10.0.8 and 11.0.1, and a free logical CPU
(here 2). For a fresh comparison, run the following in the same shell.

```bash
bash ../pressure.sh "$BASE" "$CANDIDATE" "$out/pressure" 2
python3 -I -B ../pressure.py "$out/pressure"
bash run.sh "$out/pressure" "$out/traces" 2
python3 -I -B summarize.py "$out/traces" "$out/fresh.csv"
```

The [raw exports](data/) preserve order, assembly manifests, per-interval counters,
collection reasons, heap distributions, large-object types, sizes and resolved frames.
All results here compare `00b42f1` with `2b54c18`. Later changes to trailing markup or
reader-state reuse need their own measurements.
