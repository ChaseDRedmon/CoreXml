# Benchmarks Overview

Measured on `.NET 11.0.1` and `.NET 10.0.16` (Linux x64, AMD Ryzen 9 5900X, AVX2; earlier E2E baseline rows retained with their original `.NET 10.0.8` runtime labels in the [Full Performance Ledger](PERFORMANCE.md)).

## Cross-Language PubMed XML Benchmark (`198.79 MB`, `.NET 10.0.16` / `.NET 11.0.1`)

Evaluated on an authentic `198.79 MB` NIH PubMed/MEDLINE 2026 baseline file (`pubmed26n0653.xml`, 30,000 articles, 3,662,800 elements, 1,454,880 attributes) with 100% verified count/FNV-1a parity across C#, Rust, C++, and C ([full PubMed & attribute-dense report](../benchmarks/System.Text.Xml.PubMedBenchmarks/results/summary.md)):

| Tier / Workload | `System.Text.Xml` (`Utf8XmlReader`) | Comparisons |
| --- | --- | --- |
| **Tier 1: Full streaming scan (1T)** | `net11.0` JIT: **347.19 ms** (`0.533 GiB/s` / `0.573 GB/s`, `0 B` alloc)<br>`net11.0-aot`: **482.46 ms** (`0.384 GiB/s`, `0 B` alloc, `201.6 MiB` RSS) | **1.72×** faster than `System.Xml.XmlReader` (`597.74 ms`, `340.8 MiB` alloc); **1.21×** faster than Rust `quick-xml` (`420.51 ms`); **3.31×** faster than C `libxml2` (`1,150.66 ms`) |
| **Tier 2: Selective queries Q1–Q3 (1T)** | `net10.0` / `net11.0` JIT: **327.95–343.25 ms** (`0 B` alloc, `226.4–228.5 MiB` RSS) | Beats `System.Xml` (`418.48–467.45 ms`), C++ `pugixml` DOM (`503.82–550.93 ms`, `1,111.4 MiB` RSS), and `libxml2` (`1,020.76–1,306.99 ms`); matches/beats `quick-xml` (`335.46–342.26 ms`); ~**3.1× less RAM** than Rust `simdxml` (`696.3 MiB` RSS; `simdxml` leads 1T total wall time at `150.77–171.66 ms` via structural-only indexing without end-tag or UTF-8 validation) |
| **Tier 3: Multi-threaded scan (12C / 24T)** | `net11.0` JIT: **3.676 GiB/s** (12C) · **5.082 GiB/s / 5.457 GB/s** (24T)<br>`net11.0-aot`: **4.046 GiB/s** (24T) | Matches Rust `quick-xml` (`5.078 GiB/s` at 24T) and outpaces `simdxml::parallel` (`1.266 GiB/s` at 24T) |

See also the [Attribute-Dense 10 MB Stress Report](../benchmarks/System.Text.Xml.PubMedBenchmarks/results/summary.md#secondary-stress-corpus-10-mb-attribute-dense-xml-attr-heavy-10mbxml-1t-taskset--c-0) and the CCD-isolated HTTP/Kestrel [TechEmpower Serialization Benchmark](../benchmarks/System.Text.Xml.TechEmpowerBenchmarks/README.md).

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

## Cryptography, CoreWCF.Security & SIMD Stage Improvements (`2020cc54` vs. `65414b54`)

Following single-pass cryptography scans, zero-alloc preflight/C14N primitives, and SIMD vectorization (measured via `--stages-only` and `--simd-bdn` on Linux x64 Ryzen 9 5900X AVX2, `.NET SDK 11.0.101`; distinct from the E2E 38-workload comparisons above):

| Benchmark / Stage | Speedup / Time Delta | Allocation / Control Comparison |
| --- | ---: | ---: |
| `xua-saml-envelope / stx-enveloped-verify` | **-50.3% time** (`1,306.4 → 649.7 µs`) | **-72.4% alloc** (`23,763 → 6,563 B/op`) |
| `clinical-64k / stx-utf8-preflight` | **-82.4% time** (`1,952.9 → 344.3 µs`) | **-51.4% alloc** (`4,704 → 2,288 B/op`) |
| `clinical-64k / stx-exc-c14n-sha256` | **-66.3% time** (`4,765.0 → 1,607.8 µs`) | **-90.7% alloc** (`2,848 → 264 B/op`) |
| `xmlenc-element-1mb / stx-xmlenc11-encrypt` | **-46.1% time** (`11,522.5 → 6,212.5 µs`) | **-69.5% alloc** (`9.52 MB → 2.90 MB/op`) |
| `mtom-2doc-2mb-signed-diskspill / stx-att-protect` | **-14.2% time** (`3,454.7 → 2,965.7 µs`) | **-97.9% alloc** (`2,105,804 → 44,895 B/op`) |
| `Encoding_CountUtf16Chars_Simd` (`64 B` / `4 KiB`, `HostDefault`) | **24.6×** / **25.9×** faster vs. BCL | `2.116 ns` / `138.800 ns` vs. `Encoding.UTF8.GetCharCount` |
| `Base64_RemoveSpacing_Simd` (`64 B` / `4 KiB`, `Vector128`) | **-31.7%** / **-36.9%** vs. `65414b54` | `3.62×` / `3.99×` vs. scalar (`HostDefault`) |

For full raw measurements, hardware details, methodology, transport tuning, and reproduction scripts, see the [Full Performance Ledger](PERFORMANCE.md).
