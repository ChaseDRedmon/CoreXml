```

BenchmarkDotNet v0.15.8, Linux CachyOS
AMD Ryzen 9 5900X 1.73GHz, 1 CPU, 24 logical and 12 physical cores
.NET SDK 11.0.101
  [Host]   : .NET 10.0.8 (10.0.8, 10.0.826.23019), X64 RyuJIT x86-64-v3
  ShortRun : .NET 10.0.8 (10.0.8, 10.0.826.23019), X64 RyuJIT x86-64-v3

Job=ShortRun  IterationCount=3  LaunchCount=1
WarmupCount=3

```
| Method       | Items | Mean        | Error        | StdDev      | Ratio | RatioSD | Gen0   | Gen1   | Allocated | Alloc Ratio |
|------------- |------ |------------:|-------------:|------------:|------:|--------:|-------:|-------:|----------:|------------:|
| **NativeRead**   | **1**     |  **1,981.7 ns** |    **321.29 ns** |    **17.61 ns** |  **1.00** |    **0.01** | **0.3357** |      **-** |    **5632 B** |        **1.00** |
| DocumentRead | 1     |    775.7 ns |     32.59 ns |     1.79 ns |  0.39 |    0.00 | 0.0324 |      - |     552 B |        0.10 |
|              |       |             |              |             |       |         |        |        |           |             |
| **NativeRead**   | **128**   | **64,884.0 ns** | **22,805.48 ns** | **1,250.05 ns** |  **1.00** |    **0.02** | **4.8828** | **0.4883** |   **89784 B** |        **1.00** |
| DocumentRead | 128   | 46,263.2 ns |  2,665.87 ns |   146.13 ns |  0.71 |    0.01 | 0.9155 |      - |   15792 B |        0.18 |
