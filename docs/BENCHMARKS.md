# Benchmarks Overview

Measured on `.NET 11.0.1` and `.NET 10.0.16` (Linux x64, AMD Ryzen 9 5900X, AVX2). For full reproduction steps and BenchmarkDotNet harnesses, see [`benchmarks/CoreXml.Benchmarks/README.md`](../benchmarks/CoreXml.Benchmarks/README.md), the [PubMed Cross-Language Report](../benchmarks/CoreXml.PubMedBenchmarks/results/summary.md), and the [TechEmpower Serialization Benchmark](../benchmarks/CoreXml.TechEmpowerBenchmarks/README.md).

## `0.5.0` Firely FHIR R4 Direct UTF-8 & Tier-1 `XmlElementNode` Benchmarks (`.NET 10.0.16` & `.NET 11.0.1`)

Measured on `.NET 10.0.16` (BenchmarkDotNet `v0.15.8`, `ShortRun`) and `.NET 11.0.1` (BenchmarkDotNet `v0.16.0-preview.2`, `ShortRun`, `InProcessEmitToolchain`) via `benchmarks/CoreXml.Fhir.Benchmarks` (`--verify` passing 4/4 payloads with `Resource.IsExactly` parity on both TFMs) after `#1489` (direct UTF-8 Firely POCO optimizations) and `#1488` (Tier-1 `XmlElementNode` + pure concrete cyclic write fast paths in `CoreXml.SourceGeneration` and `ReflectionFastWrite`):

### `0.5.0` FHIR R4 Deserialization (`FhirDeserializeBenchmarks`)

| Payload | `.NET 10` `Firely_SystemXml` | `.NET 10` `CoreXml_SourceGen` | `.NET 10` `CoreXml_FirelyPoco_Utf8` | `.NET 11` `Firely_SystemXml` | `.NET 11` `CoreXml_SourceGen` | `.NET 11` `CoreXml_FirelyPoco_Utf8` |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| **`Patient`** (`474 B`) | `19.972 µs` (`45.04 KB`) | **`3.184 µs`** (`3.59 KB`, **6.27×**, `-92.0%` B) | **`2.896 µs`** (`2.34 KB`, **6.90×**) | `18.595 µs` (`43.97 KB`) | **`3.259 µs`** (`3.59 KB`, **5.71×**) | **`2.844 µs`** (`2.34 KB`, **6.54×**) |
| **`Bundle-50`** (`27.1 KB`) | `1,294.663 µs` (`1,902.96 KB`) | **`139.615 µs`** (`142.09 KB`, **9.27×**, `-92.5%` B) | **`143.434 µs`** (`128.00 KB`, **9.03×**) | `1,150.511 µs` (`1,843.03 KB`) | **`141.436 µs`** (`142.09 KB`, **8.13×**) | **`142.717 µs`** (`128.00 KB`, **8.06×**) |
| **`Bundle-250`** (`135.6 KB`) | `6,382.415 µs` (`9,424.24 KB`) | **`685.979 µs`** (`706.80 KB`, **9.30×**, `-92.5%` B) | **`754.233 µs`** (`637.89 KB`, **8.46×**) | `5,946.175 µs` (`9,126.03 KB`) | **`705.324 µs`** (`706.80 KB`, **8.43×**) | **`712.881 µs`** (`637.89 KB`, **8.34×**) |

### `0.5.0` FHIR R4 Serialization (`FhirSerializeBenchmarks`)

