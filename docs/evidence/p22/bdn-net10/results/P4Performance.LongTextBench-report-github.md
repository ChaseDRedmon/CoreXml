```

BenchmarkDotNet v0.15.8, Linux CachyOS
AMD Ryzen 9 5900X 1.73GHz, 1 CPU, 24 logical and 12 physical cores
.NET SDK 11.0.101
  [Host]   : .NET 10.0.8 (10.0.8, 10.0.826.23019), X64 RyuJIT x86-64-v3
  ShortRun : .NET 10.0.8 (10.0.8, 10.0.826.23019), X64 RyuJIT x86-64-v3

Job=ShortRun  IterationCount=3  LaunchCount=1
WarmupCount=3

```
| Method                 | Shape   | Mean      | Error     | StdDev    | Ratio | RatioSD | Gen0   | Gen1   | Allocated | Alloc Ratio |
|----------------------- |-------- |----------:|----------:|----------:|------:|--------:|-------:|-------:|----------:|------------:|
| **NativeRead**             | **Escaped** | **59.043 μs** | **2.3077 μs** | **0.1265 μs** |  **1.00** |    **0.00** | **5.0049** | **0.9155** |  **82.18 KB** |        **1.00** |
| ReflectionRead         | Escaped | 63.995 μs | 2.4996 μs | 0.1370 μs |  1.08 |    0.00 | 1.0986 |      - |  19.58 KB |        0.24 |
| GeneratedDefaultRead   | Escaped | 63.814 μs | 3.7180 μs | 0.2038 μs |  1.08 |    0.00 | 1.0986 |      - |  19.58 KB |        0.24 |
| GeneratedMetadataRead  | Escaped | 97.776 μs | 7.0378 μs | 0.3858 μs |  1.66 |    0.01 | 1.2207 |      - |  21.62 KB |        0.26 |
|                        |         |           |           |           |       |         |        |        |           |             |
| **NativeRead**             | **Plain**   | **14.158 μs** | **3.5455 μs** | **0.1943 μs** |  **1.00** |    **0.02** | **5.5389** | **0.9155** |  **90.64 KB** |        **1.00** |
| ReflectionRead         | Plain   |  1.488 μs | 0.5504 μs | 0.0302 μs |  0.11 |    0.00 | 1.1959 | 0.0782 |  19.58 KB |        0.22 |
| GeneratedDefaultRead   | Plain   |  1.358 μs | 0.4842 μs | 0.0265 μs |  0.10 |    0.00 | 1.1959 |      - |  19.58 KB |        0.22 |
| GeneratedMetadataRead  | Plain   |  3.944 μs | 0.3329 μs | 0.0182 μs |  0.28 |    0.00 | 1.3199 | 0.1068 |  21.62 KB |        0.24 |
|                        |         |           |           |           |       |         |        |        |           |             |
| **NativeRead**             | **Unicode** | **23.500 μs** | **3.0829 μs** | **0.1690 μs** |  **1.00** |    **0.01** | **5.6763** | **1.4038** |  **93.05 KB** |        **1.00** |
| ReflectionRead         | Unicode | 32.910 μs | 0.1285 μs | 0.0070 μs |  1.40 |    0.01 | 1.1597 | 0.0610 |  19.58 KB |        0.21 |
| GeneratedDefaultRead   | Unicode | 32.361 μs | 0.4696 μs | 0.0257 μs |  1.38 |    0.01 | 1.1597 |      - |  19.58 KB |        0.21 |
| GeneratedMetadataRead  | Unicode | 35.411 μs | 1.2888 μs | 0.0706 μs |  1.51 |    0.01 | 1.2207 |      - |  21.62 KB |        0.23 |
|                        |         |           |           |           |       |         |        |        |           |             |
| **NativeWrite**            | **Escaped** | **27.452 μs** | **2.4594 μs** | **0.1348 μs** |  **1.00** |    **0.01** | **7.5989** | **1.4648** | **124.79 KB** |        **1.00** |
| ReflectionWrite        | Escaped |  9.998 μs | 1.6798 μs | 0.0921 μs |  0.36 |    0.00 | 1.6327 |      - |  26.92 KB |        0.22 |
| GeneratedDefaultWrite  | Escaped |  9.851 μs | 0.8516 μs | 0.0467 μs |  0.36 |    0.00 | 1.6327 |      - |  26.92 KB |        0.22 |
| GeneratedMetadataWrite | Escaped | 10.361 μs | 1.1156 μs | 0.0611 μs |  0.38 |    0.00 | 1.6327 |      - |  26.92 KB |        0.22 |
|                        |         |           |           |           |       |         |        |        |           |             |
| **NativeWrite**            | **Plain**   |  **6.177 μs** | **2.4629 μs** | **0.1350 μs** |  **1.00** |    **0.03** | **2.1744** | **0.0916** |  **35.62 KB** |        **1.00** |
| ReflectionWrite        | Plain   |  1.675 μs | 0.2309 μs | 0.0127 μs |  0.27 |    0.01 | 0.6008 |      - |   9.84 KB |        0.28 |
| GeneratedDefaultWrite  | Plain   |  1.501 μs | 0.4962 μs | 0.0272 μs |  0.24 |    0.01 | 0.6008 |      - |   9.84 KB |        0.28 |
| GeneratedMetadataWrite | Plain   |  1.658 μs | 0.8582 μs | 0.0470 μs |  0.27 |    0.01 | 0.6008 |      - |   9.84 KB |        0.28 |
|                        |         |           |           |           |       |         |        |        |           |             |
| **NativeWrite**            | **Unicode** | **31.020 μs** | **0.5729 μs** | **0.0314 μs** |  **1.00** |    **0.00** | **4.0894** | **0.3052** |  **66.98 KB** |        **1.00** |
| ReflectionWrite        | Unicode | 11.242 μs | 0.8042 μs | 0.0441 μs |  0.36 |    0.00 | 1.0376 |      - |  17.16 KB |        0.26 |
| GeneratedDefaultWrite  | Unicode | 10.940 μs | 1.3540 μs | 0.0742 μs |  0.35 |    0.00 | 1.0376 |      - |  17.16 KB |        0.26 |
| GeneratedMetadataWrite | Unicode | 11.260 μs | 0.3316 μs | 0.0182 μs |  0.36 |    0.00 | 1.0376 |      - |  17.16 KB |        0.26 |
