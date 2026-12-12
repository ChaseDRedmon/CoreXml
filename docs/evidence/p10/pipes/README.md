# Zstandard pipe memory and async lowering

The [package-only probe](PipeMemory/Program.cs) tests the compression adapters under sustained backpressure on .NET 11.0.1. Two modes separate the live transport buffers from the cost of materializing XML. Product revision `380a80fa458084bff91aaa9e65cc3de0d8fd01ba`, SDK 11.0.101, Release x64 Linux, Ryzen 9 5900X, one advertised processor pinned to logical CPU 2, workstation GC, 128 MiB managed heap limit. The core and test harness use runtime async in both arms. Only System.Text.Xml.Compression.dll changes. [Binary hashes and sampled stacks](receipt.json) identify the two builds.

## Paired measurements

Medians of six fresh processes per size and mode in [60 observations](pairs.csv). Order alternates within consecutive trials. Each process warms three full operations, collects before measuring and runs eight measured operations, or four for 64 MiB. Bytes/op are process-wide managed allocations from `GC.GetTotalAllocatedBytes(true)`. Elapsed time includes both ends of the pipe and the verification work. Peak RSS covers process startup and warmup as well.

| Mode | MiB | Runtime async B/op | Compiler pooled B/op | Runtime ms/op | Compiler ms/op | Runtime peak RSS bytes | Compiler peak RSS bytes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Stream | 2 | 27,579.5 | 13,044 | 11.519 | 11.415 | 53,803,008 | 53,995,520 |
| Stream | 8 | 122,713 | 52,491 | 48.838 | 48.920 | 55,044,096 | 54,841,344 |
| Stream | 64 | 955,905 | 403,208 | 393.358 | 394.204 | 60,424,192 | 56,936,448 |
| Object graph | 2 | 4,352,048 | 4,333,596 | 6.177 | 6.347 | 80,660,480 | 80,680,960 |
| Object graph | 8 | 17,036,233.5 | 16,960,975 | 28.220 | 29.272 | 114,585,600 | 114,843,648 |

At 64 MiB the compiler variant allocated **57.8% less**. Elapsed time increased 0.2%. At 8 MiB the graph path saved 0.44% and took 3.7% longer. These small timing differences do not establish a throughput improvement. The package defaults to the lower-allocation variant. Apply `-p:UseRuntimeAsync=true` to compare on later SDKs. See the [runtime pooling discussion](https://github.com/dotnet/runtime/issues/129004).

- Stream mode produces XML in reusable 16 KiB blocks, compresses and decodes through a pipe with 32/16 KiB pause/resume thresholds, then compares independent incremental SHA-256 digests. No measured collections occurred. Peak simultaneous compressed pipe rentals were at most 65,536 bytes and the largest decoded borrow was 16,384 bytes. All outstanding wire rentals were returned.
- Graph mode compares every string after a generated `SerializeAsync` → compression → decompression → `DeserializeAsync` round trip. At 8 MiB the medians were 15 Gen0, 12 Gen1 and two Gen2 collections per eight operations for each variant. Original and reconstructed UTF-16 graphs grow with the payload. Bounded transport storage does not bound those objects, a retained token or process RSS.
- [An independent sweep](observations.csv) adds 4 and 16 MiB points. The Release probe also executed a generated 2 MiB round trip from fully trimmed and Native AOT Linux x64 publishes. Those smoke tests cover this specific context. The JIT test suite ran on Debug and Release with both async settings.

## Allocation sites

Separate `dotnet-trace collect --profile gc-verbose` runs used `stream 64 10` on CPU 6. Of 109 sampled allocation ticks with runtime async, 44 had a 200-byte object at `AsyncHelpers.AllocContinuation → ZstandardPipeReader.ReadAsync` and 21 a 112-byte object at `AsyncHelpers.AllocContinuation → ZstandardPipeWriter.TransferAsync`. Neither site appeared among the 54 compiler-variant ticks. Both traces sampled 96-byte continuations in the probe's `ObservedReader.ReadAsync` and 64-byte continuations in its sender. The custom counting pool also creates a 32-byte lease per rental. The counts are samples, not exact allocation counts. Neither trace reported lost events. Only the untraced process results above measure total B/op.

## Reproduce

From the repository root on Linux, use a fresh absolute output directory outside the checkout and an available CPU. The script packs locally, compiles one client, replaces the compression DLL in a second copy, compares every shared DLL and checks each child exit and wire rental balance. It requires NuGet dependencies to be available, `unzip`, `strings` and `taskset`.

```sh
dotnet test tests/System.Text.Xml.Compression.Tests -c Release
dotnet test tests/System.Text.Xml.Compression.Tests -c Release -p:UseRuntimeAsync=true
bash docs/evidence/p10/pipes/measure.sh "$output" 2
```

The probe expects `stream|graph`, size in MiB and operation count. For a separate allocation trace use the following in the output directory, changing `compiler` to `runtime` for the other assembly. The runtime reports allocation samples through EventPipe. Use the stack frame immediately above `AsyncHelpers.AllocContinuation` to assign the site.

```sh
DOTNET_GCHeapHardLimit=8000000 DOTNET_PROCESSOR_COUNT=1 DOTNET_gcServer=0 \
  taskset -c 6 dotnet-trace collect --profile gc-verbose --output compiler.nettrace --show-child-io \
  -- dotnet compiler/PipeMemory.dll stream 64 10
```
