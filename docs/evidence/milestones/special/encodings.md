# Allocations by HTTP character encoding

These probes isolate XML and transcoding costs in memory. They do not measure network throughput or how frequently an encoding appears in production. Both compare a specific starting revision with the combined product at `fc8ac49`. The later SOAP and Task studies use their own inputs.

The [read table](results/read.csv) starts at `2700259`. The [write table](results/write.csv) starts at `b070f45`. Each arrow reads **before → after**. Time is in microseconds per operation. The write GC counts are total Gen 2 collections across the measured operations. See the [transport study](../../p15/encoding/README.md) and [segmented text study](../../p15/segments/README.md).

## Chunked responses and scalar enumeration

Each response uses 1 MiB plus a two-byte BOM for generic UTF-16 only. UTF-16 carries fewer characters in that space. Compare a row with its own baseline. Decoder bytes cover just the decoder probe. The generated read includes a returned object and the enumeration column measures time to the first scalar on a separate input.

### .NET 11.0.1 reads

| Encoding | Decoder B/op after | Generated read B/op | Read µs | First scalar µs |
| --- | ---: | ---: | ---: | ---: |
| UTF-8 | 40 | 6,778,024 → 2,155,592 | 3,111.3 → 2,662.0 | 60.4 → 19.7 |
| UTF-16 | 216 | 1,110,880 → 1,110,848 | 1,013.7 → 2,737.5 | 228.5 → 21.8 |
| UTF-16LE | 216 | 1,110,880 → 1,110,848 | 1,005.7 → 2,771.9 | 234.7 → 22.0 |
| UTF-16BE | 216 | 1,110,880 → 1,110,848 | 1,919.2 → 3,632.9 | 1,131.9 → 22.6 |
| Latin-1 | 208 | 2,159,624 → 2,159,416 | 1,481.5 → 2,746.7 | 301.9 → 28.2 |
| Windows-1252 | 216 | 2,159,592 → 2,159,424 | 2,755.1 → 3,280.2 | 1,679.7 → 24.6 |
| US-ASCII | 152 | 2,167,816 → 2,167,552 | 1,224.1 → 2,674.3 | 308.3 → 19.4 |

### .NET 10.0.8 reads

| Encoding | Decoder B/op after | Generated read B/op | Read µs | First scalar µs |
| --- | ---: | ---: | ---: | ---: |
| UTF-8 | 40 | 6,778,024 → 2,155,592 | 2,971.6 → 2,308.2 | 60.8 → 29.2 |
| UTF-16 | 216 | 1,110,880 → 1,110,848 | 1,077.8 → 2,804.8 | 328.8 → 28.9 |
| UTF-16LE | 216 | 1,110,880 → 1,110,848 | 1,070.1 → 2,796.7 | 321.9 → 26.9 |
| UTF-16BE | 216 | 1,110,880 → 1,110,848 | 1,985.6 → 3,690.5 | 1,195.1 → 27.8 |
| Latin-1 | 208 | 2,159,624 → 2,159,416 | 1,448.7 → 2,812.4 | 311.7 → 29.4 |
| Windows-1252 | 216 | 2,159,592 → 2,159,643 | 2,736.3 → 3,583.4 | 1,719.3 → 34.5 |
| US-ASCII | 152 | 2,167,816 → 2,167,552 | 1,324.2 → 2,359.0 | 354.5 → 28.3 |

## Sending a 500-entry directory

These async writes use the same generated directory contract across charsets. Wire sizes vary with encoding and BOM use. Generic UTF-16 emits a BOM. The explicit byte orders omit it. A lower allocation count can come with a longer elapsed time for incremental transcoding.

### .NET 11.0.1 writes

| Encoding | Wire B | Managed B/op | Write µs | Gen 2 per 20 operations |
| --- | ---: | ---: | ---: | ---: |
| UTF-8 | 861,846 | 424 → 400 | 1,853.7 → 1,867.0 | 0 → 0 |
| UTF-16 | 1,723,694 | 1,724,362 → 1,016 | 2,598.4 → 3,834.1 | 4 → 0 |
| UTF-16LE | 1,723,692 | 1,724,964 → 984 | 2,380.0 → 3,982.8 | 4 → 0 |
| UTF-16BE | 1,723,692 | 1,724,170 → 984 | 4,092.9 → 4,797.8 | 4 → 0 |
| Latin-1 | 861,846 | 1,724,344 → 1,000 | 2,550.6 → 3,609.9 | 4 → 0 |
| Windows-1252 | 861,846 | 1,724,320 → 824 | 4,197.6 → 3,800.9 | 5 → 0 |
| US-ASCII | 861,846 | 1,724,456 → 1,000 | 2,542.5 → 3,694.4 | 5 → 0 |

### .NET 10.0.8 writes

| Encoding | Wire B | Managed B/op | Write µs | Gen 2 per 20 operations |
| --- | ---: | ---: | ---: | ---: |
| UTF-8 | 861,846 | 424 → 400 | 1,944.3 → 1,944.3 | 0 → 0 |
| UTF-16 | 1,723,694 | 1,724,448 → 1,016 | 2,659.2 → 5,426.3 | 4 → 0 |
| UTF-16LE | 1,723,692 | 1,724,598 → 984 | 2,343.9 → 5,424.8 | 4 → 0 |
| UTF-16BE | 1,723,692 | 1,726,206 → 984 | 4,136.8 → 6,497.2 | 4 → 0 |
| Latin-1 | 861,846 | 1,725,654 → 1,000 | 2,318.7 → 5,325.3 | 4 → 0 |
| Windows-1252 | 861,846 | 1,726,354 → 824 | 4,254.1 → 5,379.5 | 5 → 0 |
| US-ASCII | 861,846 | 1,725,654 → 1,000 | 2,268.9 → 5,304.1 | 4 → 0 |
