# Performance probes

## End-to-End ASP.NET Core & CoreWCF Request Pipeline Baseline (`912c56c`, `#456` / `#457` / `#458` / `#459` / `#460` / `#461`)

**Measured source:** `912c56c` (Release build `-c Release`, `0 Warning(s) / 0 Error(s)`, after landing the consolidated two-tier buffered + streaming architecture: `Utf8XmlWriter` + `XmlEncodedText`, zero-alloc `Utf8XmlTokenReader`, incremental `SerializeAsync(PipeWriter)` / `DeserializeAsync(PipeReader)`, direct UTF-8 JIT-compiled `ReflectionFastWrite` / `ReflectionFastRead`, and ASP.NET Core / CoreWCF `PipeReader`/`PipeWriter` + `XmlSerializerContext` wiring).

**Environment:** SDK `10.0.300`, runtime `.NET 10.0.8` `X64 RyuJIT`, Linux CachyOS `x86_64`, `DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1`, loopback Kestrel HTTP/1.1 (`AllowSynchronousIO = false`) and CoreWCF `BasicHttpBinding` (`MaxReceivedMessageSize = 64 MiB`).

**Reproducible harness & preflight gate:**
- Preflight correctness gate (runs in CI via `corewcf-adapter`):
  ```bash
  dotnet run --project benchmarks/System.Text.Xml.IntegrationBenchmarks/System.Text.Xml.IntegrationBenchmarks.csproj -c Release -- --e2e-verify
  ```
- Controlled Release measurement run (45 rows):
  ```bash
  dotnet run --project benchmarks/System.Text.Xml.IntegrationBenchmarks/System.Text.Xml.IntegrationBenchmarks.csproj -c Release -- --run-all --commit "$(git rev-parse --short HEAD)" --csv docs/evidence/e2e-aspnetcore-corewcf-summary.csv
  ```
- **Baseline CSV (45 rows):** [e2e-aspnetcore-corewcf-summary.csv](evidence/e2e-aspnetcore-corewcf-summary.csv) (SHA-256 `fadef84f3cf135d1cf912616047bc575e2594897dd0f916703bca19c409a1eaf`).

### 1. ASP.NET Core MVC E2E (`Kestrel` loopback HTTP/1.1, `AllowSynchronousIO = false`)

Compares `AddXmlSerializerFormatters()` (**native** `System.Xml`), `AddSystemTextXmlFormatters()` (**stx-reflection**), and `AddSystemTextXmlFormatters(E2eXmlContext.Default)` (**stx-sourcegen**) across identical XML wire payloads (`E2eFlatDto` ~200 B, `E2eOrderDto` with 10 / 256 / 7,500 (~1.1 MiB) / 75,000 (~11 MiB) lines). Peak RSS (`VmHWM` KiB) is measured in separate isolated child processes per `(mode, payload, operation)`.

