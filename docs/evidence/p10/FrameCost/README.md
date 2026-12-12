# Filtered Zstandard frames

This [package consumer](Program.cs) isolates steady-state selection, copying precompressed frames and decoding to identity into a reusable synchronous 64 KiB sink. It builds a new directory from 5,000 synthetic UTF-8 entries per profile, reverses key order, warms each selection for 64 writes and measures 128. A write that suspends invalidates the per-thread counter and fails the run.

| Profile | Complete encoded body | Dictionary | Identity |
| --- | ---: | ---: | ---: |
| Standard concatenated frames | 710,179 B | None | 1,057,065 B |
| HTTP dcz with raw dictionary | 230,111 B | 32,768 B | 1,057,065 B |
| Private service with trained dictionary | 226,026 B | 32,768 B | 1,057,065 B |

On SDK 11.0.101, Linux x64, .NET 11.0.1 Release with one CPU and workstation GC, `GC.GetAllocatedBytesForCurrentThread()` measured **0 B** in each of [24 cases](results.csv) across 3,072 writes and 4,725,504 selected entries. Each profile covered both copy and decode at 1, 128, 1,024 and 5,000 entries. Index creation, dictionary training and the first pool rentals precede measurement. The result excludes native storage and asynchronous continuations. Network requests incur additional costs.

For each profile, the harness also saved a complete encoded body through a separate file-backed pipe. Zstandard CLI 1.6.0 decoded each to the same expected XML, checked byte for byte. See [digests](frames.sha256). Dictionary distribution is a separate cost. The private service format requires out-of-band agreement and cannot be advertised as ordinary HTTP zstd or dcz. See [negotiation and ownership](../../../../src/System.Text.Xml.Compression/README.md).

Run from the repository root on Linux with `zstd`, `strings`, `unzip` and an available CPU, after restoring the projects and the SDK's AOT analyzer packages in the normal NuGet cache. The script isolates its build and package feed, compares the consumer DLLs with the packed files and checks for the expected compiler-generated pipe state machines.

```sh
bash docs/evidence/p10/FrameCost/measure.sh /tmp/fresh-frame-cost 2
```
