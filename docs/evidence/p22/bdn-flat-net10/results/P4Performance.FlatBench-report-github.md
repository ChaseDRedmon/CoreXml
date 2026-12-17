```

BenchmarkDotNet v0.15.8, Linux CachyOS
AMD Ryzen 9 5900X 1.73GHz, 1 CPU, 24 logical and 12 physical cores
.NET SDK 11.0.101
  [Host]     : .NET 10.0.8 (10.0.8, 10.0.826.23019), X64 RyuJIT x86-64-v3
  DefaultJob : .NET 10.0.8 (10.0.8, 10.0.826.23019), X64 RyuJIT x86-64-v3


```
| Method                 | Mean        | Error     | StdDev    | Median      | Ratio | RatioSD | Gen0   | Gen1   | Allocated | Alloc Ratio |
|----------------------- |------------:|----------:|----------:|------------:|------:|--------:|-------:|-------:|----------:|------------:|
| NativeRead             | 1,561.31 ns |  8.509 ns |  7.543 ns | 1,562.65 ns |  1.00 |    0.01 | 0.2594 | 0.0019 |    4368 B |        1.00 |
| ReflectionRead         |   299.60 ns |  1.486 ns |  1.390 ns |   299.25 ns |  0.19 |    0.00 | 0.0043 |      - |      72 B |        0.02 |
| GeneratedDefaultRead   |   243.53 ns |  3.977 ns |  3.525 ns |   242.67 ns |  0.16 |    0.00 | 0.0043 |      - |      72 B |        0.02 |
| GeneratedMetadataRead  | 1,971.13 ns | 35.866 ns | 57.918 ns | 1,941.18 ns |  1.26 |    0.04 | 0.1678 |      - |    2856 B |        0.65 |
|                        |             |           |           |             |       |         |        |        |           |             |
| NativeWrite            |   610.77 ns | 10.613 ns | 16.523 ns |   606.21 ns |  1.00 |    0.04 | 0.4950 | 0.0134 |    8296 B |        1.00 |
| ReflectionWrite        |   155.80 ns |  1.526 ns |  1.427 ns |   155.74 ns |  0.26 |    0.01 | 0.0057 |      - |      96 B |        0.01 |
| GeneratedDefaultWrite  |    66.75 ns |  1.289 ns |  1.266 ns |    66.84 ns |  0.11 |    0.00 | 0.0057 |      - |      96 B |        0.01 |
| GeneratedMetadataWrite |   161.13 ns |  1.513 ns |  1.264 ns |   160.84 ns |  0.26 |    0.01 | 0.0086 |      - |     144 B |        0.02 |