| Payload | `.NET 10` `Firely_SystemXml` | `.NET 10` `CoreXml_SourceGen` | `.NET 10` `CoreXml_Reflection` | `.NET 10` `CoreXml_FirelyPoco_Utf8` | `.NET 11` `Firely_SystemXml` | `.NET 11` `CoreXml_SourceGen` | `.NET 11` `CoreXml_Reflection` |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| **`Patient`** (`474 B`) | `7.892 µs` (`23,552 B`) | **`0.796 µs`** (`592 B`, **9.92×**, `-97.5%` B) | **`1.593 µs`** (`592 B`, **4.95×**) | `3.615 µs` (`760 B`, **2.18×**) | `7.497 µs` (`23,112 B`) | **`0.832 µs`** (`592 B`, **9.01×**) | **`1.548 µs`** (`592 B`, **4.84×**) |
| **`Bundle-50`** (`27.1 KB`) | `441.679 µs` (`1,008,120 B`) | **`38.391 µs`** (`28,096 B`, **11.50×**, `-97.2%` B) | **`87.769 µs`** (`28,096 B`, **5.03×**) | `183.413 µs` (`29,504 B`, **2.41×**) | `432.389 µs` (`982,600 B`) | **`38.667 µs`** (`28,096 B`, **11.18×**) | **`88.603 µs`** (`28,096 B`, **4.88×**) |
| **`Bundle-250`** (`135.6 KB`) | `2,437.892 µs` (`4,918,196 B`) | **`264.868 µs`** (`139,701 B`, **9.20×**, `-97.2%` B) | **`517.861 µs`** (`139,701 B`, **4.71×**) | `969.535 µs` (`146,817 B`, **2.51×**) | `2,430.894 µs` (`4,791,399 B`) | **`203.315 µs`** (`139,872 B`, **11.96×**) | **`453.869 µs`** (`139,885 B`, **5.36×**) |

*(Note: After `#1488`, `CoreXml_SourceGen` keeps FHIR `Narrative.Div` (`XmlElementNode`) and cyclic `FhirR4Extension` graphs on Tier-1 for both write and read — delivering **9.01×–11.96×** faster serialization (**10×–13×** faster than `0.4.0`) and **5.71×–9.30×** faster deserialization (**~3×** faster than `0.4.0`) than `Firely_SystemXml`, while `CoreXml_Reflection` stays on Tier-1 write for **4.71×–5.36×** faster serialization.)*

**`0.5.0` vs. `v0.4.0` Core Serializer & DOM Regression Check (`.NET 10.0.16`, `ShortRun`):** Comparing tagged `v0.4.0` against `0.5.0` (`fc664a90`) via `tools/benchmarks/compare_bdn.py` across **20** matched core benchmarks (`FlatBench`, `AttributeBench`, `NestedBench`, `DictionaryBench`, `XmlDomBench`) confirmed **0 regressions** and **0.0% allocation delta** across all 20 rows (including `-10.1%` on `DictionaryBench.GeneratedDefaultRead [Entries=4096]`, `-6.8%` on `NestedBench.GeneratedDefaultRead [Items=256]`, and `-6.7%` on `XmlDomBench.DocumentRead [Items=128]`).

## `0.4.0` Firely FHIR R4 Parity & Throughput Benchmarks (`.NET 10.0.16`)

Measured on `.NET 10.0.16` (Linux x64, AMD Ryzen 9 5900X, AVX2, BenchmarkDotNet `v0.15.8`, `ShortRun`) via `benchmarks/CoreXml.Fhir.Benchmarks` (`--verify` passing 4/4 payloads with `IsExactly` Firely semantic parity) comparing `Hl7.Fhir.R4` (`System.Xml`) against `CoreXml`'s Firely POCO bridge (`CoreXmlFirelyXmlEngine`), source-generated typed DTOs (`CoreXml_SourceGen`), and reflection (`CoreXml_Reflection`).

### FHIR R4 Deserialization (`FhirDeserializeBenchmarks`)

| Payload | `Firely_SystemXml` (Baseline) | `CoreXml_FirelyPoco_Utf8` | Speedup / Alloc vs. Firely | `CoreXml_SourceGen` | `CoreXml_Reflection` |
| --- | ---: | ---: | ---: | ---: | ---: |
| **`Patient`** (`474 B`) | `20.830 µs` (`45.04 KB`) | **`3.206 µs`** (`3.02 KB`) | **6.50× faster** (`-93.3%` alloc) | `9.140 µs` (`8.02 KB`, **2.28×**) | `9.330 µs` (`8.02 KB`, **2.23×**) |
| **`Bundle-50`** (`27.1 KB`) | `1,313.096 µs` (`1,902.96 KB`) | **`165.323 µs`** (`152.76 KB`) | **7.94× faster** (`-92.0%` alloc) | `397.809 µs` (`123.54 KB`, **3.30×**) | `407.158 µs` (`121.11 KB`, **3.23×**) |
| **`Bundle-250`** (`135.6 KB`) | `6,557.692 µs` (`9,424.24 KB`) | **`824.889 µs`** (`760.30 KB`) | **7.95× faster** (`-91.9%` alloc) | `2,029.136 µs` (`592.83 KB`, **3.23×**) | `2,070.018 µs` (`581.00 KB`, **3.17×**) |