| Workload | Op (`c`) | Native (`req/s` / `p50` / `B/req`) | STX Reflection (`req/s` / `vs Native` / `p50` / `B/req`) | STX Source-Gen (`req/s` / `vs Native` / `p50` / `B/req`) | Isolated Peak RSS (`Native` / `Refl` / `Gen` KiB) |
| --- | --- | ---: | ---: | ---: | ---: |
| `flat` (~200 B) | POST (`c=1`) | `4,908.7` / `0.195 ms` / `38,558 B` | **`14,568.4` (`2.97×`)** / `0.065 ms` / **`6,897 B` (`0.18×`)** | **`18,512.7` (`3.77×`)** / `0.053 ms` / **`7,873 B` (`0.20×`)** | — |
| `flat` (~200 B) | POST (`c=4`) | `17,029.3` / `0.224 ms` / `38,589 B` | **`58,451.3` (`3.43×`)** / `0.066 ms` / **`6,902 B` (`0.18×`)** | **`64,293.1` (`3.78×`)** / `0.060 ms` / **`7,873 B` (`0.20×`)** | — |
| `order-10` (~1.7 KB) | POST (`c=1`) | `3,670.2` / `0.263 ms` / `46,562 B` | **`13,571.5` (`3.70×`)** / `0.072 ms` / **`9,451 B` (`0.20×`)** | **`9,065.4` (`2.47×`)** / `0.105 ms` / **`26,195 B` (`0.56×`)** | — |
| `order-10` (~1.7 KB) | GET (`c=1`) | `6,138.8` / `0.159 ms` / `22,041 B` | **`18,678.9` (`3.04×`)** / `0.053 ms` / **`6,457 B` (`0.29×`)** | **`16,925.7` (`2.76×`)** / `0.059 ms` / **`8,409 B` (`0.38×`)** | — |
| `order-256` (~38 KB) | POST (`c=1`) | `297.7` / `3.316 ms` / `242,017 B` | **`649.8` (`2.18×`)** / `1.147 ms` / `396,904 B` (`1.64×`) | **`952.3` (`3.20×`)** / `1.004 ms` / `396,867 B` (`1.64×`) | — |
| `order-256` (~38 KB) | GET (`c=1`) | `1,999.9` / `0.438 ms` / `32,361 B` | **`2,652.1` (`1.33×`)** / `0.362 ms` / **`28,798 B` (`0.89×`)** | **`2,663.2` (`1.33×`)** / `0.352 ms` / **`28,755 B` (`0.89×`)** | — |
| `order-1mb` (~1.1 MiB) | POST (`c=1`) | `23.6` / `42.142 ms` / `5.51 MB` | **`34.6` (`1.47×`)** / `28.590 ms` / `11.32 MB` (`2.06×`) | **`34.9` (`1.48×`)** / `28.650 ms` / `11.32 MB` (`2.06×`) | `125,468` / `130,424` / `130,004` |
| `order-1mb` (~1.1 MiB) | GET (`c=1`) | `238.9` / `4.151 ms` / `271 KB` | `111.8` (`0.47×`) / `8.878 ms` / `628 KB` (`2.32×`) | `110.8` (`0.46×`) / `8.895 ms` / `627 KB` (`2.32×`) | `101,312` / `106,356` / `104,396` |
| `order-10mb` (~11 MiB) | POST (`c=1`) | `2.2` / `451.029 ms` / `55.37 MB` | **`3.2` (`1.41×`)** / `314.161 ms` / `113.91 MB` (`2.06×`) | **`3.3` (`1.47×`)** / `302.771 ms` / `113.92 MB` (`2.06×`) | `232,704` / **`209,932`** / **`210,904`** |
| `order-10mb` (~11 MiB) | GET (`c=1`) | `24.9` / `40.019 ms` / `2.48 MB` | `11.1` (`0.45×`) / `89.992 ms` / `6.21 MB` (`2.50×`) | `10.9` (`0.44×`) / `90.409 ms` / `6.21 MB` (`2.50×`) | `125,084` / `137,688` / `135,912` |

### 2. CoreWCF SOAP E2E (`BasicHttpBinding` loopback HTTP/1.1, `AllowSynchronousIO = false`)

Compares stock CoreWCF `[XmlSerializerFormat]` (**native** `System.Xml`), `[UseSystemTextXml]` (**stx-reflection**), and `[UseSystemTextXml(typeof(E2eXmlContext))]` (**stx-sourcegen**) with isolated single-mode hosts and server-isolated SOAP 1.1 HTTP POST requests (plus stock `System.ServiceModel.ChannelFactory<T>` interop verified in `--e2e-verify`).

