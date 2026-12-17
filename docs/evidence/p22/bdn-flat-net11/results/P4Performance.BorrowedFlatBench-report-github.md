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
| NativeRead             | 1,498.28 ns |  6.349 ns |  5.629 ns |  1.00 |    0.00 | 0.2556 | 0.0019 |    4288 B |        1.00 |
| ReflectionRead         |   303.14 ns |  3.062 ns |  2.864 ns |  0.20 |    0.00 | 0.0043 |      - |      72 B |        0.02 |
| GeneratedDefaultRead   |   260.20 ns |  0.649 ns |  0.542 ns |  0.17 |    0.00 | 0.0043 |      - |      72 B |        0.02 |
| GeneratedMetadataRead  | 1,899.71 ns | 15.930 ns | 12.437 ns |  1.27 |    0.01 | 0.1678 |      - |    2856 B |        0.67 |
|                        |             |           |           |       |         |        |        |           |             |
| NativeWrite            |   583.08 ns | 10.160 ns |  9.007 ns |  1.00 |    0.00 | 0.4692 | 0.0124 |    7856 B |        1.00 |
| ReflectionWrite        |   145.07 ns |  0.877 ns |  0.820 ns |  0.25 |    0.00 |      - |      - |         - |        0.00 |
| GeneratedDefaultWrite  |    63.46 ns |  0.488 ns |  0.457 ns |  0.11 |    0.00 |      - |      - |         - |        0.00 |
| GeneratedMetadataWrite |   898.16 ns | 14.852 ns | 11.595 ns |  1.54 |    0.03 | 0.0534 |      - |     896 B |        0.11 |
