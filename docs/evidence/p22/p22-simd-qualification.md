# P22 SIMD, AVX2/AVX-512 Vectorization & Throughput Qualification (`#747`–`#753`)

- **Pinned Commit:** `2fd45ae0a551b4360e61ba90bcefd3b5661107c0` (`main` post-PRs `#754` P22.1, `#755` P22.2–P22.3, `#756` P22.4–P22.5); 3-trial E2E medians and 69-byte `FlatBench`/`BorrowedFlatBench`/`StringFlatBench` BDN runs captured on `50f1c0ac` (identical `src/` tree; docs-only PR `#757` in between).
- **Host Hardware:** `AMD Ryzen 9 5900X 12-Core Processor` (12 physical / 24 logical CPUs, 62.71 GiB RAM), Linux (`CachyOS`, x64)
- **Host SIMD ISA Flags:** `SSE2`, `SSSE3`, `SSE4.1`, `SSE4.2`, `POPCNT`, `AVX`, `AVX2`, `FMA`, `BMI1`, `BMI2`, `AES`, `PCLMUL`, `SHA` (`x86-64-v3`, `VectorSize=256`). **No native AVX-512 on this host** — all `Vector512` / `Avx512BW` / `Avx512Vbmi` / `Avx512Vbmi2` kernels are guarded behind `IsSupported`, compile-verified, and algebraically audited; see [Section 5](#5-avx-512-hardware-verification-instructions) for physical AVX-512 qualification.
- **SDK & Runtimes:** `.NET SDK 11.0.101`, `.NET 10.0.8` (`SignedXml 10.0.0.0`), `.NET 11.0.1` (`SignedXml 11.0.0.0`, `IdentityModel 8.25.0.0`, `runtime-async=on` where applicable)
- **Unit Convention:** Binary size units throughout unless noted by BenchmarkDotNet (`1 KiB = 1,024 B`, `1 MiB = 1,048,576 B`).

> [!NOTE]
> **Memory-Metric Methodology:** Throughout this report we distinguish three distinct memory quantities:
> 1. **Per-operation managed GC allocations (`alloc_B/op`, `Gen0/1k`):** New heap bytes allocated per call (measures GC churn / CPU pressure).
> 2. **Streaming scratch footprint (`O(depth × width)`):** Bounded in-flight buffers held during streaming canonicalization/preflight/hashing (e.g., 4 KiB hash chunk, depth-rewound `Utf8ByteArena`, 4 KiB Base64 quartet buffer) rather than buffering a full DOM tree.
> 3. **Pooled working set & process RSS (`peak_managed_MiB`, `rss_MiB`):** High-water resident memory of the benchmark process including caller-supplied input buffers and warm `ArrayPool<T>` buckets retained across iterations.

---

## 1. End-to-End ASP.NET Core, CoreWCF SOAP & Healthcare Pipelines (38 Workloads, 3-Trial Medians)

Three full trials per workload across all 38 loopback Kestrel / ASP.NET Core MVC / CoreWCF SOAP 1.1 & 1.2 / TEFCA / Carequality / FHIR workloads (`DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_ReadyToRun=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0`), verified via `--e2e-verify` before timing.

Raw 3-trial CSV artifacts (`e2e-3trial/`):
- `.NET 10.0.8`: `e2e-3trial/net10.0-t{1,2,3}-{aspnetcore,corewcf,healthcare}.csv`
- `.NET 11.0.1`: `e2e-3trial/net11.0-t{1,2,3}-{aspnetcore,corewcf,healthcare}.csv`

### Overall Summary (Geometric Mean of 3-Trial Medians Across All 38 Workloads vs. Native XML)

| Runtime | Mode | Fewer B/req | Higher req/s | Managed B/req vs. native | Rate vs. native |
| --- | --- | ---: | ---: | ---: | ---: |
| `.NET 11.0.1` | Reflection | `31/38` | `33/38` | `0.551×` (`-44.89%`) | `1.953×` |
| `.NET 11.0.1` | **Source generation** | **`38/38`** | **`38/38`** | **`0.397×` (`-60.34%`)** | **`3.212×`** |
| `.NET 10.0.8` | Reflection | `31/38` | `32/38` | `0.575×` (`-42.54%`) | `1.851×` |
| `.NET 10.0.8` | **Source generation** | **`38/38`** | **`38/38`** | **`0.417×` (`-58.25%`)** | **`3.287×`** |

### Source Generation Grouped by Pipeline (3-Trial Medians)

| Pipeline | Cases | `.NET 11.0.1` B/req | `.NET 11.0.1` rate | `.NET 10.0.8` B/req | `.NET 10.0.8` rate |
| --- | ---: | ---: | ---: | ---: | ---: |
| ASP.NET Core MVC | 25 | `-69.93%` | `4.30×` | `-67.50%` | `4.32×` |
| CoreWCF SOAP 1.1 | 5 | `-13.98%` | `2.85×` | `-14.48%` | `2.62×` |
| CoreWCF SOAP 1.2 | 7 | `-39.77%` | `1.35×` | `-39.99%` | `1.61×` |
| FHIR HTTP client | 1 | `-54.92%` | `1.70×` | `-52.36%` | `1.63×` |

### ASP.NET Core MVC Buffer-Sizing Guidance (16 KiB Default vs. Opt-In 32 KiB)

In the earlier split-process ASP.NET Core MVC buffer sweep (216,000 requests on this same Ryzen 9 5900X host):
- Raising the server flush buffer from **16 KiB** to **32 KiB** increased throughput on `10.86 MiB` (`11.4 MB` decimal, `order-10mb`) source-generated responses by **`+5.0%`** (`.NET 11`) and **`+4.2%`** (`.NET 10`) while reducing client allocation, at the cost of **`+1,136 B/req`** (`.NET 11`) / **`+324 B/req`** (`.NET 10`) additional server allocation.
- Raising the buffer further to **64 KiB** increased server allocation in every split trial and caused multiple throughput regressions.
- **Recommendation:** Retain the **16 KiB** default across general MVC workloads; evaluate **32 KiB** opt-in only for multi-megabyte generated responses where faster completion outweighs modest server-side buffer growth.

---

## 2. `System.Text.Xml.Cryptography` Post-P22 SIMD Qualification

Raw CSV artifacts: [crypto-stages-net10.csv](crypto-stages-net10.csv), [crypto-stages-net11.csv](crypto-stages-net11.csv).

### A. Headline `16.63 MiB` Clinical XML (`clinical-16mb`, `17,436,973–17,436,977 B`)

| Operation | Runtime | Platform (`XmlDocument` / `SignedXml` / `XmlDsigExcC14NTransform`) | `System.Text.Xml.Cryptography` (`2fd45ae0`) | Speedup | GC Alloc Reduction | Process RSS |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| **Streaming Exc-C14N + SHA-256** (`Utf8Canonicalizer.ComputeDigest`) | `.NET 11.0.1` | `435.94 ms` · `674.16 MiB` (`4,333 Gen0/1k`) · `953.3 MiB` RSS | **`78.96 ms` · `2.81 KiB` (`2,882 B`, `0 Gen0`)** | **5.52× faster** | **245,285× less GC alloc** | `466.2 MiB` (**2.04× lower**) |
| **Streaming Exc-C14N + SHA-256** (`Utf8Canonicalizer.ComputeDigest`) | `.NET 10.0.8` | `424.94 ms` · `674.17 MiB` (`4,333 Gen0/1k`) · `868.9 MiB` RSS | **`77.44 ms` · `2.81 KiB` (`2,882 B`, `0 Gen0`)** | **5.49× faster** | **245,286× less GC alloc** | `447.0 MiB` (**1.94× lower**) |
| **Enveloped XMLDSig Verify** (`XmlEnvelopedSignature.Verify`) | `.NET 11.0.1` | `821.89 ms` · `906.90 MiB` (`6,667 Gen0/1k`) · `948.4 MiB` RSS | **`214.82 ms` · `18.78 KiB` (`19,232 B`, `0 Gen0`)** | **3.83× faster** | **49,446× less GC alloc** | `409.7 MiB` (**2.31× lower**) |
| **Enveloped XMLDSig Verify** (`XmlEnvelopedSignature.Verify`) | `.NET 10.0.8` | `905.88 ms` · `906.90 MiB` (`6,000 Gen0/1k`) · `1,245.6 MiB` RSS | **`213.29 ms` · `18.78 KiB` (`19,232 B`, `0 Gen0`)** | **4.25× faster** | **49,446× less GC alloc** | `517.4 MiB` (**2.41× lower**) |
| **Bounded Security Preflight** (`XmlSecurityPreflight.Analyze`) | `.NET 11.0.1` | *(P17 `a1cff1c6`: `68.13 ms` · `11.61 KiB`)* | **`54.05 ms` · `4.54 KiB` (`4,648 B`, `0 Gen0`)** | **-20.7% p50 vs. P17** | **-60.9% GC alloc vs. P17** *(17,697× vs. P16)* | `310.5 MiB` (`91.9 MiB` peak managed) |
| **Bounded Security Preflight** (`XmlSecurityPreflight.Analyze`) | `.NET 10.0.8` | *(P17 `a1cff1c6`: `66.34 ms` · `11.63 KiB`)* | **`55.17 ms` · `4.52 KiB` (`4,632 B`, `0 Gen0`)** | **-16.8% p50 vs. P17** | **-61.1% GC alloc vs. P17** | `305.8 MiB` (`92.0 MiB` peak managed) |

### B. Scaling & Additional Cryptography Workloads (`.NET 11.0.1`, `2fd45ae0`)

| Workload / Operation | Wire Size | p50 Latency | Per-Op GC Alloc (`Gen0/1k`) | Peak Managed / RSS | Notes / Comparison |
| --- | ---: | ---: | ---: | ---: | --- |
| `clinical-4k` `stx-utf8-preflight` | `6,125 B` | `103.7 µs` | `4,648 B` (`0.0`) | `0.5` / `88.5 MiB` | Flat `4.54 KiB` from `6 KiB` → `16.63 MiB` |
| `clinical-4k` `stx-enveloped-verify` | `6,125 B` | `552.6 µs` | `19,233 B` (`0.0`) | `1.1` / `89.2 MiB` | vs. `SignedXml` `865.8 µs` / `385.6 KiB` (**1.57× faster · 20.5× less alloc**) |
| `clinical-64k` `stx-enveloped-verify` | `69,937 B` | `1.48 ms` | `19,131 B` (`0.0`) | `2.0` / `101.5 MiB` | vs. `SignedXml` `9.05 ms` / `3.72 MiB` (**6.10× faster · 204× less alloc**) |
| `clinical-1mb` `stx-enveloped-verify` | `1,091,565 B` | `13.53 ms` | `19,069 B` (`0.0`) | `17.2` / `193.6 MiB` | vs. `SignedXml` `39.93 ms` / `56.84 MiB` (**2.95× faster · 3,125× less alloc**) |
| `enveloping-xml-4k` `stx-enveloping-verify` | `6,059 B` | `199.8 µs` | `20,689 B` (`0.0`) | `2.0` / `101.8 MiB` | vs. `SignedXml` `943.8 µs` / `370.6 KiB` (**4.72× faster · 18.3× less alloc**) |
| `detached-base64-1mb` `stx-detached-stream-verify` | `1 MiB` decoded (`1.37 MiB` wire) | `763.4 µs` | `17,533 B` (`0.0`) | `16.2` / `192.8 MiB` | **1.28 GiB/s decoded (1.75 GiB/s wire)** SIMD Base64 whitespace compaction + decode + SHA-256 + RSA-2048 |
| `detached-binary-16mb` `stx-detached-stream-verify` | `16,777,216 B` | `7.63 ms` | `17,211 B` (`0.0`) | `35.2` / `211.7 MiB` | **>2.0 GiB/s** 1-pass `Stream` (`7.64 ms` over `PipeReader`) |
| `xmlenc-element-1mb` `stx-xmlenc11-decrypt` | `1,448,113 B` | `4.82 ms` | `1,100,022 B` (`0.0`) | `26.2` / `203.2 MiB` | P22.2 UTF-8 SIMD Base64 decode (eliminated `StringBuilder` + `ArrayPool` doubling) |
| `soap12-iti55-signed-only` protect / validate | `6,636 B` | `864.5` / `578.0 µs` | `87.4` / `106.2 KiB` (`0.0`) | `14.4`–`16.2` / `195`–`197 MiB` | Down from `111.6` / `148.6 KiB` in P17 (`-21.7%` / `-28.6%`) |
| `soap12-iti55-sign-then-encrypt` protect / validate | `9,764 B` | `1,061.7` / `1,154.9 µs` | `156.1` / `148.5 KiB` (`0.0`) | `17.1`–`18.3` / `198`–`199 MiB` | Down from `222.7` / `246.0 KiB` in P17 (`-29.9%` / `-39.6%`) |

---

## 3. 69-Byte Serializer, `System.Text.Xml.Dom.XmlDocument` & `LongTextBench` (BenchmarkDotNet)

Raw BDN reports:
- `.NET 10.0.8` (out-of-process `ShortRun`): [P4Performance.XmlDomBench-report-github.md](bdn-net10/results/P4Performance.XmlDomBench-report-github.md), [P4Performance.LongTextBench-report-github.md](bdn-net10/results/P4Performance.LongTextBench-report-github.md)
- `.NET 11.0.1` (`InProcessEmitToolchain` `ShortRun`, due to BDN `0.16.0-preview.2` out-of-process codegen issue on `.NET 11.0.1`): [P4Performance.XmlDomBench-report-github.md](bdn-net11/results/P4Performance.XmlDomBench-report-github.md), [P4Performance.LongTextBench-report-github.md](bdn-net11/results/P4Performance.LongTextBench-report-github.md)

### 69-Byte Serializer Microbenchmarks (`FlatBench`, `BorrowedFlatBench`, `StringFlatBench`, `DefaultJob` / `InProcess`)

Raw BDN reports:
- `.NET 10.0.8`: [FlatBench](bdn-flat-net10/results/P4Performance.FlatBench-report-github.md), [BorrowedFlatBench](bdn-flat-net10/results/P4Performance.BorrowedFlatBench-report-github.md), [StringFlatBench](bdn-flat-net10/results/P4Performance.StringFlatBench-report-github.md)
- `.NET 11.0.1`: [FlatBench](bdn-flat-net11/results/P4Performance.FlatBench-report-github.md), [BorrowedFlatBench](bdn-flat-net11/results/P4Performance.BorrowedFlatBench-report-github.md), [StringFlatBench](bdn-flat-net11/results/P4Performance.StringFlatBench-report-github.md)

| Runtime | Operation | Native (ns / B) | Reflection (ns / B) | Source generation (ns / B) | Gen Gain vs. Native |
| --- | --- | ---: | ---: | ---: | ---: |
| `.NET 11.0.1` | Write to `byte[]` | `589.3 / 8,296` | `156.9 / 96` | **`61.1 / 96`** | **9.64× faster · 86.4× less alloc** |
| `.NET 11.0.1` | Write to borrowed `Stream` | `583.1 / 7,856` | `145.1 / 0` | **`63.5 / 0`** | **9.19× faster · 0 B alloc** |
| `.NET 11.0.1` | Write to `string` | `854.2 / 14,680` | `208.2 / 160` | **`104.4 / 160`** | **8.18× faster · 91.8× less alloc** |
| `.NET 11.0.1` | Read from `byte[]` | `1,436.3 / 4,376` | `331.5 / 72` | **`250.7 / 72`** | **5.73× faster · 60.8× less alloc** |
| `.NET 11.0.1` | Read from borrowed `Stream` | `1,498.3 / 4,288` | `303.1 / 72` | **`260.2 / 72`** | **5.76× faster · 59.6× less alloc** |
| `.NET 11.0.1` | Read from `string` | `1,920.0 / 12,192` | `365.0 / 72` | **`309.7 / 72`** | **6.20× faster · 169× less alloc** |
| `.NET 10.0.8` | Write to `byte[]` | `610.8 / 8,296` | `155.8 / 96` | **`66.8 / 96`** | **9.15× faster · 86.4× less alloc** |
| `.NET 10.0.8` | Write to borrowed `Stream` | `663.5 / 7,856` | `132.4 / 0` | **`66.6 / 0`** | **9.96× faster · 0 B alloc** |
| `.NET 10.0.8` | Write to `string` | `777.0 / 14,680` | `216.7 / 160` | **`96.8 / 160`** | **8.02× faster · 91.8× less alloc** |
| `.NET 10.0.8` | Read from `byte[]` | `1,561.3 / 4,368` | `299.6 / 72` | **`243.5 / 72`** | **6.41× faster · 60.7× less alloc** |
| `.NET 10.0.8` | Read from borrowed `Stream` | `1,526.8 / 4,280` | `311.2 / 72` | **`255.6 / 72`** | **5.97× faster · 59.4× less alloc** |
| `.NET 10.0.8` | Read from `string` | `1,600.1 / 12,184` | `352.4 / 72` | **`300.1 / 72`** | **5.33× faster · 169× less alloc** |

### `XmlDomBench` (`System.Text.Xml.Dom.XmlDocument` vs. `System.Xml.XmlDocument`)

| Runtime | Items | Native `XmlDocument` (Mean / Alloc) | `System.Text.Xml.Dom.XmlDocument` (Mean / Alloc) | Speedup | Alloc Reduction |
| --- | ---: | ---: | ---: | ---: | ---: |
| `.NET 10.0.8` | `1` | `1,981.7 ns` / `5,632 B` | **`775.7 ns` / `552 B`** | **2.55× faster** | **10.2× less alloc** |
| `.NET 10.0.8` | `128` | `64.88 µs` / `89,784 B` | **`46.26 µs` / `15,792 B`** | **1.40× faster** | **5.69× less alloc** |
| `.NET 11.0.1` | `1` | `1,884.0 ns` / `5,720 B` | **`799.7 ns` / `552 B`** | **2.36× faster** | **10.4× less alloc** |
| `.NET 11.0.1` | `128` | `66.59 µs` / `89,872 B` | **`46.15 µs` / `15,792 B`** | **1.44× faster** | **5.69× less alloc** |

### `LongTextBench` (`GeneratedDefault` vs. Native `System.Xml.Serialization.XmlSerializer`)

| Runtime | Shape | Native Write (Mean / Alloc) | Generated Write (Mean / Alloc) | Write Gain | Native Read (Mean / Alloc) | Generated Read (Mean / Alloc) | Read Gain |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `.NET 10.0.8` | `Plain` | `6.177 µs` / `35.62 KB` | **`1.501 µs` / `9.84 KB`** | **4.12× faster · 3.62× less alloc** | `14.158 µs` / `90.64 KB` | **`1.358 µs` / `19.58 KB`** | **10.4× faster · 4.63× less alloc** |
| `.NET 10.0.8` | `Escaped` | `27.452 µs` / `124.79 KB` | **`9.851 µs` / `26.92 KB`** | **2.79× faster · 4.64× less alloc** | `59.043 µs` / `82.18 KB` | `63.814 µs` / `19.58 KB` | `0.93×` · **4.20× less alloc** |
| `.NET 10.0.8` | `Unicode` | `31.020 µs` / `66.98 KB` | **`10.940 µs` / `17.16 KB`** | **2.84× faster · 3.90× less alloc** | `23.500 µs` / `93.05 KB` | `32.361 µs` / `19.58 KB` | `0.73×` · **4.75× less alloc** |
| `.NET 11.0.1` | `Plain` | `6.266 µs` / `35.62 KB` | **`1.497 µs` / `9.84 KB`** | **4.19× faster · 3.62× less alloc** | `21.763 µs` / `90.65 KB` | **`1.502 µs` / `19.58 KB`** | **14.5× faster · 4.63× less alloc** |
| `.NET 11.0.1` | `Escaped` | `14.768 µs` / `124.79 KB` | **`10.214 µs` / `26.92 KB`** | **1.45× faster · 4.64× less alloc** | `59.956 µs` / `82.19 KB` | `63.324 µs` / `19.58 KB` | `0.95×` · **4.20× less alloc** |
| `.NET 11.0.1` | `Unicode` | `26.806 µs` / `66.98 KB` | **`11.557 µs` / `17.16 KB`** | **2.32× faster · 3.90× less alloc** | `34.762 µs` / `93.06 KB` | `37.051 µs` / `19.58 KB` | `0.94×` · **4.75× less alloc** |

---

## 4. Core Serializer & Token Reader/Writer Probes

Raw JSON artifacts: [core-serializer-net10.json](core-serializer-net10.json), [core-serializer-net11.json](core-serializer-net11.json), [tokens-net10.json](tokens-net10.json), [tokens-net11.json](tokens-net11.json).

| Probe / Case | `.NET 10.0.8` STX vs. Native (Median ns / B) | `.NET 11.0.1` STX vs. Native (Median ns / B) |
| --- | ---: | ---: |
| `core-serializer` `empty-list` write (`45 B`) | **`163 ns` / `136 B`** vs. `960 ns` / `14,832 B` (**5.88× faster · 109× less alloc**) | **`151 ns` / `136 B`** vs. `909 ns` / `14,832 B` (**6.02× faster · 109× less alloc**) |
| `core-serializer` `wide-list` write (`4,100 B`) | **`5,663 ns` / `14,392 B`** vs. `15,321 ns` / `35,176 B` (**2.71× faster · 2.44× less alloc**) | **`6,180 ns` / `14,392 B`** vs. `15,767 ns` / `35,176 B` (**2.55× faster · 2.44× less alloc**) |
| `tokens` `tiny` (`209 B`) write / read | **`565 ns` / `1,096 B`** vs. `973 ns` / `8,056 B` · **`1,249 ns` / `2,048 B`** vs. `1,898 ns` / `5,007 B` | **`797 ns` / `1,096 B`** vs. `2,944 ns` / `8,056 B` · **`1,695 ns` / `2,048 B`** vs. `3,709 ns` / `5,015 B` |
| `tokens` `large` (`980,013 B`, 60k events) write / read | **`1.95 ms` / `2.94 MiB`** vs. `2.57 ms` / `3.94 MiB` · **`6.17 ms` / `8.27 MiB`** vs. `6.94 ms` / `6.85 MiB` | `2.15 ms` / `2.94 MiB` vs. `2.08 ms` / `3.94 MiB` · **`6.02 ms` / `8.27 MiB`** vs. `6.41 ms` / `6.85 MiB` |

---

## 5. AVX-512 Hardware Verification Instructions

Because the reference Ryzen 9 5900X supports up to AVX2 (`Vector256`), native AVX-512 (`Vector512`, `Avx512BW`, `Avx512Vbmi`, `Avx512Vbmi2`) throughput must be measured separately on an AVX-512-capable host (e.g., AMD Zen 4/5 or Intel Ice Lake / Sapphire Rapids / Granite Rapids):

```bash
# 1. Verify AVX-512 paths pass all unit tests under both default and forced 512-bit vector preference:
DOTNET_PreferredVectorBitWidth=512 dotnet test tests/System.Text.Xml.Tests -c Release \
  --filter "FullyQualifiedName~P22CoreSimdTests|FullyQualifiedName~XmlTokenScan|FullyQualifiedName~XmlByteScan|FullyQualifiedName~XmlEscapeScan|FullyQualifiedName~XmlCharacterScan|FullyQualifiedName~XmlUtf8Transcoder|FullyQualifiedName~XmlBase64"
DOTNET_PreferredVectorBitWidth=512 dotnet test tests/System.Text.Xml.Cryptography.Tests -c Release

# 2. Compare default vs. 512-bit preference on Cryptography stages and LongText/XmlDom BDN:
DOTNET_PreferredVectorBitWidth=512 dotnet run -c Release -f net11.0 \
  --project benchmarks/System.Text.Xml.Cryptography.Benchmarks \
  -- --stages-only --stage-csv artifacts/avx512/crypto-stages-net11-v512.csv
```

---

## 6. Reproducing All Measurements

```bash
# 1. Cryptography stages (net10.0 + net11.0)
dotnet run -c Release -f net10.0 \
  --project benchmarks/System.Text.Xml.Cryptography.Benchmarks/System.Text.Xml.Cryptography.Benchmarks.csproj \
  -- --stages-only --stage-csv "$PWD/docs/evidence/p22/crypto-stages-net10.csv"
dotnet run -c Release -f net11.0 \
  --project benchmarks/System.Text.Xml.Cryptography.Benchmarks/System.Text.Xml.Cryptography.Benchmarks.csproj \
  -- --stages-only --stage-csv "$PWD/docs/evidence/p22/crypto-stages-net11.csv"

# 2. Core serializer, token, 69-byte DefaultJob, and DOM / LongText BDN probes
dotnet build benchmarks/System.Text.Xml.Benchmarks -c Release -p:EnableNet11Benchmarks=false
dotnet build benchmarks/System.Text.Xml.Benchmarks -c Release -p:EnableNet11Benchmarks=true
dotnet benchmarks/System.Text.Xml.Benchmarks/bin/Release/net10.0/System.Text.Xml.Benchmarks.dll 20000 > docs/evidence/p22/core-serializer-net10.json
dotnet benchmarks/System.Text.Xml.Benchmarks/bin/Release/net11.0/System.Text.Xml.Benchmarks.dll 20000 > docs/evidence/p22/core-serializer-net11.json
dotnet benchmarks/System.Text.Xml.Benchmarks/bin/Release/net10.0/System.Text.Xml.Benchmarks.dll --tokens 100 > docs/evidence/p22/tokens-net10.json
dotnet benchmarks/System.Text.Xml.Benchmarks/bin/Release/net11.0/System.Text.Xml.Benchmarks.dll --tokens 100 > docs/evidence/p22/tokens-net11.json
dotnet benchmarks/System.Text.Xml.Benchmarks/bin/Release/net10.0/System.Text.Xml.Benchmarks.dll --bdn --filter "*FlatBench.*" "*BorrowedFlatBench.*" --artifacts docs/evidence/p22/bdn-flat-net10
dotnet benchmarks/System.Text.Xml.Benchmarks/bin/Release/net11.0/System.Text.Xml.Benchmarks.dll --bdn --filter "*FlatBench.*" "*BorrowedFlatBench.*" --inProcess --artifacts docs/evidence/p22/bdn-flat-net11
dotnet benchmarks/System.Text.Xml.Benchmarks/bin/Release/net10.0/System.Text.Xml.Benchmarks.dll --bdn --filter "*XmlDomBench*" "*LongTextBench*" --job short --artifacts docs/evidence/p22/bdn-net10
dotnet benchmarks/System.Text.Xml.Benchmarks/bin/Release/net11.0/System.Text.Xml.Benchmarks.dll --bdn --filter "*XmlDomBench*" "*LongTextBench*" --job short --inProcess --artifacts docs/evidence/p22/bdn-net11

# 3. E2E ASP.NET Core, CoreWCF, and Healthcare suites (38 workloads, 3-trial medians)
mkdir -p docs/evidence/p22/e2e-3trial
commit=$(git rev-parse HEAD)
export DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_ReadyToRun=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0
for tfm in net10.0 net11.0; do
    use11=false; [ "$tfm" = net11.0 ] && use11=true
    dotnet build benchmarks/System.Text.Xml.IntegrationBenchmarks -c Release -p:EnableNet11Benchmarks="$use11"
    app="benchmarks/System.Text.Xml.IntegrationBenchmarks/bin/Release/$tfm/System.Text.Xml.IntegrationBenchmarks.dll"
    dotnet "$app" --e2e-verify
    for trial in 1 2 3; do
        for suite in aspnetcore corewcf healthcare; do
            dotnet "$app" --run-all --suite "$suite" --commit "$commit" --csv "docs/evidence/p22/e2e-3trial/$tfm-t$trial-$suite.csv"
        done
    done
done
```
