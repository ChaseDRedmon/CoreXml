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
| Method       | Items | Mean        | Error        | StdDev    | Ratio | Gen0   | Gen1   | Allocated | Alloc Ratio |
|------------- |------ |------------:|-------------:|----------:|------:|-------:|-------:|----------:|------------:|
| **NativeRead**   | **1**     |  **1,884.0 ns** |    **224.41 ns** |  **12.30 ns** |  **1.00** | **0.3414** | **0.0057** |    **5720 B** |        **1.00** |
| DocumentRead | 1     |    799.7 ns |     54.61 ns |   2.99 ns |  0.42 | 0.0324 |      - |     552 B |        0.10 |
|              |       |             |              |           |       |        |        |           |             |
| **NativeRead**   | **128**   | **66,587.7 ns** | **15,971.16 ns** | **875.43 ns** |  **1.00** | **5.3711** | **0.9766** |   **89872 B** |        **1.00** |
| DocumentRead | 128   | 46,147.1 ns |  6,937.14 ns | 380.25 ns |  0.69 | 0.9155 |      - |   15792 B |        0.18 |
