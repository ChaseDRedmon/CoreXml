```

BenchmarkDotNet v0.16.0-preview.2, Linux CachyOS
AMD Ryzen 9 5900X 1.73GHz, 1 CPU, 24 logical and 12 physical cores
Memory: 62.71 GB Total, 28.82 GB Available
.NET SDK 11.0.101
  [Host]    : .NET 11.0.1 (11.0.1, 11.0.126.57004), X64 RyuJIT x86-64-v3
  InProcess : .NET 11.0.1 (11.0.1, 11.0.126.57004), X64 RyuJIT x86-64-v3

Job=InProcess  Runtime=.NET 11.0  Toolchain=InProcessEmitToolchain

```
| Method                 | Mean       | Error    | StdDev    | Ratio | RatioSD | Gen0   | Gen1   | Allocated | Alloc Ratio |
|----------------------- |-----------:|---------:|----------:|------:|--------:|-------:|-------:|----------:|------------:|
| NativeRead             | 1,920.0 ns | 87.20 ns | 257.12 ns |  1.00 |    0.00 | 0.7286 | 0.0305 |   12192 B |       1.000 |
| ReflectionRead         |   365.0 ns |  1.57 ns |   1.31 ns |  0.19 |    0.03 | 0.0043 |      - |      72 B |       0.006 |
| GeneratedDefaultRead   |   309.7 ns |  2.79 ns |   2.61 ns |  0.16 |    0.02 | 0.0043 |      - |      72 B |       0.006 |
| GeneratedMetadataRead  | 3,597.9 ns | 59.60 ns |  55.75 ns |  1.91 |    0.25 | 0.2213 |      - |    3712 B |       0.304 |
|                        |            |          |           |       |         |        |        |           |             |
| NativeWrite            |   854.2 ns | 17.08 ns |  18.98 ns |  1.00 |    0.00 | 0.8764 | 0.0429 |   14680 B |        1.00 |
| ReflectionWrite        |   208.2 ns |  0.76 ns |   0.63 ns |  0.24 |    0.01 | 0.0095 |      - |     160 B |        0.01 |
| GeneratedDefaultWrite  |   104.4 ns |  0.98 ns |   0.92 ns |  0.12 |    0.00 | 0.0095 |      - |     160 B |        0.01 |
| GeneratedMetadataWrite |   266.4 ns |  4.02 ns |   3.76 ns |  0.31 |    0.01 | 0.0124 |      - |     208 B |        0.01 |
