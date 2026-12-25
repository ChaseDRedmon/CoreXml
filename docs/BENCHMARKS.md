# Benchmarks Overview

Measured on `.NET 11.0.1` and `.NET 10.0.16` (Linux x64, AMD Ryzen 9 5900X, AVX2). For full reproduction steps and BenchmarkDotNet harnesses, see [`benchmarks/CoreXml.Benchmarks/README.md`](../benchmarks/CoreXml.Benchmarks/README.md), the [PubMed Cross-Language Report](../benchmarks/CoreXml.PubMedBenchmarks/results/summary.md), and the [TechEmpower Serialization Benchmark](../benchmarks/CoreXml.TechEmpowerBenchmarks/README.md).

## Cross-Language PubMed XML Benchmark (`198.79 MB`, `.NET 10.0.16` / `.NET 11.0.1`)

Evaluated on an authentic `198.79 MB` NIH PubMed/MEDLINE 2026 baseline file (`pubmed26n0653.xml`, 30,000 articles, 3,662,800 elements, 1,454,880 attributes) with 100% verified count/FNV-1a parity across C#, Rust, C++, and C ([full report](../benchmarks/CoreXml.PubMedBenchmarks/results/summary.md)):

| Tier / Workload | `CoreXml` (`Utf8XmlReader`) | Comparisons |
| --- | --- | --- |
| **Tier 1: Full streaming scan (1T)** | `net11.0` JIT: **347.19 ms** (`0.533 GiB/s` / `0.573 GB/s`, `0 B` alloc)<br>`net11.0-aot`: **482.46 ms** (`0.384 GiB/s`, `0 B` alloc, `201.6 MiB` RSS) | **1.72×** faster than `System.Xml.XmlReader` (`597.74 ms`, `340.8 MiB` alloc); **1.21×** faster than Rust `quick-xml` (`420.51 ms`); **3.31×** faster than C `libxml2` (`1,150.66 ms`) |
| **Tier 2: Selective queries Q1–Q3 (1T)** | `net10.0` / `net11.0` JIT: **327.95–343.25 ms** (`0 B` alloc, `226.4–228.5 MiB` RSS) | Beats `System.Xml` (`418.48–467.45 ms`), C++ `pugixml` DOM (`503.82–550.93 ms`, `1,111.4 MiB` RSS), and `libxml2` (`1,020.76–1,306.99 ms`); matches/beats `quick-xml` (`335.46–342.26 ms`); ~**3.1× less RAM** than Rust `simdxml` (`696.3 MiB` RSS; `simdxml` leads 1T total wall time at `150.77–171.66 ms` via structural-only indexing without end-tag or UTF-8 validation) |
| **Tier 3: Multi-threaded scan (12C / 24T)** | `net11.0` JIT: **3.676 GiB/s** (12C) · **5.082 GiB/s / 5.457 GB/s** (24T)<br>`net11.0-aot`: **4.046 GiB/s** (24T) | Matches Rust `quick-xml` (`5.078 GiB/s` at 24T) and outpaces `simdxml::parallel` (`1.266 GiB/s` at 24T) |