| Workload | Op (`c`) | Native (`req/s` / `p50` / `B/req`) | STX Reflection (`req/s` / `vs Native` / `p50` / `B/req`) | STX Source-Gen (`req/s` / `vs Native` / `p50` / `B/req`) | Isolated Peak RSS (`Native` / `Refl` / `Gen` KiB) |
| --- | --- | ---: | ---: | ---: | ---: |
| `flat` (~367 B) | SOAP (`c=1`) | `8,191.2` / `0.118 ms` / `18,572 B` | **`10,050.4` (`1.23×`)** / `0.098 ms` / **`16,073 B` (`0.87×`)** | **`16,997.4` (`2.08×`)** / `0.058 ms` / **`15,740 B` (`0.85×`)** | — |
| `flat` (~367 B) | SOAP (`c=4`) | `29,379.3` / `0.128 ms` / `18,698 B` | **`37,010.5` (`1.26×`)** / `0.102 ms` / **`15,900 B` (`0.85×`)** | **`54,862.7` (`1.87×`)** / `0.068 ms` / **`15,637 B` (`0.84×`)** | — |
| `order-10` (~1.9 KB) | SOAP (`c=1`) | `7,014.2` / `0.140 ms` / `25,583 B` | `6,559.7` (`0.94×`) / `0.147 ms` / `28,654 B` (`1.12×`) | `6,308.6` (`0.90×`) / `0.148 ms` / `34,790 B` (`1.36×`) | — |
| `order-256` (~39 KB) | SOAP (`c=1`) | `1,646.4` / `0.519 ms` / `204,995 B` | `1,059.7` (`0.64×`) / `0.879 ms` / `300,139 B` (`1.46×`) | `738.8` (`0.45×`) / `1.289 ms` / `348,718 B` (`1.70×`) | — |
| `order-1mb` (~1.1 MiB) | SOAP (`c=1`) | `85.9` / `10.871 ms` / `10.08 MB` | `41.7` (`0.48×`) / `23.484 ms` / `17.74 MB` (`1.76×`) | `27.5` (`0.32×`) / `36.263 ms` / `18.67 MB` (`1.85×`) | `137,384` / `167,928` / `163,900` |

