```

BenchmarkDotNet v0.16.0-preview.2, Linux CachyOS
AMD Ryzen 9 5900X 1.73GHz, 1 CPU, 24 logical and 12 physical cores
Memory: 62.71 GB Total, 28.82 GB Available
.NET SDK 11.0.101
  [Host]    : .NET 11.0.1 (11.0.1, 11.0.126.57004), X64 RyuJIT x86-64-v3
  InProcess : .NET 11.0.1 (11.0.1, 11.0.126.57004), X64 RyuJIT x86-64-v3

Job=InProcess  Runtime=.NET 11.0  Toolchain=InProcessEmitToolchain

```
| Method                 | Mean        | Error     | StdDev    | Ratio | RatioSD | Gen0   | Gen1   | Allocated | Alloc Ratio |
|----------------------- |------------:|----------:|----------:|------:|--------:|-------:|-------:|----------:|------------:|
| NativeRead             | 1,436.32 ns |  8.815 ns |  6.882 ns |  1.00 |    0.00 | 0.2613 | 0.0019 |    4376 B |        1.00 |
| ReflectionRead         |   331.50 ns |  1.650 ns |  1.463 ns |  0.23 |    0.00 | 0.0043 |      - |      72 B |        0.02 |
| GeneratedDefaultRead   |   250.68 ns |  1.523 ns |  1.272 ns |  0.17 |    0.00 | 0.0043 |      - |      72 B |        0.02 |
| GeneratedMetadataRead  | 1,939.43 ns | 33.124 ns | 29.363 ns |  1.35 |    0.02 | 0.1698 |      - |    2856 B |        0.65 |
|                        |             |           |           |       |         |        |        |           |             |
| NativeWrite            |   589.34 ns |  5.732 ns |  4.786 ns |  1.00 |    0.00 | 0.4950 | 0.0134 |    8296 B |        1.00 |
| ReflectionWrite        |   156.87 ns |  1.049 ns |  0.981 ns |  0.27 |    0.00 | 0.0057 |      - |      96 B |        0.01 |
| GeneratedDefaultWrite  |    61.13 ns |  0.556 ns |  0.465 ns |  0.10 |    0.00 | 0.0057 |      - |      96 B |        0.01 |
| GeneratedMetadataWrite |   183.09 ns |  2.884 ns |  2.697 ns |  0.31 |    0.01 | 0.0086 |      - |     144 B |        0.02 |