See also the [Attribute-Dense 10 MB Stress Report](../benchmarks/CoreXml.PubMedBenchmarks/results/summary.md#secondary-stress-corpus-10-mb-attribute-dense-xml-attr-heavy-10mbxml-1t-taskset--c-0).

## End-to-End HTTP, ASP.NET Core & CoreWCF Pipelines (38 Workloads)

Source generation outperformed native `System.Xml` on **38/38 workloads** in both throughput and managed allocations across both `.NET 11` and `.NET 10`:

| Workload Group | Mode | Throughput vs. Native | Allocation Reduction vs. Native |
| --- | --- | ---: | ---: |
| **Overall (38 workloads, geomean)** | Source generation | **3.2×–3.3× faster** | **58%–60% fewer bytes** |
| **Overall (38 workloads, geomean)** | Reflection | **1.9×–2.0× faster** | **43%–45% fewer bytes** |
| ASP.NET Core MVC (25 workloads) | Source generation | **4.3× faster** | **68%–70% fewer bytes** |
| CoreWCF SOAP 1.1 (5 workloads) | Source generation | **2.6×–2.9× faster** | **14% fewer bytes** |
| CoreWCF SOAP 1.2 (7 workloads) | Source generation | **1.4×–1.6× faster** | **40% fewer bytes** |
| FHIR HTTP Client | Source generation | **1.6×–1.7× faster** | **52%–55% fewer bytes** |

## Core Serializer, DOM & XML Cryptography

| Area | Speedup vs. Platform | Allocation Reduction vs. Platform |
| --- | ---: | ---: |
| Isolated serializer write (`byte[]` / `Stream` / `string`, source gen) | **8.0×–10.0× faster** | **99%–100% fewer bytes** |
| Isolated serializer read (`byte[]` / `Stream` / `string`, source gen) | **5.3×–6.4× faster** | **98%–99% fewer bytes** |
| Long-text read / write | **14.5×** read · **4.2×** write | **78%** read · **72%** write fewer bytes |
| Read-only `XmlDocument` DOM (1–128 elements) | **1.4×–2.6× faster** | **82%–90% fewer bytes** |
| Streaming Exc-C14N + SHA-256 (large clinical XML) | **5.5× faster** | **>99.9% fewer GC allocs** (~**51%** lower RSS) |
| Enveloped XMLDSig verification (large clinical XML) | **3.8× faster** | **>99.9% fewer GC allocs** (~**57%** lower RSS) |

## Companion Package Highlights (`.NET 10.0.16` & `.NET 11.0.1`)

Selected single-process Release baselines measured on AMD Ryzen 9 5900X (AVX2, Linux x64, `DOTNET_TieredPGO=1`):

| Suite / Workload | `.NET 10.0.16` | `.NET 11.0.1` | Notes |
| --- | ---: | ---: | --- |
| `XPath2` `5 MiB` `xpath1_sum` | `74.10 ops/s` (`13.49 ms` p50, `4.21 MB`) | `75.52 ops/s` (`13.23 ms` p50, `4.21 MB`) | `0` GC collections |
| `XPath2` `5 MiB` `schematron_xpath2` | `15.26 ops/s` (`61.99 ms` p50, `49.19 MB`) | `15.46 ops/s` (`61.26 ms` p50, `49.19 MB`) | Below `schematron_xpath1` (`50.60 MB`) |
| `RelaxNg` `RNG_4KiB` / `RNC_4KiB` | `0.121 ms` / `0.121 ms` p50 (`194.7 KB`) | `0.129 ms` / `0.129 ms` p50 (`194.7 KB` / `194.6 KB`) | Steady-state parity after prime pass |
| `DtdInfoset` `5 MiB` `StxDtdInfosetReader` | `12.08 MiB/s` (`413.9 ms` p50, `0` Gen2) | `17.96 MiB/s` (`278.4 ms` p50, `0` Gen2) | Streaming catalog-jailed DTD adapter |
| `EnterpriseB2B` `gc_lookup_100k` (`utf8_span`) | `66.38M ops/s` (`0 B` alloc) | `56.93M ops/s` (`0 B` alloc) | Zero-allocation UTF-8 code-list lookup |
| `AerospaceManufacturing` `step_ap242_stpxz` `512 MiB` | `171.35 MiB/s` (`2.99 s` p50, `87.6 MB` RSS) | `178.46 MiB/s` (`2.87 s` p50, `84.8 MB` RSS) | Constant-RSS streaming compressed read |
| `Geospatial` `gml_10M` (`stx_gml_stream`) | `13.17M pts/s` (`276.29 MiB/s`, `4.8 KB` alloc) | `13.24M pts/s` (`277.85 MiB/s`, `5.2 KB` alloc) | `0` GC collections (`gml_10k` beats `XmlReader` `3.2×`) |
| `Media` `imf_sha256` `2 GiB_dummy_mxf` | — | `2.124 GiB/s` (`941.50 ms`, `1,968 B` alloc) | Matches BCL `SHA256` stream (`2.123 GiB/s`) |
| `BuildTools` `5000` files `stx_minimal_diff` | `87,709.7 files/s` (`57.4 ms` p50, `4.5 KB/file`) | `74,214.3 files/s` (`67.1 ms` p50, `4.5 KB/file`) | ~**3× less alloc** than `XDocument`/`XmlDocument` |

## Cryptography, CoreWCF.Security & SIMD Stage Improvements

Following single-pass cryptography scans, zero-alloc preflight/C14N primitives, and SIMD vectorization (Linux x64, Ryzen 9 5900X AVX2, `.NET SDK 11.0.101`):

| Benchmark / Stage | Speedup / Time Delta | Allocation / Control Comparison |
| --- | ---: | ---: |
| `xua-saml-envelope / stx-enveloped-verify` | **-50.3% time** (`1,306.4 → 649.7 µs`) | **-72.4% alloc** (`23,763 → 6,563 B/op`) |
| `clinical-64k / stx-utf8-preflight` | **-82.4% time** (`1,952.9 → 344.3 µs`) | **-51.4% alloc** (`4,704 → 2,288 B/op`) |
| `clinical-64k / stx-exc-c14n-sha256` | **-66.3% time** (`4,765.0 → 1,607.8 µs`) | **-90.7% alloc** (`2,848 → 264 B/op`) |
| `xmlenc-element-1mb / stx-xmlenc11-encrypt` | **-46.1% time** (`11,522.5 → 6,212.5 µs`) | **-69.5% alloc** (`9.52 MB → 2.90 MB/op`) |
| `mtom-2doc-2mb-signed-diskspill / stx-att-protect` | **-14.2% time** (`3,454.7 → 2,965.7 µs`) | **-97.9% alloc** (`2,105,804 → 44,895 B/op`) |
| `Encoding_CountUtf16Chars_Simd` (`64 B` / `4 KiB`, `HostDefault`) | **24.6×** / **25.9×** faster vs. BCL | `2.116 ns` / `138.800 ns` vs. `Encoding.UTF8.GetCharCount` |
| `Base64_RemoveSpacing_Simd` (`64 B` / `4 KiB`, `Vector128`) | **-31.7%** / **-36.9%** vs. prior baseline | `3.62×` / `3.99×` vs. scalar (`HostDefault`) |

## SIMD Qualification & MVC Buffer Guidance

- **Vector width policy:** Fast paths select `Vector512`, `Vector256`, `Vector128`, or `Vector64` dynamically based on runtime hardware flags and span length. On AVX-512 hosts, evaluate `DOTNET_PreferredVectorBitWidth=512` separately; physical AVX-512 and ARM64 measurements remain pending hardware qualification (covered functionally via fallback modes on x64 AVX2).
- **ASP.NET Core MVC response buffer sizing:** Keep the **16 KiB** default for general traffic. In split-process sweeps, **32 KiB** improved `10.86 MiB` source-generated responses by `+4.2%`–`+5.0%` at modest extra allocation (`+324`–`+1,136 B/req`), while **64 KiB** regressed.

## `0.2.0` `StackBufferN<T>` vs. `stackalloc` A/B Micro-Benchmarks (`.NET 10.0.16`)

Quiet-core BenchmarkDotNet A/B comparison on Linux x64 (AMD Ryzen 9 5900X) replacing `stackalloc` (`c4da1e2f`) with C# 12 `[InlineArray]` `ref struct` stack buffers (`d64cfd7a`, zero `unsafe` blocks, equal allocations across all 8 rows):

| Benchmark | Method | `c4da1e2f` (`stackalloc`) | `d64cfd7a` (`StackBufferN<T>`) | Delta |
| --- | --- | ---: | ---: | ---: |
| `ScalarRootBench` | `PublicWrite` | `100.2 ns` (`104 B`) | `94.7 ns` (`104 B`) | **-5.5%** |
| `ScalarRootBench` | `PublicRead` | `129.8 ns` (`88 B`) | `126.8 ns` (`88 B`) | **-2.3%** |
| `InitRequiredBench` | `ReflectionWrite` | `193.0 ns` (`120 B`) | `166.0 ns` (`120 B`) | **-14.0%** |
| `InitRequiredBench` | `ReflectionRead` | `281.6 ns` (`72 B`) | `275.4 ns` (`72 B`) | **-2.2%** |
| `AttributeBench` | `ReflectionWrite` | `171.7 ns` (`96 B`) | `163.8 ns` (`96 B`) | **-4.6%** |
| `AttributeBench` | `GeneratedMetadataRead` | `488.8 ns` (`104 B`) | `443.5 ns` (`104 B`) | **-9.3%** |
| `FlatBench` | `GeneratedMetadataWrite` | `176.2 ns` (`96 B`) | `160.5 ns` (`96 B`) | **-8.9%** |
| `FlatBench` | `GeneratedDefaultRead` | `237.4 ns` (`72 B`) | `234.6 ns` (`72 B`) | **-1.1%** |

## Reproducing Benchmarks

- **Core serializer, SIMD (`--simd-bdn`), node-edit (`--node-edit-bdn`), cold & retention probes:** [`benchmarks/CoreXml.Benchmarks/README.md`](../benchmarks/CoreXml.Benchmarks/README.md) (defaults to `net10.0`; set `EnableNet11Benchmarks=true` for `net11.0`).
- **Cross-language PubMed & attribute-dense 10 MB suite:** [`benchmarks/CoreXml.PubMedBenchmarks/results/summary.md`](../benchmarks/CoreXml.PubMedBenchmarks/results/summary.md).
- **CCD-isolated HTTP/Kestrel TechEmpower serialization suite:** [`benchmarks/CoreXml.TechEmpowerBenchmarks/README.md`](../benchmarks/CoreXml.TechEmpowerBenchmarks/README.md).
- **E2E ASP.NET Core / CoreWCF / Healthcare suite:** [`benchmarks/CoreXml.IntegrationBenchmarks/`](../benchmarks/CoreXml.IntegrationBenchmarks/).
- **Cryptography & post-quantum benchmarks:** [CRYPTOGRAPHY.md](CRYPTOGRAPHY.md#measured-pq-vs-strict-classical-micro-benchmarks) and [`benchmarks/CoreXml.Cryptography.Benchmarks/`](../benchmarks/CoreXml.Cryptography.Benchmarks/).
