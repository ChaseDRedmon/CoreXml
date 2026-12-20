# System.Text.Xml.Geospatial.Gpx

Streaming, NativeAOT-compatible (`IsAotCompatible=true`) GPX 1.1 reader and writer over `System.Text.Xml` targeting `net10.0` and `net11.0`.

## Requirements & Dependencies

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `System.Text.Xml` (zero `System.Xml` or third-party runtime dependencies)

## Usage

```csharp
using System.Text.Xml.Geospatial.Gpx;

GpxDocument doc = GpxReader.Read(utf8Bytes);
byte[] roundTripped = GpxWriter.WriteToUtf8Bytes(doc);
```

## Features

- Streaming `GpxReader` and `GpxWriter` for GPX 1.1 (`http://www.topografix.com/GPX/1/1`) backed by `Utf8XmlReader` and `Utf8XmlWriter`.
- Strict validation of latitude (`[-90, 90]`), longitude (`[-180, 180]`), and finite elevation bounds (rejecting `NaN`, `Infinity`, and out-of-range values).
- Fail-closed DTD and XXE rejection.
- Preserves `<extensions>` subtrees with ancestor namespace bindings across read/write round-trips.

## Documentation

- [GPX 1.1 Schema](https://www.topografix.com/GPX/1/1/)
- [Repository](https://github.com/ChaseDRedmon/System.Text.Xml)