### FHIR R4 Serialization (`FhirSerializeBenchmarks`)

| Payload | `Firely_SystemXml` (Baseline) | `CoreXml_FirelyPoco_Utf8` | Speedup / Alloc vs. Firely | `CoreXml_SourceGen` | `CoreXml_Reflection` |
| --- | ---: | ---: | ---: | ---: | ---: |
| **`Patient`** (`474 B`) | `7.750 µs` (`23,552 B`) | **`3.882 µs`** (`760 B`) | **2.00× faster** (`-96.8%` alloc) | `9.709 µs` (`5,280 B`, `-77.6%` alloc) | `10.413 µs` (`5,280 B`, `-77.6%` alloc) |
| **`Bundle-50`** (`27.1 KB`) | `464.733 µs` (`1,008,120 B`) | **`200.163 µs`** (`29,504 B`) | **2.32× faster** (`-97.1%` alloc) | `508.480 µs` (`37,979 B`, `-96.2%` alloc) | `533.358 µs` (`34,690 B`, `-96.6%` alloc) |
| **`Bundle-250`** (`135.6 KB`) | `2,482.648 µs` (`4,918,196 B`) | **`1,046.937 µs`** (`146,817 B`) | **2.37× faster** (`-97.0%` alloc) | `2,671.191 µs` (`168,836 B`, `-96.6%` alloc) | `2,815.578 µs` (`152,732 B`, `-96.9%` alloc) |

*(Historical `0.4.0` baseline prior to `#1488`, when `XmlElementNode` properties fell back to the general node writer; superseded by the `0.5.0` Tier-1 numbers above.)*

**`0.4.0` `ZeroingArrayPool` Tier-1 Spot-Check (`.NET 10.0.16`, `ShortRun`):** Replacing `ArrayPool<byte>.Return(..., clearArray: true)` with `ZeroingArrayPool` (`CryptographicOperations.ZeroMemory` before return) preserved `0.3.0` Tier-1 latency and allocations (`FlatBench.GeneratedDefaultRead`: `191.27 ns` / `72 B`; `FlatBench.GeneratedDefaultWrite`: `74.31 ns` / `96 B`; `BorrowedFlatBench.GeneratedDefaultRead`: `201.27 ns` / `72 B`; `BorrowedFlatBench.GeneratedDefaultWrite`: `68.53 ns` / `0 B`).

## `0.3.0` vs. `0.2.0` Serializer, Routing & E2E Throughput Improvements (`.NET 10.0.16`)

Measured on `.NET 10.0.16` (Linux x64, AMD Ryzen 9 5900X, AVX2) comparing tagged `v0.2.0` (`fdabe124`) against `0.3.0` (`8142499e`, including Tier-1 prolog routing, polymorphic/dictionary/case-insensitive fast paths, and multi-model `[MethodImpl(NoInlining)]` read-frame extraction):

### Core Serializer & Deserializer Micro-Benchmarks (`CoreXml.Benchmarks`)

