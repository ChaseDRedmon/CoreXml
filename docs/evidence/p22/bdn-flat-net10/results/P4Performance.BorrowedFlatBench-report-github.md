```

BenchmarkDotNet v0.15.8, Linux CachyOS
AMD Ryzen 9 5900X 1.73GHz, 1 CPU, 24 logical and 12 physical cores
.NET SDK 11.0.101
  [Host]     : .NET 10.0.8 (10.0.8, 10.0.826.23019), X64 RyuJIT x86-64-v3
  DefaultJob : .NET 10.0.8 (10.0.8, 10.0.826.23019), X64 RyuJIT x86-64-v3


```
| Method                 | Mean        | Error     | StdDev    | Ratio | RatioSD | Gen0   | Gen1   | Allocated | Alloc Ratio |
|----------------------- |------------:|----------:|----------:|------:|--------:|-------:|-------:|----------:|------------:|
| NativeRead             | 1,526.78 ns | 20.346 ns | 18.036 ns |  1.00 |    0.02 | 0.2556 | 0.0019 |    4280 B |        1.00 |
| ReflectionRead         |   311.25 ns |  3.946 ns |  3.691 ns |  0.20 |    0.00 | 0.0043 |      - |      72 B |        0.02 |
| GeneratedDefaultRead   |   255.58 ns |  1.556 ns |  1.455 ns |  0.17 |    0.00 | 0.0043 |      - |      72 B |        0.02 |
| GeneratedMetadataRead  | 1,883.74 ns |  7.921 ns |  6.184 ns |  1.23 |    0.01 | 0.1698 |      - |    2856 B |        0.67 |
|                        |             |           |           |       |         |        |        |           |             |
| NativeWrite            |   663.48 ns | 15.466 ns | 45.601 ns |  1.00 |    0.10 | 0.4692 | 0.0124 |    7856 B |        1.00 |
| ReflectionWrite        |   132.43 ns |  1.171 ns |  1.096 ns |  0.20 |    0.01 |      - |      - |         - |        0.00 |
| GeneratedDefaultWrite  |    66.64 ns |  0.828 ns |  0.774 ns |  0.10 |    0.01 |      - |      - |         - |        0.00 |
| GeneratedMetadataWrite |   845.87 ns | 16.932 ns | 15.838 ns |  1.28 |    0.09 | 0.0534 |      - |     896 B |        0.11 |