### Key E2E Takeaways & Next Optimization Targets
1. **ASP.NET Core buffered & RPC workloads (`flat`, `order-10`, `order-256`, and `1 MiB` / `10 MiB` POST uploads):** `System.Text.Xml` delivers **`1.33× – 3.78×` higher request throughput** (`64,293 req/s` at `c=4` vs Native's `17,029 req/s`) and **`5×` lower per-request allocations** (`0.18× – 0.29×`) on small/medium HTTP workloads while keeping `AllowSynchronousIO = false`, flat ~`133–134 MiB` isolated peak RSS on `10 MiB` streaming GET responses, and **`~22 MiB` lower isolated peak RSS than Native** on `10 MiB` POST uploads (`205.0–206.0 MiB` vs Native `227.3 MiB`).
2. **CoreWCF small SOAP RPC (`flat`):** STX delivers **`1.23×–1.26×` (reflection) and `1.87×–2.08×` (source-gen)** higher throughput (`54,863 req/s` at `c=4` vs Native's `29,379 req/s`) at `0.84×–0.87×` Native allocations.
3. **Identified follow-up optimization hotspots revealed by E2E measurement:**
   - **Large (>16 KiB) streaming GET responses (`order-1mb`/`order-10mb` GET, `0.44×–0.47×` Native):** Exceeding `DefaultBufferSize` routes from the single-flush fast path into `WriteRootStreamingAsync` (`FifthEditionXmlWriter` + per-scalar `Scalar.FormatDeclared` string allocations). Writing streaming chunks directly through `FastUtf8Buffer`/`Utf8XmlWriter` with `TryFormatAsciiUtf8` will bring 1–10 MiB streaming GETs above Native's `270 MiB/s`.
   - **Source-generator `[XmlArrayItem]` fast-path emission (`order-10` POST `stx-sourcegen` `2.47×` vs `stx-reflection` `3.70×`):** `XmlSerializerGenerator` currently declines fast-path emission for properties carrying `[XmlArrayItem]`; supporting `[XmlArrayItem]` in generated fast readers/writers will bring `stx-sourcegen` above `stx-reflection` on WCF/BCL-shaped array contracts.
   - **CoreWCF large SOAP collections (`order-256`/`order-1mb`, `0.32×–0.64×` Native):** Bridging `XmlDictionaryReader`/`XmlDictionaryWriter` through UTF-8 buffers currently decodes UTF-16 element/value strings on every item; streaming UTF-8 directly over CoreWCF's `XmlDictionaryWriter`/`XmlDictionaryReader` byte/raw surfaces (or `Utf8XmlTokenReader` UTF-8 dictionary lookups) will remove the double-pass overhead on multi-thousand-item SOAP payloads.

## Post-R3 `DefaultJob` (`N >= 12`) steady-state qualified baseline (`0fb3f61`, `#5` / `#285` / `#450`)

**Measured source:** `0fb3f6108f3b8040d35b82b07d92d6527f32f4b3` (Release build `System.Text.Xml.slnx -c Release`, 0 warnings / 0 errors; all 7 benchmark verify switches pass).

**Environment:** SDK `10.0.300`, runtime `.NET 10.0.8 (10.0.8, 10.0.826.23019)` `X64 RyuJIT x86-64-v3`, Concurrent Workstation GC, Linux CachyOS `7.3.6-3-cachyos x86_64`, AMD Ryzen 9 5900X (`12 cores / 24 logical`, CPU governor `performance`), sequential CPU 2 affinity (`taskset -c 2`), `DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1`, BDN `DefaultJob`. Observed child Core SHA-256 across all 187 cases: `B6F9BE40997E85DD30B82A26F7BEB1E5F4559D2876F5CA8CE001C380F0EE9295`.

**Derived 187-row CSV (14 families):** [p4-r3-defaultjob-summary.csv](evidence/p4-r3-defaultjob-summary.csv) (SHA-256 `60c9ab47821a5c331a5704e266397fbc0bc0fb5d9828d7aaf4d0cc74b5ba8cc1`).

- **Sample & variance qualification:** All **187/187** unique cases retained `N >= 12` steady-state iterations (`N = 12–99`). **184/187** cases achieved `sample SD / mean <= 5%`. Three long-running/cache-sensitive rows exceeded `5%` slightly while retaining `N = 85–99` and tight 99.9% CI margins (`<= 2.13%`): `LongTextBench.NativeRead(Plain)` (`5.44%`, `N=86`, CI `±2.00%`), `LongTextBench.ReflectionWrite(Plain)` (`5.39%`, `N=85`, CI `±2.00%`), and `NamespaceTokenBench.PublicSequenceRead(10000)` (`6.25%`, `N=99`, CI `±2.13%`). Every comparable family uses its own same-batch `Native*` comparator (`mean_ratio = 1.0`, `alloc_ratio = 1.0`).

**Optimizations landed between `507f78d` and `0fb3f61`:**

1. **Fast-path write scalar expansion (`#450`, PR `#451`, `62d9976`):** Expanded `FastUtf8Buffer.WriteFormat` and `XmlSerializerGenerator.IsWriteSupportedScalar` to cover `long`, `float`, `decimal`, `DateTime`, `DateTimeOffset`, `TimeSpan`, and `Guid`, moving `NestedBench.GeneratedDefaultWrite` (`Order`) onto the one-pass UTF-8 fast path.
2. **`XmlByteReader` reflection-read allocation fix (`#5`, PR `#452`, `a402cb0`):** Converted `ElementFrame`/`AttributeInfo` to `readonly record struct`, eliminated per-element scratch collections, atomized element/attribute names directly from UTF-8 (`ReaderAtomTable.AddUtf8`), matched end tags without decoding, used pairwise duplicate checks for `<= 8` attributes, and replaced multi-pass unescaping with single-pass stack/pooled UTF-8 decoding (also fixing astral character-reference corruption).
3. **Streaming `IBufferWriter<byte>` / `Stream` / `string` `TrySerialize` & `XmlSerializerContext.Options` caching (`#5`, PR `#453`, `ef511b1`):** Added `TrySerialize(Type, object?, IBufferWriter<byte>)`, `TrySerialize(Type, object?, Stream)`, and `TrySerializeToString(Type, object?, out string?)` backed by chunk-safe `FastUtf8Buffer.CopyTo(IBufferWriter<byte>)` and `ToUtf16String()`, eliminating intermediate `byte[]` allocations on stream and string writes; cached `_resolvedOptions` via `Volatile.Read`/`Volatile.Write` on `XmlSerializerContext.Options`, removing a hidden `64 B` per-access closure allocation from `LazyInitializer.EnsureInitialized`.
4. **Generalized reflection & metadata write optimization (`#5` / `#285`, PR `#454`, `0fb3f61`):** Lazy-allocated writer scratch/namespace/context collections and added zero-namespace/zero-context fast paths with exact O(1) work-budget accounting in `FifthEditionXmlWriter` and `Utf8XmlWriter`; pooled `BorrowedSink` buffers via `ArrayPool<byte>.Shared`; added SIMD `ValidateCharacters` (`ushort` cast, `0 B`), SIMD ASCII validation/encoding, and stack-first non-ASCII escaping; added shared ASCII UTF-8 scalar formatting (`Scalar.TryFormatAsciiUtf8`), precomputed `XmlTypeInfo`/`XmlPropertyInfo` metadata arrays and scalar flags, and fast paths for scalar elements, `object[]`, and exact `Dictionary<string, int>` / `Dictionary<string, string>` in `XmlSerializer.WriteElement`.

### 1. Generated one-pass fast path (`DefaultJob`, `0fb3f61`)

| Benchmark (`GeneratedDefault*`) | `0fb3f61` Mean / Alloc | Throughput | Same-run Native | Ratio vs Native |
| --- | ---: | ---: | ---: | ---: |
| `FlatBench.GeneratedDefaultWrite` (`byte[]`) | **`76.5 ns` / `96 B`** | `860.3 MiB/s` (`13.07M docs/s`) | `618.1 ns` / `8,296 B` | **`0.124×` time, `0.012×` alloc** |
| `FlatBench.GeneratedDefaultRead` (`byte[]`) | **`314.1 ns` / `384 B`** | `209.5 MiB/s` (`3.18M docs/s`) | `1,490.4 ns` / `4,368 B` | **`0.211×` time, `0.088×` alloc** |
| `BorrowedFlatBench.GeneratedDefaultWrite` (`Stream`) | **`78.8 ns` / `0 B`** | `835.5 MiB/s` (`12.70M docs/s`) | `599.5 ns` / `7,856 B` | **`0.131×` time, `0.000×` alloc** |
| `StringFlatBench.GeneratedDefaultWrite` (`string`) | **`112.8 ns` / `160 B`** | `8.87M docs/s` | `785.5 ns` / `14,680 B` | **`0.144×` time, `0.011×` alloc** |
| `NestedBench.GeneratedDefaultWrite(Items=3)` | **`660.0 ns` / `520 B`** | `713.8 MiB/s` | `2.293 µs` / `9,192 B` | **`0.288×` time, `0.057×` alloc** |
| `NestedBench.GeneratedDefaultRead(Items=3)` | **`1.844 µs` / `1,888 B`** | `255.5 MiB/s` | `5.599 µs` / `8,320 B` | **`0.329×` time, `0.227×` alloc** |
| `NestedBench.GeneratedDefaultWrite(Items=10)` | **`1.343 µs` / `936 B`** | `644.7 MiB/s` | `4.414 µs` / `10,248 B` | **`0.304×` time, `0.091×` alloc** |
| `NestedBench.GeneratedDefaultRead(Items=10)` | **`3.559 µs` / `3,888 B`** | `243.3 MiB/s` | `9.474 µs` / `10,656 B` | **`0.376×` time, `0.365×` alloc** |
| `NestedBench.GeneratedDefaultWrite(Items=256)` | **`30.979 µs` / `19,840 B`** | `610.0 MiB/s` | `77.398 µs` / `79,168 B` | **`0.400×` time, `0.251×` alloc** |
| `NestedBench.GeneratedDefaultRead(Items=256)` | **`86.485 µs` / `120,112 B`** | `218.5 MiB/s` | `153.160 µs` / `61,784 B` | **`0.565×` time**, `1.944×` alloc |
| `NestedBench.GeneratedDefaultWrite(Items=32768)` | **`4.415 ms` / `2.51 MiB`** | `568.6 MiB/s` | `11.589 ms` / `10.75 MiB` | **`0.381×` time, `0.234×` alloc** |
| `NestedBench.GeneratedDefaultRead(Items=32768)` | **`20.769 ms` / `14.74 MiB`** | `120.9 MiB/s` | `22.333 ms` / `5.52 MiB` | **`0.930×` time**, `2.670×` alloc |
| `BorrowedNestedBench.GeneratedDefaultWrite(Items=3)` | **`617.3 ns` / `0 B`** | `763.1 MiB/s` | `2.248 µs` / `8,088 B` | **`0.275×` time, `0.000×` alloc** |
| `BorrowedNestedBench.GeneratedDefaultWrite(Items=10)` | **`1.329 µs` / `0 B`** | `651.5 MiB/s` | `4.294 µs` / `8,312 B` | **`0.310×` time, `0.000×` alloc** |
| `StringNestedBench.GeneratedDefaultWrite(Items=3)` | **`709.8 ns` / `1,016 B`** | `1.41M docs/s` | `2.410 µs` / `16,624 B` | **`0.295×` time, `0.061×` alloc** |
| `StringNestedBench.GeneratedDefaultWrite(Items=10)` | **`1.443 µs` / `1,840 B`** | `692.9K docs/s` | `4.518 µs` / `18,496 B` | **`0.319×` time, `0.099×` alloc** |
| `LongTextBench.GeneratedDefaultWrite(Plain)` | **`1.633 µs` / `10,072 B`** | `5,863.6 MiB/s` | `5.909 µs` / `36,472 B` | **`0.276×` time, `0.276×` alloc** |
| `LongTextBench.GeneratedDefaultRead(Plain)` | **`1.619 µs` / `20,120 B`** | `5,916.4 MiB/s` | `13.791 µs` / `92,816 B` | **`0.117×` time, `0.217×` alloc** |
| `LongTextBench.GeneratedDefaultWrite(Unicode)` | **`12.165 µs` / `17,568 B`** | `1,375.2 MiB/s` | `30.887 µs` / `68,584 B` | **`0.394×` time, `0.256×` alloc** |
| `LongTextBench.GeneratedDefaultWrite(Escaped)` | `44.428 µs` / **`27,568 B`** | `591.2 MiB/s` | `24.272 µs` / `127,784 B` | `1.830×` time, **`0.216×` alloc** |

### 2. Reflection & metadata write and read optimization (`#5` / `#285`, `DefaultJob`, `0fb3f61`)

| Benchmark (`Reflection*` / `GeneratedMetadata*`) | `507f78d` Alloc (`B/op`) | `0fb3f61` Mean (`Refl` / `Meta`) | `0fb3f61` Alloc (`B/op`) | Alloc Delta vs `507f78d` | Same-run Native Ratio (`Refl` / `Meta`) |
| --- | ---: | ---: | ---: | ---: | ---: |
| `FlatBench` Write (`byte[]`) | `3,144` / `3,208` | `1.211 µs` / `1.143 µs` | **`1,264 B`** | **`-59.8%` / `-60.6%`** | `1.96×` / `1.85×` time, **`0.152×` alloc** |
| `FlatBench` Read (`byte[]`) | `8,272` / `8,336` | `3.143 µs` / `3.075 µs` | **`5,792 B`** | **`-30.0%` / `-30.5%`** | `2.11×` / `2.06×` time, `1.326×` alloc |
| `BorrowedFlatBench` Write (`Stream`) | — | `1.198 µs` / `1.178 µs` | **`872 B`** | — | `2.00×` / `1.97×` time, **`0.111×` alloc** |
| `StringFlatBench` Write (`string`) | — | `1.571 µs` / `1.637 µs` | **`1,832 B`** | — | `2.00×` / `2.08×` time, **`0.125×` alloc** |
| `ScalarRootBench.PublicWrite` | `2,600` | **`476.3 ns`** | **`1,144 B`** | **`-56.0%`** | `1.126×` time, **`0.140×` alloc** |
| `ScalarRootBench.PublicRead` | `4,936` | `1.542 µs` | **`4,232 B`** | **`-14.3%`** | `1.450×` time, `1.098×` alloc |
| `DefaultNamespaceBench` Write (`Refl`/`Meta`) | `4,176` / `4,240` | `2.306 µs` / `2.283 µs` | **`3,424 B`** | **`-18.0%` / `-19.2%`** | `3.40×` / `3.37×` time, **`0.412×` alloc** |
| `DefaultNamespaceBench.GeneratedDefaultWrite` | `2,696` | `1.368 µs` | **`1,968 B`** | **`-27.0%`** | `2.018×` time, **`0.237×` alloc** |
| `DefaultNamespaceBench` Read (`Refl`/`Meta`) | `9,624` / `9,688` | `3.850 µs` / `3.779 µs` | **`6,824 B`** | **`-29.1%` / `-29.6%`** | `2.28×` / `2.23×` time, `1.481×` alloc |
| `NestedBench(Items=10)` Write | `10,880` / `10,944` | `15.098 µs` / `14.138 µs` | **`4,752 B`** | **`-56.3%` / `-56.6%`** | `3.42×` / `3.20×` time, **`0.464×` alloc** |
| `NestedBench(Items=10)` Read | `50,680` / `50,744` | `26.529 µs` / `24.689 µs` | **`14,440 B`** | **`-71.5%` / `-71.5%`** | `2.80×` / `2.61×` time, `1.355×` alloc |
| `NestedBench(Items=256)` Write | `176,136` / `176,200` | `279.8 µs` / `267.8 µs` | **`105,144 B`** | **`-40.3%` / `-40.3%`** | `3.62×` / `3.46×` time, `1.328×` alloc |
| `NestedBench(Items=256)` Read | `942,432` / `942,497` | `451.7 µs` / `456.0 µs` | **`130,256 B`** | **`-86.2%` / `-86.2%`** | `2.95×` / `2.98×` time, `2.108×` alloc |
| `LongTextBench(Plain)` Write | `44,344` / `44,408` | **`2.705 µs` / `2.696 µs`** | **`30,392 B`** | **`-31.5%` / `-31.6%`** | **`0.458×` / `0.456×` time, `0.833×` alloc** |
| `LongTextBench(Escaped)` Write | `123,328` / `123,392` | `29.22 µs` / `30.95 µs` | **`121,688 B`** | `-1.3%` / `-1.4%` | `1.20×` / `1.28×` time, **`0.952×` alloc** |
| `LongTextBench(Escaped)` Read | `932,904` / `932,968` | `215.9 µs` / `216.6 µs` | **`71,880 B`** | **`-92.3%` / `-92.3%`** | `3.70×` / `3.72×` time, **`0.854×` alloc** |
| `LongTextBench(Unicode)` Write | `100,272` / `100,336` | **`18.334 µs` / `18.321 µs`** | **`86,320 B`** | **`-13.9%` / `-14.0%`** | **`0.594×` / `0.593×` time**, `1.259×` alloc |
| `DictionaryBench(Entries=4)` Write | `4,720` / `4,784` | `4.156 µs` / `3.906 µs` | **`2,328 B`** | **`-50.7%` / `-51.3%`** | non-comparable |
| `DictionaryBench(Entries=4)` Read | `18,624` / `18,688` | `6.879 µs` / `6.681 µs` | **`7,920 B`** | **`-57.5%` / `-57.6%`** | non-comparable |
| `DictionaryBench(Entries=256)` Write | `89,288` / `89,352` | `191.0 µs` / `189.3 µs` | **`49,040 B`** | **`-45.1%` / `-45.1%`** | non-comparable |
| `DictionaryBench(Entries=256)` Read | `778,528` / `778,592` | `270.5 µs` / `272.1 µs` | **`90,448 B`** | **`-88.4%` / `-88.4%`** | non-comparable |
| `DictionaryBench(Entries=4096)` Write | `1,387,031` / `1,387,095` | `3.176 ms` / `3.149 ms` | **`763,106 B`** | **`-45.0%` / `-45.0%`** | non-comparable |
| `DictionaryBench(Entries=4096)` Read | `12,458,556` / `12,458,620` | `4.226 ms` / `4.474 ms` | **`1,448,556 B`** | **`-88.4%` / `-88.4%`** | non-comparable |

### 3. Token & suspended async families (`DefaultJob`, `0fb3f61`)

| Benchmark | `0fb3f61` Mean / Alloc | Throughput | Comparator | Ratio vs Comparator |
| --- | ---: | ---: | --- | ---: |
| `NamespaceTokenBench.PublicSpanRead(100000)` | **`125.799 ms` / `57.97 MiB`** | `81.9 MiB/s` | `public-span` (no native push peer; faster & smaller than `NativeStreamRead` `141.467 ms` / `68.67 MiB`) | `1.000×` |
| `NamespaceTokenBench.PublicSequenceRead(100000)` | `134.531 ms` / `57.97 MiB` | `76.6 MiB/s` | `PublicSpanRead(100000)` | `1.069×` time, `1.000×` alloc |
| `NamespaceTokenBench.PublicStreamRead(100000)` | `152.664 ms` / `71.52 MiB` | `67.5 MiB/s` | `NativeStreamRead(100000)` (`141.467 ms` / `68.67 MiB`) | `1.079×` time, `1.041×` alloc |
| `NamespaceTokenBench.PublicWrite(100000)` | `71.007 ms` / `42.30 MiB` | `145.1 MiB/s` | `NativeWrite(100000)` (`23.007 ms` / `34.31 MiB`) | `3.086×` time, `1.233×` alloc |
| `NamespaceTokenBench.PublicStreamWrite(100000)` | `89.898 ms` / `42.30 MiB` | `114.6 MiB/s` | `NativeWrite(100000)` (sync peer vs async completed stream) | `3.907×` time, `1.233×` alloc |
| `SuspendedTokenReadBench.PublicRead` | **`158.621 µs` / `132,040 B`** | `104.1 MiB/s` | `NativeRead` (`217.565 µs` / `419,246 B`, synthetic async) | **`0.729×` time, `0.315×` alloc** |
| `SuspendedTokenWriteBench.PublicWrite` | `136.498 µs` / **`19,912 B`** | `121.0 MiB/s` | `NativeWrite` (`55.880 µs` / `85,280 B`, synthetic async) | `2.443×` time, **`0.233×` alloc** |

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

- Closed/delivered foundation & verified baselines: `#156` durable harness, `#157`/`#158`/`#159` finite token/object/profiling witnesses, `#409–#416` & `#450` (PR `#451`) generated one-pass fast path (`FlatBench`, `NestedBench`, `LongTextBench` `GeneratedDefault`), `#263–#274` / `#424–#429` UTF-8 token optimizations, `#284` & PR `#452` (`XmlByteReader` span reflection reader), PR `#453` (streaming `IBufferWriter<byte>` / `Stream` / `string` `TrySerialize` + `XmlSerializerContext.Options` caching), PR `#454` (`#285` generalized reflection/metadata write optimization), and the `0fb3f61` full `DefaultJob` (`N >= 12`) 187-case steady-state baseline ([p4-r3-defaultjob-summary.csv](evidence/p4-r3-defaultjob-summary.csv)).
- Open long-term infrastructure (`#160` / `#5`): automated dedicated-hardware `DefaultJob` CI runner integration.
- Coordinated with deferred **P7 (`#130`/`#138`)**: `.NET 11` runtime-async evaluations, true physical async transport/backpressure benchmarks, and NativeAOT publish-and-run throughput baselines.