| Benchmark | Method | `v0.2.0` | `0.3.0` | Delta vs. `v0.2.0` | Speedup vs. `System.Xml` |
| --- | --- | ---: | ---: | ---: | ---: |
| `FlatBench` | `GeneratedDefaultRead` | `244.2 ns` (`72 B`) | **`191.9 ns`** (`72 B`) | **-21.4%** | **8.2×** (`1,574.0 ns`, `4,376 B`) |
| `FlatBench` | `GeneratedDefaultWrite` | `70.3 ns` (`96 B`) | **`71.8 ns`** (`96 B`) | +2.1% | **9.3×** (`665.8 ns`, `8,296 B`) |
| `FlatBench` | `ReflectionRead` / `ReflectionWrite` | `286.7` / `177.6 ns` | **`207.0` / `111.2 ns`** | **-27.8% / -37.4%** | **7.6× / 6.0×** |
| `InitRequiredBench` | `GeneratedDefaultRead` | `253.4 ns` (`72 B`) | **`201.6 ns`** (`72 B`) | **-20.4%** | **7.9×** (`1,587.8 ns`, `4,448 B`) |
| `InitRequiredBench` | `GeneratedMetadataWrite` | `197.6 ns` (`120 B`) | **`112.4 ns`** (`120 B`) | **-43.1%** | **6.4×** (`715.7 ns`, `8,320 B`) |
| `BorrowedFlatBench` | `GeneratedDefaultRead` | `272.5 ns` (`72 B`) | **`201.3 ns`** (`72 B`) | **-26.1%** | **7.7×** (`1,550.5 ns`, `4,288 B`) |
| `BorrowedFlatBench` | `GeneratedDefaultWrite` | `68.4 ns` (`0 B`) | **`66.7 ns`** (`0 B`) | **-2.5%** | **9.9×** (`663.1 ns`, `7,856 B`, `100%` less alloc) |
| `StringFlatBench` | `GeneratedDefaultRead` | `303.8 ns` (`72 B`) | **`237.4 ns`** (`72 B`) | **-21.9%** | **7.6×** (`1,797.6 ns`, `12,192 B`) |
| `AttributeBench` | `GeneratedDefaultRead` / `Write` | `394.4` / `75.0 ns` | **`373.3` / `71.1 ns`** | **-5.4% / -5.3%** | **4.0× / 9.9×** |
| `DictionaryBench (4)` | `GeneratedDefaultWrite` | `1,158.0 ns` (`1.99 KB`) | **`215.5 ns`** (`280 B`) | **-81.4%** | inline dictionary fast path |
| `DictionaryBench (4)` | `GeneratedDefaultRead` | `1,927.0 ns` (`2.74 KB`) | **`468.3 ns`** (`760 B`) | **-75.7%** | inline dictionary fast path |
| `DictionaryBench (256)` | `GeneratedDefaultRead` / `Write` | `24.53` / `12.45 µs` | **`20.09` / `11.16 µs`** | **-18.1% / -10.3%** | inline dictionary fast path |
| `DictionaryBench (4096)` | `GeneratedDefaultRead` | `494.85 µs` | **`426.18 µs`** | **-13.9%** | inline dictionary fast path |
| `CaseInsensitiveNestedBench` | `GeneratedDefaultRead` | `276.62 µs` (`58.7 KB`) | **`53.79 µs`** (`25.5 KB`) | **-80.6%** | Tier-1 case-insensitive read |

### `0.3.0` Tier-1 Prolog, Polymorphic & Extended-Scalar Routing A/B (vs. `v0.2.0`)

| Scenario | `v0.2.0` | `0.3.0` | Speedup |
| --- | ---: | ---: | ---: |
| `FlatStringProlog_Read_SourceGen` (`<?xml version="1.0"...?>`) | `7,340.8 ns` (`5,120 B`) | **`508.2 ns`** (`104 B`) | **14.4×** (`-98.0%` alloc) |
| `Poly_Write_SourceGen` (`[XmlPolymorphic]` / `xsi:type`) | `1,928.6 ns` (`4,272 B`) | **`165.8 ns`** (`312 B`) | **11.6×** (`-92.7%` alloc) |
| `FlatProlog_Read_SourceGen` (UTF-8 XML declaration) | `2,745.6 ns` (`3,448 B`) | **`375.3 ns`** (`104 B`) | **7.3×** (`-97.0%` alloc) |
| `FlatBomProlog_Read_SourceGen` (UTF-8 BOM + declaration) | `2,675.7 ns` (`3,448 B`) | **`392.2 ns`** (`104 B`) | **6.8×** (`-97.0%` alloc) |
| `Nested10Prolog_Read_SourceGen` (nested + declaration) | `14,654.8 ns` (`5,872 B`) | **`2,282.7 ns`** (`1,272 B`) | **6.4×** (`-78.3%` alloc) |
| `FlatProlog_Read_Reflection` | `2,276.5 ns` (`3,264 B`) | **`527.1 ns`** (`104 B`) | **4.3×** (`-96.8%` alloc) |
| `Poly_Read_SourceGen` | `2,460.3 ns` (`3,888 B`) | **`590.7 ns`** (`520 B`) | **4.2×** (`-86.6%` alloc) |
| `ExtendedScalar_Write_SourceGen` | `306.8 ns` (`328 B`) | **`135.1 ns`** (`288 B`) | **2.3×** |

