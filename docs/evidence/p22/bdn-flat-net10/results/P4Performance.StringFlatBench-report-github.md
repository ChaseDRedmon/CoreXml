```

BenchmarkDotNet v0.15.8, Linux CachyOS
AMD Ryzen 9 5900X 1.73GHz, 1 CPU, 24 logical and 12 physical cores
.NET SDK 11.0.101
  [Host]     : .NET 10.0.8 (10.0.8, 10.0.826.23019), X64 RyuJIT x86-64-v3
  DefaultJob : .NET 10.0.8 (10.0.8, 10.0.826.23019), X64 RyuJIT x86-64-v3


```
| Method                 | Mean        | Error     | StdDev    | Ratio | RatioSD | Gen0   | Gen1   | Allocated | Alloc Ratio |
|----------------------- |------------:|----------:|----------:|------:|--------:|-------:|-------:|----------:|------------:|
| NativeRead             | 1,600.06 ns | 23.666 ns | 38.884 ns |  1.00 |    0.03 | 0.7286 | 0.0324 |   12184 B |       1.000 |
| ReflectionRead         |   352.45 ns |  2.359 ns |  2.206 ns |  0.22 |    0.01 | 0.0043 |      - |      72 B |       0.006 |
| GeneratedDefaultRead   |   300.10 ns |  0.925 ns |  0.865 ns |  0.19 |    0.00 | 0.0043 |      - |      72 B |       0.006 |
| GeneratedMetadataRead  | 3,762.81 ns | 74.452 ns | 69.643 ns |  2.35 |    0.07 | 0.2213 |      - |    3712 B |       0.305 |
|                        |             |           |           |       |         |        |        |           |             |
| NativeWrite            |   776.96 ns | 12.579 ns | 11.151 ns |  1.00 |    0.02 | 0.8764 | 0.0458 |   14680 B |        1.00 |
| ReflectionWrite        |   216.65 ns |  2.445 ns |  2.167 ns |  0.28 |    0.00 | 0.0095 |      - |     160 B |        0.01 |
| GeneratedDefaultWrite  |    96.83 ns |  1.949 ns |  2.167 ns |  0.12 |    0.00 | 0.0095 |      - |     160 B |        0.01 |
| GeneratedMetadataWrite |   258.16 ns |  2.460 ns |  2.301 ns |  0.33 |    0.01 | 0.0124 |      - |     208 B |        0.01 |
