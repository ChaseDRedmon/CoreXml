```

BenchmarkDotNet v0.16.0-preview.2, Linux CachyOS
AMD Ryzen 9 5900X 1.73GHz, 1 CPU, 24 logical and 12 physical cores
Memory: 62.71 GB Total, 28.74 GB Available
.NET SDK 11.0.101
  [Host]   : .NET 11.0.1 (11.0.1, 11.0.126.57004), X64 RyuJIT x86-64-v3
  ShortRun : .NET 11.0.1 (11.0.1, 11.0.126.57004), X64 RyuJIT x86-64-v3

Job=ShortRun  Runtime=.NET 11.0  Toolchain=InProcessEmitToolchain
IterationCount=3  LaunchCount=1  WarmupCount=3

```
| Method                 | Shape   | Mean      | Error     | StdDev    | Ratio | RatioSD | Gen0   | Gen1   | Allocated | Alloc Ratio |
|----------------------- |-------- |----------:|----------:|----------:|------:|--------:|-------:|-------:|----------:|------------:|
| **NativeRead**             | **Escaped** | **59.956 μs** | **6.4979 μs** | **0.3562 μs** |  **1.00** |    **0.00** | **5.0049** | **0.7324** |  **82.19 KB** |        **1.00** |
| ReflectionRead         | Escaped | 63.850 μs | 3.6890 μs | 0.2022 μs |  1.06 |    0.01 | 1.0986 |      - |  19.58 KB |        0.24 |
| GeneratedDefaultRead   | Escaped | 63.324 μs | 0.5592 μs | 0.0307 μs |  1.06 |    0.01 | 1.0986 |      - |  19.58 KB |        0.24 |
| GeneratedMetadataRead  | Escaped | 95.449 μs | 5.9710 μs | 0.3273 μs |  1.59 |    0.01 | 1.2207 |      - |  21.62 KB |        0.26 |
|                        |         |           |           |           |       |         |        |        |           |             |
| **NativeRead**             | **Plain**   | **21.763 μs** | **3.4916 μs** | **0.1914 μs** |  **1.00** |    **0.00** | **5.5237** | **0.9155** |  **90.65 KB** |        **1.00** |
| ReflectionRead         | Plain   |  1.508 μs | 0.5021 μs | 0.0275 μs |  0.07 |    0.00 | 1.1959 | 0.0744 |  19.58 KB |        0.22 |
| GeneratedDefaultRead   | Plain   |  1.502 μs | 0.8788 μs | 0.0482 μs |  0.07 |    0.00 | 1.1959 |      - |  19.58 KB |        0.22 |
| GeneratedMetadataRead  | Plain   |  4.048 μs | 0.5851 μs | 0.0321 μs |  0.19 |    0.00 | 1.3199 | 0.0992 |  21.62 KB |        0.24 |
|                        |         |           |           |           |       |         |        |        |           |             |
| **NativeRead**             | **Unicode** | **34.762 μs** | **5.9178 μs** | **0.3244 μs** |  **1.00** |    **0.00** | **5.6763** | **0.9155** |  **93.06 KB** |        **1.00** |
| ReflectionRead         | Unicode | 38.260 μs | 0.7568 μs | 0.0415 μs |  1.10 |    0.01 | 1.1597 | 0.0610 |  19.58 KB |        0.21 |
| GeneratedDefaultRead   | Unicode | 37.051 μs | 2.0910 μs | 0.1146 μs |  1.07 |    0.01 | 1.1597 |      - |  19.58 KB |        0.21 |
| GeneratedMetadataRead  | Unicode | 42.955 μs | 1.5363 μs | 0.0842 μs |  1.24 |    0.01 | 1.2817 | 0.0610 |  21.62 KB |        0.23 |
|                        |         |           |           |           |       |         |        |        |           |             |
| **NativeWrite**            | **Escaped** | **14.768 μs** | **8.6475 μs** | **0.4740 μs** |  **1.00** |    **0.00** | **7.6141** | **1.4954** | **124.79 KB** |        **1.00** |
| ReflectionWrite        | Escaped | 10.375 μs | 0.2435 μs | 0.0133 μs |  0.70 |    0.02 | 1.6327 |      - |  26.92 KB |        0.22 |
| GeneratedDefaultWrite  | Escaped | 10.214 μs | 1.6360 μs | 0.0897 μs |  0.69 |    0.02 | 1.6327 |      - |  26.92 KB |        0.22 |
| GeneratedMetadataWrite | Escaped | 10.544 μs | 0.6266 μs | 0.0343 μs |  0.71 |    0.02 | 1.6327 |      - |  26.92 KB |        0.22 |
|                        |         |           |           |           |       |         |        |        |           |             |
| **NativeWrite**            | **Plain**   |  **6.266 μs** | **1.4311 μs** | **0.0784 μs** |  **1.00** |    **0.00** | **2.1744** | **0.0916** |  **35.62 KB** |        **1.00** |
| ReflectionWrite        | Plain   |  1.596 μs | 1.0017 μs | 0.0549 μs |  0.25 |    0.01 | 0.6008 |      - |   9.84 KB |        0.28 |
| GeneratedDefaultWrite  | Plain   |  1.497 μs | 0.4505 μs | 0.0247 μs |  0.24 |    0.00 | 0.6008 |      - |   9.84 KB |        0.28 |
| GeneratedMetadataWrite | Plain   |  1.646 μs | 0.6003 μs | 0.0329 μs |  0.26 |    0.01 | 0.6008 |      - |   9.84 KB |        0.28 |
|                        |         |           |           |           |       |         |        |        |           |             |
| **NativeWrite**            | **Unicode** | **26.806 μs** | **6.2334 μs** | **0.3417 μs** |  **1.00** |    **0.00** | **4.0894** | **0.3357** |  **66.98 KB** |        **1.00** |
| ReflectionWrite        | Unicode | 11.827 μs | 0.5891 μs | 0.0323 μs |  0.44 |    0.01 | 1.0376 |      - |  17.16 KB |        0.26 |
| GeneratedDefaultWrite  | Unicode | 11.557 μs | 0.5876 μs | 0.0322 μs |  0.43 |    0.00 | 1.0376 |      - |  17.16 KB |        0.26 |
| GeneratedMetadataWrite | Unicode | 11.864 μs | 2.7571 μs | 0.1511 μs |  0.44 |    0.01 | 1.0376 |      - |  17.16 KB |        0.26 |
