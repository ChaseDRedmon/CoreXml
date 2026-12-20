# Cross-Language PubMed XML Benchmark Report

End-to-end single-threaded, selective-query, and multi-threaded XML parsing benchmarks comparing `System.Text.Xml.Utf8XmlReader` (`stx` on .NET 10, .NET 11 JIT, and .NET 11 NativeAOT) against `System.Xml.XmlReader` (`sysxml`), Rust (`quick-xml`, `simdxml`), C++ (`pugixml`), and C (`libxml2`) on an authentic **198.79 MB (189.58 MiB)** NIH PubMed/MEDLINE 2026 baseline XML file (`pubmed26n0653.xml`) plus a **10.49 MB** attribute-dense stress corpus.

## Executive Highlights

- **Tier 1 Full-Document Streaming Scan (`pubmed26n0653.xml`, 1T pinned to CPU 0):** `stx` (`net11.0` JIT) achieves **347.19 ms (0.533 GiB/s / 0.573 GB/s)** with **0 B** managed allocations — **1.72× faster** than `System.Xml.XmlReader` (597.74 ms, 340.8 MiB allocated), **3.31× faster** than `libxml2` (1150.66 ms), and **1.21× faster** than Rust `quick-xml` (420.51 ms). `stx` (`net11.0-aot`) runs in **482.46 ms (0.384 GiB/s)** at **201.6 MiB** Peak RSS.
- **Tier 2 Selective PubMed Queries (1T, 100% verified exact counts & Q3 FNV-1a `0x72116f63628e4d12`):** `stx` (`net10.0` / `net11.0`) executes Q1 (`//MeshHeading`) in **327.95 / 335.63 ms**, Q2 (`//DescriptorName[@MajorTopicYN='Y']`) in **328.12 / 328.52 ms**, and Q3 (`//AbstractText` unescaped FNV-1a) in **336.98 / 343.25 ms** — all with **0 B managed heap allocation**, outperforming `sysxml` (418.48 / 426.70 / 467.45 ms), `pugixml` DOM (Q1 total: 521.05 ms, 1111.4 MiB RSS), and `libxml2` (pull & DOM), and matching/beating Rust `quick-xml` (335.46 / 342.26 / 340.15 ms) while using ~**3.1× less RAM** than `simdxml` (226.4 MiB vs 696.3 MiB; `simdxml` leads one-shot total wall time at 150.77 ms via structural-only indexing without end-tag or UTF-8 validation).
- **Tier 3 Multi-Threaded Chunked Scaling (12C / 24T):** `stx` (`net11.0`) scales to **3.676 GiB/s (3.947 GB/s)** on 12 physical cores and **5.082 GiB/s (5.457 GB/s)** on 24 threads (`stx` `net11.0-aot`: **4.046 GiB/s** at 24T; `quick-xml`: **5.078 GiB/s** at 24T), maintaining 100% exact single-threaded token/byte parity.

## Hardware, OS, Power Policy & Toolchains

