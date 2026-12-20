# System.Text.Xml TechEmpower Serialization Benchmark

Compares `System.Text.Xml` (`Utf8XmlWriter`, source-generated `XmlSerializer`, reflection `XmlSerializer`) head-to-head against `System.Text.Json`, BCL `System.Xml.Serialization.XmlSerializer`, and `DataContractSerializer` under TechEmpower rules (fresh object instantiated per request/iteration, `Content-Type`/`Server`/`Date` headers, non-pipelined HTTP/1.1 keep-alive).

## Payloads

1. **`hello-32` (compact TFB payload):** `{"message":"Hello, World!"}` (`27 B`) vs `<message>Hello, World!</message>` (`32 B`, `[XmlText]`).
2. **`hello-51` (element-wrapped XML):** `<Message><message>Hello, World!</message></Message>` (`51 B`, includes `DataContractSerializer`).
3. **`queries-20` & `fortunes`:** 20 `World` rows and 13 canonical TFB rows with `<script>` escaping and Unicode.
4. **Heavy ISO 20022 financial payloads:** `camt053-1`, `camt053-10`, `pain001-10`, and `camt053-100` (in-process).

## Modes & CCD-Aware CPU Pinning

- On dual-CCD Ryzen 9 5900X (`lscpu -e=CPU,CORE,SOCKET,CACHE`), pin the Kestrel server to **CCD 0** (`0-5,12-17`, 6 cores / 12 threads) and the load generator to **CCD 1** (`6-11,18-23`, 6 cores / 12 threads) so server and client never share SMT siblings or L3 cache.
- Built-in suites: `--suite inproc`, `--suite http` (sweeps `64,128,256,512` connections on core `hello` endpoints + `128` on the payload ladder), `--suite mvc`, or `--suite all`.
- **MVC warmup:** `--suite mvc` (and MVC inside `--suite all`) defaults to a `6000 ms` warmup via `--mvc-warmup-ms <ms>` (falling back to explicit `--warmup-ms` if provided, otherwise `6000 ms`).
- **GC configuration & `.NET 10` telemetry notes:**
  - Child Kestrel servers preserve the caller's `DOTNET_gcServer` value when already set and default to `DOTNET_gcServer=1` when unset.
  - In-process benchmarks measure per-thread allocation deltas via `GC.GetAllocatedBytesForCurrentThread()` (summed across `LongRunning` workers when `threads > 1`).
  - On `.NET 10.0.x` with Server GC and DATAS enabled (`DOTNET_GCDynamicAdaptationMode!=0`), known issue `dotnet/runtime#118826` can corrupt process-wide `/__metrics` allocation deltas. Pass `DOTNET_GCDynamicAdaptationMode=0` for HTTP/MVC runs on `.NET 10`; negative deltas are never silently clamped and are reported as `INVALID` in console tables (empty cell in CSV) with a stderr warning.

```bash
dotnet build benchmarks/System.Text.Xml.TechEmpowerBenchmarks/System.Text.Xml.TechEmpowerBenchmarks.csproj -c Release

# Verify exact wire outputs, headers, and round-trips
dotnet benchmarks/System.Text.Xml.TechEmpowerBenchmarks/bin/Release/net11.0/System.Text.Xml.TechEmpowerBenchmarks.dll --verify

# CCD-isolated split-process TechEmpower HTTP sweep (Ryzen 9 5900X)
DOTNET_gcServer=1 taskset -c 6-11,18-23 \
  dotnet benchmarks/System.Text.Xml.TechEmpowerBenchmarks/bin/Release/net11.0/System.Text.Xml.TechEmpowerBenchmarks.dll \
  --suite http --server-cpus 0-5,12-17 --sweep-connections 64,128,256,512 --ladder-connections 128 \
  --warmup-ms 1000 --duration-ms 2000 --csv artifacts/techempower-http-net11.csv

# External wrk usage (with CCD-aware taskset)
DOTNET_gcServer=1 taskset -c 0-5,12-17 \
  dotnet benchmarks/System.Text.Xml.TechEmpowerBenchmarks/bin/Release/net11.0/System.Text.Xml.TechEmpowerBenchmarks.dll \
  --serve-only --urls http://127.0.0.1:8080

for path in /json /xml-stx /xml-stx-elem /xml-bcl /camt053/10/xml; do
  taskset -c 6-11,18-23 wrk -t8 -c128 -d10s "http://127.0.0.1:8080$path"
  for c in 64 128 256 512; do
    taskset -c 6-11,18-23 wrk -t8 -c$c -d15s --latency "http://127.0.0.1:8080$path"
  done
done
```