### `0.3.0` E2E ASP.NET Core MVC & CoreWCF SOAP Throughput A/B (`.NET 10.0.16`)

| Suite & Workload | Mode | `v0.2.0` | `0.3.0` | vs. `v0.2.0` | vs. Native `System.Xml` / CoreWCF |
| --- | --- | ---: | ---: | ---: | ---: |
| **ASP.NET Core MVC (10 workloads, geomean)** | SourceGen | `4.74×` native | **`4.79×` native** | **+1.1%** | **4.79× faster**, **77.1%** fewer bytes |
| ASP.NET Core `flat POST` (`c=4`) | SourceGen | `66,410.9 req/s` | **`69,753.5 req/s`** | **+5.0%** | **3.69×** (`-82.2%` alloc) |
| ASP.NET Core `order-1mb GET` (`c=1`) | SourceGen | `884.9 req/s` | **`973.5 req/s`** | **+10.0%** | **4.30×** (`-90.5%` alloc) |
| ASP.NET Core `flat POST` (`c=4`) | Reflection | `40,863.3 req/s` | **`44,140.0 req/s`** | **+8.0%** | **2.33×** (`-82.2%` alloc) |
| **CoreWCF SOAP (5 workloads, geomean)** | SourceGen | `2.19×` native | **`2.23×` native** | **+1.8%** | **2.23× faster** (faster than `v0.2.0` on **5/5**) |
| CoreWCF `flat SOAP` (`c=1` / `c=4`) | SourceGen | `14,635` / `44,931 req/s` | **`15,527` / `45,483 req/s`** | **+6.1% / +1.2%** | **3.27× / 2.59×** (`-21.3%` / `-22.4%` alloc) |
| CoreWCF `order-10` / `order-1mb` SOAP | Reflection | `4,624` / `38.9 req/s` | **`4,916` / `52.4 req/s`** | **+6.3% / +34.7%** | **1.32× / 1.72×** |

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
| Isolated serializer write (`byte[]` / `Stream` / `string`, source gen, `0.3.0`) | **9.3×–9.9× faster** | **99%–100% fewer bytes** |
| Isolated serializer read (`byte[]` / `Stream` / `string`, source gen, `0.3.0`) | **7.6×–8.2× faster** | **98%–99.4% fewer bytes** |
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
- **Automated nightly CI regression tracking:** [`.github/workflows/nightly-benchmarks.yml`](../.github/workflows/nightly-benchmarks.yml) runs key `CoreXml.Benchmarks` scenarios nightly (and on manual `workflow_dispatch`) against the latest `v*` release tag and publishes a Markdown diff summary via [`tools/benchmarks/compare_bdn.py`](../tools/benchmarks/compare_bdn.py). To compare two local BenchmarkDotNet JSON artifact directories:

  ```bash
  python3 tools/benchmarks/compare_bdn.py \
    --baseline-dir ./artifacts-baseline \
    --candidate-dir ./artifacts-candidate \
    --baseline-label v0.4.0 \
    --candidate-label HEAD \
    --mean-threshold-pct 15.0 \
    --alloc-threshold-pct 5.0 \
    --fail-on-regression
  ```