| Component | Value |
|---|---|
| **CPU** | AMD Ryzen 9 5900X 12-Core Processor (12C / 24T; CCD 0: `0-5`, CCD 1: `6-11`, SMT: `12-23`) |
| **Caches & SIMD** | L1d 384 KiB (12 instances), L2 6 MiB (12 instances), L3 64 MiB (2 instances); AVX2: `True`, AVX-512: `False` |
| **CPU Scaling Policy (Observed)** | driver=`amd-pstate-epp`, governor=`powersave`, EPP=`balance_performance`, boost=`enabled`, max=`4954.5649 MHz` |
| **Memory** | 62.7 GiB RAM (entire XML file preloaded into contiguous RAM before warmup/timing; zero disk I/O in timed loops) |
| **OS / Kernel** | Linux 7.3.9-1-cachyos x86_64 GNU/Linux (CachyOS Linux) |
| **.NET Runtimes** | `Microsoft.NETCore.App 10.0.16, Microsoft.NETCore.App 11.0.1`; `DOTNET_gcServer=1`; NativeAOT `-p:PublishAot=true -p:OptimizationPreference=Speed -p:IlcInstructionSet=native` |
| **Rust Toolchain** | `rustc 1.93.1 (01f6ddf75 2026-02-11)`, `RUSTFLAGS="-C target-cpu=native"`, `lto="fat"`, `codegen-units=1`; `quick-xml 0.42.0`, `simdxml 0.2.1` |
| **C / C++ Toolchain** | `gcc (GCC) 16.2.1 20261122`, `-O3 -march=native -DNDEBUG`; `pugixml v1.15 (CMake FetchContent, -O3 -march=native)`; system `libxml2 2.15.4` (`XML_PARSE_HUGE \| XML_PARSE_NONET \| XML_PARSE_COMPACT`) |
| **Protocol** | Strictly sequential single-process runs, CPU-pinned via `taskset`, `warmup=3` (`warmup=65` on 10 MB attr-heavy across all engines so both `stx` and `sysxml` clear .NET Dynamic PGO's 30/60-call tier-up thresholds), `iters=20`; `min` / `median` (even midpoint) / `p95` (`ceil(0.95*n)-1`); Peak RSS via `/proc/self/status` `VmHWM` cross-checked with `os.wait4` |
| **Git Branch / Run UTC** | `bench/pubmed-suite` @ `512988baaf03` (2026-12-20T04:42:41Z) |

## Pinned Corpus Metadata

| Corpus | Filename | Source / Generator | Exact Bytes | Size (MB / MiB) | SHA-256 |
|---|---|---|---:|---:|---|
| **Primary (PubMed 2026 Baseline)** | `pubmed26n0653.xml` | [pubmed26n0653.xml.gz](https://ftp.ncbi.nlm.nih.gov/pubmed/baseline/pubmed26n0653.xml.gz) (NIH MD5 `cadfaff83189a98770cf21b3804796e3`) | `198,794,071` | 198.79 MB / 189.58 MiB | `9b51e60e471073bf268f8636a00bb6e161fbb249a77d40d346b4b3c42802b091` |
| **Secondary (Attribute-Dense Stress)** | `attr-heavy-10mb.xml` | `PubMedBench --generate-attr-heavy data/attr-heavy-10mb.xml --target-mb 10` | `10,489,332` | 10.49 MB / 10.00 MiB | `cf7382b32bbdf60828342488613a4b2278a5adbea0034cb2e7f3bd6745cffa9e` |

Notes on `pubmed26n0653.xml`: contains exactly **30,000** `<PubmedArticle>` records, **3,662,800** elements, **1,454,880** attributes, **22,731** `<AbstractText>` elements (6 empty, 2,095 containing XML entity references, 0 containing inline tags), and the real NIH external DOCTYPE declaration `<!DOCTYPE PubmedArticleSet SYSTEM "http://dtd.nlm.nih.gov/ncbi/pubmed/out/pubmed_250101.dtd">`.

## Anti-Cheating `--verify` Parity Ground Truth

Every engine and runtime passed the automated `--verify` gate prior to timed execution, and every timed iteration re-verified its counts/hash against these locked ground-truth values:

| Metric | `pubmed26n0653.xml` | `attr-heavy-10mb.xml` | Parity Scope |
|---|---:|---:|---|
| Tier 1 `element_count` | `3,662,800` | `61,025` | 100% identical across all Tier 1 & Tier 3 engines (`stx`, `sysxml`, `quick-xml`, `libxml2`, `simdxml`) |
| Tier 1 `attribute_count` | `1,454,880` | `621,686` | 100% identical across `stx`, `sysxml`, `quick-xml`, `libxml2` (and Tier 3 `stx`/`quick-xml`) |
| Tier 1 `text_node_count` (`non_ws`) | `7,325,750` (`2,378,676`) | `72,467` (`11,442`) | 100% identical across `stx`, `sysxml`, `quick-xml`, `libxml2` |
| Tier 1 Raw UTF-8 `total_text_bytes` | `89,870,817` | `461,514` | 100% identical across raw UTF-8 engines (`stx` all runtimes, `quick-xml`) |
| Tier 1 Decoded UTF-8 `total_text_bytes` | `89,817,683` | `415,746` | 100% identical across `sysxml`, `libxml2`, AND `stx.decoded_text_bytes` |
| Tier 1 Entity-Expansion Byte Delta | `53,134` B | `45,768` B | Exact difference (`raw - decoded`), 100% in non-whitespace text entities |
| Tier 2 Q1 `//MeshHeading` | `211,451` | `11,442` | 100% identical across all 12 engine/runtime variants |
| Tier 2 Q2 `//DescriptorName[@MajorTopicYN='Y']` | `48,993` | `5,708` | 100% identical across all 12 engine/runtime variants |
| Tier 2 Q3 `//AbstractText` count / decoded bytes | `22,731` / `15,304,674` B | `11,442` / `164,021` B | 100% identical across all primary engines (and `simdxml-lazy` on both corpora; see caveats) |
| Tier 2 Q3 64-bit FNV-1a Hash | `0x72116f63628e4d12` | `0xaabaa5f5723dc791` | Bit-for-bit identical across all verified engines |
| Tier 3 Parallel Invariance (`1, 4, 6, 12, 24T`) | Exact match to Tier 1 | N/A | `stx` (`net11.0`, `net11.0-aot`), `quick-xml`, and `simdxml` (`element_count`) |

## Tier 1: Full-Document Streaming Scan (`pubmed26n0653.xml`, 1T `taskset -c 0`)

Raw source CSV: [`pubmed-tier1-scan.csv`](pubmed-tier1-scan.csv)

| Engine | Runtime | Median (ms) | Min (ms) | P95 (ms) | GiB/s | GB/s | vs `sysxml` (`net11.0`) | Peak RSS (MiB) | Managed Alloc | Verified |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|:---:|
| `stx` | `net11.0` | **347.19** | 346.21 | 349.49 | **0.533** | 0.573 | 1.72× | 226.4 | 0 B | `true` |
| `stx` | `net10.0` | **347.70** | 344.76 | 352.04 | **0.532** | 0.572 | 1.72× | 227.7 | 0 B | `true` |
| `quick-xml` | `rust-1.93.1` | **420.51** | 411.87 | 434.58 | **0.440** | 0.473 | 1.42× | 192.3 | N/A (native) | `true` |
| `stx` | `net11.0-aot` | **482.46** | 480.76 | 488.60 | **0.384** | 0.412 | 1.24× | 201.6 | 0 B | `true` |
| `sysxml` | `net10.0` | **596.65** | 592.83 | 1811.70 | **0.310** | 0.333 | 1.00× | 246.5 | 340.8 MiB | `true` |
| `sysxml` | `net11.0` | **597.74** | 594.71 | 1351.66 | **0.310** | 0.333 | 1.00× | 244.4 | 340.8 MiB | `true` |
| `libxml2` | `c-gcc-16.2.1` | **1150.66** | 1146.14 | 1169.96 | **0.161** | 0.173 | 0.52× | 384.9 | N/A (native) | `true` |

## Tier 2: Selective PubMed Queries (`pubmed26n0653.xml`, 1T `taskset -c 0`)

Raw source CSV: [`pubmed-tier2-queries.csv`](pubmed-tier2-queries.csv)

For index/DOM engines (`simdxml`, `simdxml-lazy`, `pugixml`, `pugixml-inplace`, `libxml2-dom`), **Parse**, **Query**, and **Total** (`parse_i + query_i` per iteration before percentile aggregation) are shown side-by-side so one-shot vs amortized multi-query trade-offs are transparent. Streaming pull parsers perform parsing and query filtering in a single pass (`Parse` / `Query` shown as `—`).

### Q1: `//MeshHeading` (211,451 matches)

| Engine | Runtime | Mode | Parse (ms) | Query (ms) | Total Median (ms) | Total Min (ms) | Total P95 (ms) | Total GiB/s | Total GB/s | vs `sysxml` | Peak RSS (MiB) | Managed Alloc |
|---|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| `simdxml` | `rust-1.93.1` | Index + XPath (full) | 136.30 | 14.50 | **150.77** | 150.37 | 151.35 | **1.228** | 1.319 | 2.78× | 696.3 | N/A (native) |
| `simdxml-lazy` | `rust-1.93.1` | Lazy index + XPath | 155.93 | 5.23 | **161.13** | 160.15 | 161.69 | **1.149** | 1.234 | 2.60× | 235.1 | N/A (native) |
| `stx` | `net10.0` | Streaming pull (UTF-8) | — | — | **327.95** | 324.72 | 328.86 | **0.565** | 0.606 | 1.28× | 227.6 | 0 B |
| `quick-xml` | `rust-1.93.1` | Streaming pull (UTF-8) | — | — | **335.46** | 328.36 | 342.19 | **0.552** | 0.593 | 1.25× | 192.2 | N/A (native) |
| `stx` | `net11.0` | Streaming pull (UTF-8) | — | — | **335.63** | 332.89 | 337.85 | **0.552** | 0.592 | 1.25× | 226.4 | 0 B |
| `sysxml` | `net11.0` | Streaming pull (UTF-16) | — | — | **418.48** | 412.06 | 1637.12 | **0.442** | 0.475 | 1.00× | 242.5 | 676.8 KiB |
| `sysxml` | `net10.0` | Streaming pull (UTF-16) | — | — | **427.00** | 417.52 | 1555.78 | **0.434** | 0.466 | 0.98× | 244.5 | 676.7 KiB |
| `stx` | `net11.0-aot` | Streaming pull (UTF-8) | — | — | **450.40** | 448.25 | 452.73 | **0.411** | 0.441 | 0.93× | 201.5 | 0 B |
| `pugixml-inplace` | `cpp-g++-16.2.1` | DOM (in-place) + walk | 373.84 | 133.77 | **507.94** | 506.04 | 509.58 | **0.364** | 0.391 | 0.82× | 1111.2 | N/A (native) |
| `pugixml` | `cpp-g++-16.2.1` | DOM (copy) + walk | 387.12 | 133.47 | **521.05** | 518.32 | 523.70 | **0.355** | 0.382 | 0.80× | 1111.4 | N/A (native) |
| `libxml2` | `c-gcc-16.2.1` | Streaming pull (UTF-8) | — | — | **1020.76** | 1014.68 | 1036.66 | **0.181** | 0.195 | 0.41× | 384.8 | N/A (native) |
| `libxml2-dom` | `c-gcc-16.2.1` | DOM + walk | 1184.87 | 98.80 | **1283.45** | 1276.24 | 1293.13 | **0.144** | 0.155 | 0.33× | 1910.2 | N/A (native) |

### Q2: `//DescriptorName[@MajorTopicYN='Y']` (48,993 matches)

| Engine | Runtime | Mode | Parse (ms) | Query (ms) | Total Median (ms) | Total Min (ms) | Total P95 (ms) | Total GiB/s | Total GB/s | vs `sysxml` | Peak RSS (MiB) | Managed Alloc |
|---|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| `simdxml` | `rust-1.93.1` | Index + XPath (full) | 128.10 | 27.67 | **155.63** | 151.89 | 159.33 | **1.190** | 1.277 | 2.74× | 741.9 | N/A (native) |
| `simdxml-lazy` | `rust-1.93.1` | Lazy index + XPath | 151.71 | 10.30 | **161.91** | 161.37 | 163.31 | **1.143** | 1.228 | 2.64× | 244.6 | N/A (native) |
| `stx` | `net10.0` | Streaming pull (UTF-8) | — | — | **328.12** | 324.54 | 374.70 | **0.564** | 0.606 | 1.30× | 227.6 | 0 B |
| `stx` | `net11.0` | Streaming pull (UTF-8) | — | — | **328.52** | 326.53 | 330.41 | **0.564** | 0.605 | 1.30× | 226.6 | 0 B |
| `quick-xml` | `rust-1.93.1` | Streaming pull (UTF-8) | — | — | **342.26** | 337.55 | 348.80 | **0.541** | 0.581 | 1.25× | 192.2 | N/A (native) |
| `sysxml` | `net11.0` | Streaming pull (UTF-16) | — | — | **426.70** | 414.04 | 1664.91 | **0.434** | 0.466 | 1.00× | 244.0 | 5.5 MiB |
| `sysxml` | `net10.0` | Streaming pull (UTF-16) | — | — | **451.38** | 429.63 | 1495.11 | **0.410** | 0.440 | 0.95× | 246.0 | 5.5 MiB |
| `stx` | `net11.0-aot` | Streaming pull (UTF-8) | — | — | **458.42** | 457.13 | 460.81 | **0.404** | 0.434 | 0.93× | 201.7 | 0 B |
| `pugixml-inplace` | `cpp-g++-16.2.1` | DOM (in-place) + walk | 368.46 | 135.55 | **503.82** | 502.21 | 505.59 | **0.367** | 0.395 | 0.85× | 1111.4 | N/A (native) |
| `pugixml` | `cpp-g++-16.2.1` | DOM (copy) + walk | 389.06 | 135.75 | **524.70** | 523.30 | 526.12 | **0.353** | 0.379 | 0.81× | 1111.4 | N/A (native) |
| `libxml2` | `c-gcc-16.2.1` | Streaming pull (UTF-8) | — | — | **1042.66** | 1038.46 | 1048.65 | **0.178** | 0.191 | 0.41× | 384.8 | N/A (native) |
| `libxml2-dom` | `c-gcc-16.2.1` | DOM + walk | 1188.32 | 91.75 | **1281.57** | 1268.87 | 1289.83 | **0.144** | 0.155 | 0.33× | 1910.2 | N/A (native) |

### Q3: `//AbstractText` Unescaped Descendant Text + FNV-1a (22,731 elements, 15,304,674 B, `0x72116f63628e4d12`)

| Engine | Runtime | Mode | Parse (ms) | Query (ms) | Total Median (ms) | Total Min (ms) | Total P95 (ms) | Total GiB/s | Total GB/s | vs `sysxml` | Peak RSS (MiB) | Managed Alloc |
|---|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| `simdxml-lazy` | `rust-1.93.1` | Lazy index + XPath | 148.08 | 16.89 | **165.00** | 164.22 | 165.55 | **1.122** | 1.205 | 2.83× | 201.6 | N/A (native) |
| `simdxml` | `rust-1.93.1` | Index + XPath (full) | 125.74 | 45.98 | **171.66** | 170.95 | 172.22 | **1.079** | 1.158 | 2.72× | 737.5 | N/A (native) |
| `stx` | `net10.0` | Streaming pull (UTF-8) | — | — | **336.98** | 334.13 | 347.73 | **0.549** | 0.590 | 1.39× | 228.5 | 0 B |
| `quick-xml` | `rust-1.93.1` | Streaming pull (UTF-8) | — | — | **340.15** | 330.98 | 349.56 | **0.544** | 0.584 | 1.37× | 192.2 | N/A (native) |
| `stx` | `net11.0` | Streaming pull (UTF-8) | — | — | **343.25** | 340.15 | 344.43 | **0.539** | 0.579 | 1.36× | 226.7 | 0 B |
| `sysxml` | `net10.0` | Streaming pull (UTF-16) | — | — | **463.35** | 456.54 | 1550.53 | **0.400** | 0.429 | 1.01× | 246.8 | 30.4 MiB |
| `sysxml` | `net11.0` | Streaming pull (UTF-16) | — | — | **467.45** | 461.12 | 1699.18 | **0.396** | 0.425 | 1.00× | 245.0 | 30.4 MiB |
| `stx` | `net11.0-aot` | Streaming pull (UTF-8) | — | — | **471.21** | 469.35 | 472.65 | **0.393** | 0.422 | 0.99× | 201.6 | 0 B |
| `pugixml-inplace` | `cpp-g++-16.2.1` | DOM (in-place) + walk | 368.48 | 162.42 | **530.98** | 529.32 | 532.27 | **0.349** | 0.374 | 0.88× | 1111.4 | N/A (native) |
| `pugixml` | `cpp-g++-16.2.1` | DOM (copy) + walk | 388.13 | 162.99 | **550.93** | 548.82 | 553.21 | **0.336** | 0.361 | 0.85× | 1111.4 | N/A (native) |
| `libxml2` | `c-gcc-16.2.1` | Streaming pull (UTF-8) | — | — | **1034.32** | 1028.55 | 1037.85 | **0.179** | 0.192 | 0.45× | 384.9 | N/A (native) |
| `libxml2-dom` | `c-gcc-16.2.1` | DOM + walk | 1197.04 | 109.69 | **1306.99** | 1292.26 | 1312.38 | **0.142** | 0.152 | 0.36× | 1910.2 | N/A (native) |

## Tier 3: Multi-Threaded Parallel Scan Scaling (`pubmed26n0653.xml`)

Raw source CSV: [`pubmed-tier3-scaling.csv`](pubmed-tier3-scaling.csv)

Thread pinning respects AMD Ryzen 9 5900X topology: `1T` (`0`), `4T` (`0-3`, CCD 0), `6T` (`0-5`, CCD 0), `12T` (`0-11`, all physical cores), `24T` (`0-23`, all SMT threads).

| Engine | Runtime | Threads | CPU Pin | Median (ms) | Min (ms) | P95 (ms) | GiB/s | GB/s | Scaling vs 1T | Peak RSS (MiB) | Managed Alloc | Verified |
|---|---|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|:---:|
| `stx` | `net11.0` | 1 | `0` | **353.12** | 350.18 | 354.50 | **0.524** | 0.563 | 1.00× | 226.6 | 0 B | `true` |
| `stx` | `net11.0` | 4 | `0-3` | **104.56** | 102.62 | 114.19 | **1.771** | 1.901 | 3.38× | 229.4 | 2.2 KiB | `true` |
| `stx` | `net11.0` | 6 | `0-5` | **70.93** | 69.72 | 80.81 | **2.610** | 2.803 | 4.98× | 229.7 | 2.7 KiB | `true` |
| `stx` | `net11.0` | 12 | `0-11` | **50.37** | 39.82 | 54.17 | **3.676** | 3.947 | 7.01× | 231.1 | 4.1 KiB | `true` |
| `stx` | `net11.0` | 24 | `0-23` | **36.43** | 31.52 | 93.22 | **5.082** | 5.457 | 9.69× | 232.3 | 7.0 KiB | `true` |
| `stx` | `net11.0-aot` | 1 | `0` | **475.22** | 473.87 | 477.86 | **0.390** | 0.418 | 1.00× | 201.7 | 0 B | `true` |
| `stx` | `net11.0-aot` | 4 | `0-3` | **136.98** | 135.55 | 138.43 | **1.352** | 1.451 | 3.47× | 202.0 | 2.2 KiB | `true` |
| `stx` | `net11.0-aot` | 6 | `0-5` | **92.56** | 90.89 | 93.72 | **2.000** | 2.148 | 5.13× | 202.0 | 2.7 KiB | `true` |
| `stx` | `net11.0-aot` | 12 | `0-11` | **62.33** | 50.28 | 67.98 | **2.970** | 3.189 | 7.62× | 202.1 | 4.0 KiB | `true` |
| `stx` | `net11.0-aot` | 24 | `0-23` | **45.76** | 44.20 | 48.11 | **4.046** | 4.344 | 10.39× | 202.5 | 6.8 KiB | `true` |
| `quick-xml` | `rust-1.93.1` | 1 | `0` | **414.06** | 410.32 | 423.97 | **0.447** | 0.480 | 1.00× | 192.3 | N/A (native) | `true` |
| `quick-xml` | `rust-1.93.1` | 4 | `0-3` | **123.88** | 119.34 | 130.67 | **1.495** | 1.605 | 3.34× | 192.3 | N/A (native) | `true` |
| `quick-xml` | `rust-1.93.1` | 6 | `0-5` | **85.77** | 81.84 | 89.85 | **2.159** | 2.318 | 4.83× | 192.4 | N/A (native) | `true` |
| `quick-xml` | `rust-1.93.1` | 12 | `0-11` | **54.65** | 45.27 | 70.01 | **3.388** | 3.638 | 7.58× | 192.6 | N/A (native) | `true` |
| `quick-xml` | `rust-1.93.1` | 24 | `0-23` | **36.46** | 34.82 | 39.91 | **5.078** | 5.453 | 11.36× | 193.0 | N/A (native) | `true` |
| `simdxml` | `rust-1.93.1` | 1 | `0` | **131.97** | 131.32 | 132.33 | **1.403** | 1.506 | 1.00× | 696.3 | N/A (native) | `true` |
| `simdxml` | `rust-1.93.1` | 4 | `0-3` | **148.97** | 145.50 | 150.46 | **1.243** | 1.335 | 0.89× | 960.9 | N/A (native) | `true` |
| `simdxml` | `rust-1.93.1` | 6 | `0-5` | **141.69** | 139.90 | 143.65 | **1.307** | 1.403 | 0.93× | 1045.2 | N/A (native) | `true` |
| `simdxml` | `rust-1.93.1` | 12 | `0-11` | **162.44** | 160.64 | 168.89 | **1.140** | 1.224 | 0.81× | 1005.4 | N/A (native) | `true` |
| `simdxml` | `rust-1.93.1` | 24 | `0-23` | **146.28** | 143.94 | 148.59 | **1.266** | 1.359 | 0.90× | 1679.8 | N/A (native) | `true` |

## Secondary Stress Corpus: 10 MB Attribute-Dense XML (`attr-heavy-10mb.xml`, 1T `taskset -c 0`)

Raw source CSV: [`attr-heavy-benchmarks.csv`](attr-heavy-benchmarks.csv)

Synthetic deterministic document (10,489,332 bytes, 61,025 elements, 621,686 attributes, ~10.2 attributes/element, `quote_ratio ≈ 12.74 > 5.0` activating `simdxml`'s AVX2 `parse_two_stage` quote-masking kernel) designed to isolate attribute scanning and quote-masking hot paths.

### Attr-Heavy Tier 1: Streaming Scan

| Engine | Runtime | Median (ms) | Min (ms) | P95 (ms) | GiB/s | GB/s | vs `sysxml` | Peak RSS (MiB) | Managed Alloc |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|
| `sysxml` | `net11.0` | **23.62** | 23.12 | 24.61 | **0.414** | 0.444 | 1.00× | 66.0 | 4.0 MiB |
| `quick-xml` | `rust-1.93.1` | **24.84** | 24.58 | 24.96 | **0.393** | 0.422 | 0.95× | 12.6 | N/A (native) |
| `stx` | `net11.0` | **35.48** | 35.30 | 35.73 | **0.275** | 0.296 | 0.67× | 48.4 | 0 B |
| `stx` | `net11.0-aot` | **41.54** | 41.47 | 41.76 | **0.235** | 0.253 | 0.57× | 22.0 | 0 B |
| `libxml2` | `c-gcc-16.2.1` | **76.71** | 76.14 | 77.71 | **0.127** | 0.137 | 0.31× | 25.6 | N/A (native) |

### Attr-Heavy Tier 2 Q1: `//MeshHeading` (11,442 matches)

| Engine | Runtime | Mode | Parse (ms) | Query (ms) | Total Median (ms) | Total Min (ms) | Total P95 (ms) | Total GiB/s | Total GB/s | vs `sysxml` | Peak RSS (MiB) | Managed Alloc |
|---|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| `simdxml` | `rust-1.93.1` | Index + XPath (full) | 5.99 | 0.11 | **6.10** | 6.04 | 6.23 | **1.601** | 1.719 | 3.09× | 25.6 | N/A (native) |
| `simdxml-lazy` | `rust-1.93.1` | Lazy index + XPath | 6.70 | 0.12 | **6.82** | 6.76 | 7.18 | **1.433** | 1.538 | 2.76× | 14.8 | N/A (native) |
| `quick-xml` | `rust-1.93.1` | Streaming pull (UTF-8) | — | — | **8.70** | 8.65 | 8.72 | **1.123** | 1.206 | 2.17× | 12.7 | N/A (native) |
| `sysxml` | `net11.0` | Streaming pull (UTF-16) | — | — | **18.85** | 18.71 | 19.53 | **0.518** | 0.556 | 1.00× | 66.1 | 1.5 MiB |
| `pugixml-inplace` | `cpp-g++-16.2.1` | DOM (in-place) + walk | 16.33 | 3.42 | **19.74** | 19.50 | 20.52 | **0.495** | 0.531 | 0.95× | 56.1 | N/A (native) |
| `pugixml` | `cpp-g++-16.2.1` | DOM (copy) + walk | 17.82 | 3.20 | **21.04** | 20.88 | 21.38 | **0.464** | 0.498 | 0.90× | 56.0 | N/A (native) |
| `stx` | `net11.0` | Streaming pull (UTF-8) | — | — | **34.98** | 34.88 | 35.06 | **0.279** | 0.300 | 0.54× | 48.2 | 0 B |
| `stx` | `net11.0-aot` | Streaming pull (UTF-8) | — | — | **41.58** | 41.44 | 41.71 | **0.235** | 0.252 | 0.45× | 22.1 | 0 B |
| `libxml2-dom` | `c-gcc-16.2.1` | DOM + walk | 64.62 | 5.28 | **69.94** | 69.15 | 70.46 | **0.140** | 0.150 | 0.27× | 176.4 | N/A (native) |
| `libxml2` | `c-gcc-16.2.1` | Streaming pull (UTF-8) | — | — | **74.43** | 73.46 | 75.44 | **0.131** | 0.141 | 0.25× | 25.6 | N/A (native) |

### Attr-Heavy Tier 2 Q2: `//DescriptorName[@MajorTopicYN='Y']` (5,708 matches)

| Engine | Runtime | Mode | Parse (ms) | Query (ms) | Total Median (ms) | Total Min (ms) | Total P95 (ms) | Total GiB/s | Total GB/s | vs `sysxml` | Peak RSS (MiB) | Managed Alloc |
|---|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| `simdxml` | `rust-1.93.1` | Index + XPath (full) | 3.98 | 1.15 | **5.14** | 5.11 | 5.16 | **1.902** | 2.042 | 4.13× | 27.3 | N/A (native) |
| `simdxml-lazy` | `rust-1.93.1` | Lazy index + XPath | 6.44 | 0.65 | **7.09** | 7.03 | 7.12 | **1.379** | 1.480 | 2.99× | 14.4 | N/A (native) |
| `quick-xml` | `rust-1.93.1` | Streaming pull (UTF-8) | — | — | **9.47** | 9.45 | 9.53 | **1.031** | 1.107 | 2.24× | 12.6 | N/A (native) |
| `pugixml-inplace` | `cpp-g++-16.2.1` | DOM (in-place) + walk | 16.66 | 3.44 | **20.11** | 19.96 | 20.65 | **0.486** | 0.522 | 1.05× | 56.1 | N/A (native) |
| `pugixml` | `cpp-g++-16.2.1` | DOM (copy) + walk | 17.71 | 3.30 | **21.01** | 20.88 | 21.25 | **0.465** | 0.499 | 1.01× | 56.1 | N/A (native) |
| `sysxml` | `net11.0` | Streaming pull (UTF-16) | — | — | **21.20** | 21.04 | 21.85 | **0.461** | 0.495 | 1.00× | 66.3 | 1.8 MiB |
| `stx` | `net11.0` | Streaming pull (UTF-8) | — | — | **35.30** | 35.13 | 35.59 | **0.277** | 0.297 | 0.60× | 48.4 | 0 B |
| `stx` | `net11.0-aot` | Streaming pull (UTF-8) | — | — | **41.20** | 41.09 | 41.45 | **0.237** | 0.255 | 0.51× | 22.1 | 0 B |
| `libxml2-dom` | `c-gcc-16.2.1` | DOM + walk | 65.52 | 5.73 | **71.21** | 70.02 | 72.17 | **0.137** | 0.147 | 0.30× | 176.4 | N/A (native) |
| `libxml2` | `c-gcc-16.2.1` | Streaming pull (UTF-8) | — | — | **74.21** | 73.88 | 74.81 | **0.132** | 0.141 | 0.29× | 25.6 | N/A (native) |

### Attr-Heavy Tier 2 Q3: `//AbstractText` (11,442 elements, `0xaabaa5f5723dc791`)

| Engine | Runtime | Mode | Parse (ms) | Query (ms) | Total Median (ms) | Total Min (ms) | Total P95 (ms) | Total GiB/s | Total GB/s | vs `sysxml` | Peak RSS (MiB) | Managed Alloc |
|---|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| `simdxml` | `rust-1.93.1` | Index + XPath (full) | 6.18 | 1.34 | **7.52** | 7.43 | 7.75 | **1.298** | 1.394 | 2.63× | 24.7 | N/A (native) |
| `simdxml-lazy` | `rust-1.93.1` | Lazy index + XPath | 6.77 | 0.83 | **7.60** | 7.58 | 7.65 | **1.286** | 1.380 | 2.60× | 15.1 | N/A (native) |
| `quick-xml` | `rust-1.93.1` | Streaming pull (UTF-8) | — | — | **9.01** | 8.91 | 9.04 | **1.085** | 1.165 | 2.19× | 12.6 | N/A (native) |
| `sysxml` | `net11.0` | Streaming pull (UTF-16) | — | — | **19.75** | 19.48 | 20.51 | **0.494** | 0.531 | 1.00× | 66.5 | 2.1 MiB |
| `pugixml-inplace` | `cpp-g++-16.2.1` | DOM (in-place) + walk | 16.39 | 3.76 | **20.14** | 19.98 | 20.54 | **0.485** | 0.521 | 0.98× | 56.1 | N/A (native) |
| `pugixml` | `cpp-g++-16.2.1` | DOM (copy) + walk | 18.27 | 3.62 | **21.89** | 21.61 | 22.88 | **0.446** | 0.479 | 0.90× | 55.9 | N/A (native) |
| `stx` | `net11.0` | Streaming pull (UTF-8) | — | — | **36.57** | 36.47 | 36.84 | **0.267** | 0.287 | 0.54× | 48.7 | 0 B |
| `stx` | `net11.0-aot` | Streaming pull (UTF-8) | — | — | **42.73** | 42.49 | 43.06 | **0.229** | 0.245 | 0.46× | 22.0 | 0 B |
| `libxml2-dom` | `c-gcc-16.2.1` | DOM + walk | 64.87 | 5.40 | **70.22** | 69.26 | 71.27 | **0.139** | 0.149 | 0.28× | 176.5 | N/A (native) |
| `libxml2` | `c-gcc-16.2.1` | Streaming pull (UTF-8) | — | — | **74.34** | 73.62 | 75.10 | **0.131** | 0.141 | 0.27× | 25.6 | N/A (native) |

## Methodology, Caveats & Fair-Comparison Notes

1. **CPU Scaling Policy:** All measurements ran unprivileged under Linux `amd-pstate-epp` with governor `powersave` and EPP `balance_performance` (frequency boost `enabled`, max `4954.5649 MHz`). No `sudo` or governor overrides were used; every process ran strictly sequentially with zero concurrent heavy workloads and explicit `taskset` CPU pinning.
2. **`Utf8XmlReader` External DOCTYPE Prolog Skip:** `System.Text.Xml.Utf8XmlReader` is secure-by-default and prohibits `<!DOCTYPE ...>` (`DtdProhibited`). Inside the timed benchmark function (never outside), the `stx` harness invokes a strict, zero-allocation `PrologSlicer.SlicePastExternalDoctypeProlog` helper that skips an external-only `<!DOCTYPE ...>` declaration and fails closed (throws) if any internal DTD subset `[...]` is present. `doctype_prolog_skipped` is recorded as `true` on `pubmed26n0653.xml` and `false` on `attr-heavy-10mb.xml`.
3. **`simdxml 0.2.1` Architectural Scope & Upstream `lazy.rs` Caveat:** `simdxml` is a structural-only index builder — unlike `Utf8XmlReader`, `System.Xml.XmlReader`, `quick-xml` (`check_end_names = true`), `pugixml`, and `libxml2`, `simdxml` does **not** verify end-tag name matching or UTF-8 validity during parsing, and its full index consumes ~3.2–3.8× input file RAM (~660–760 MiB RSS on the 199 MB file). Its lazy CSR builder (`ensure_indices()`) spawns internal threads via `std::thread::scope` when `tag_count >= 10,000`; pinning single-threaded Tier 2 runs with `taskset -c 0` ensures strict 1-logical-CPU confinement. Additionally, upstream `simdxml 0.2.1`'s `parse_for_xpath` (`src/index/lazy.rs`) contains a known bug that silently drops text preceding and inside unindexed inline child tags (e.g., `<i>`, `<sup>`, `<sub>` inside `<AbstractText>`); `simdxml-lazy` passes `--verify` on `pubmed26n0653.xml` only because this 2010-era baseline shard contains `0` inline markup tags inside `<AbstractText>` (2,095 abstracts contain XML entity references, which our harness decodes via `XmlIndex::decode_entities`), and would diverge on post-2017 PubMed shards with inline HTML formatting inside abstracts. Finally, `simdxml::parallel::parse_parallel` merges per-thread structural arrays sequentially into one large `XmlIndex`, limiting multi-threaded scaling in Tier 3 compared to streaming chunked scans.
4. **Tier 1 Raw UTF-8 vs Entity-Decoded Text Bytes:** `stx` and `quick-xml` accumulate raw UTF-8 text/CDATA/whitespace byte lengths inside the root element (`depth >= 1`) without decoding entities on the hot scan path (`89,870,817` B on PubMed; `461,514` B on attr-heavy), whereas `sysxml` and `libxml2` always decode entities (`89,817,683` B on PubMed; `415,746` B on attr-heavy). In `--verify` mode, `stx` also computes `decoded_text_bytes`, proving exact 0-byte discrepancy (`entity delta = 53,134` B on PubMed, `45,768` B on attr-heavy) across all 4 streaming engines.
5. **DOM Engines (`pugixml` & `libxml2-dom`):** `pugixml` is benchmarked in both non-mutating `load_buffer` (`pugixml`) and destructive `load_buffer_inplace` (`pugixml-inplace`, with buffer scratch copy performed outside the timed parse loop) modes using `pugi::parse_default | pugi::parse_ws_pcdata` so inter-inline-tag whitespace matches XML 1.0 Infoset semantics. `libxml2` uses `XML_PARSE_HUGE | XML_PARSE_NONET | XML_PARSE_COMPACT` to allow >10 MB documents without network DTD access.
6. **.NET JIT (Dynamic PGO) vs NativeAOT & Warmup Convergence:** With `warmup=3` on the 198.79 MB PubMed corpus (~14M reader tokens/pass), .NET 10/11 JIT promotes hot loops in `Utf8XmlReader` to Tier-1 Dynamic PGO code, outperforming static NativeAOT (`net11.0-aot`) on steady-state throughput by ~1.3–1.4×, while NativeAOT delivers lower Peak RSS (no JIT/tiering memory overhead) and zero warmup latency. On the much smaller 10.49 MB `attr-heavy-10mb.xml` corpus (~18–36 ms/pass), `warmup=65` is applied uniformly across all engines so `.NET 11.0` clears both the 30-call R2R->Tier-0-instrumented and 60-call Tier-0->Tier-1 Dynamic PGO transitions for both `stx` and `sysxml`. On this attribute-dense corpus (~10.2 attributes/element), `Utf8XmlReader` yields each attribute token individually while `quick-xml` (Tier 2) and `sysxml` defer/skip non-matching attributes, highlighting SIMD attribute-scanning / start-tag fast-skip as a concrete optimization target for attribute-heavy XML.
7. **Peak RSS Measurement:** Each process reports its own Linux `/proc/self/status` `VmHWM` (reset cleanly on `execve`), and the Python orchestrator independently records `os.wait4(pid, 0).ru_maxrss` for cross-checking.
