# System.Text.Xml.Geospatial.Gml

Zero-string streaming, NativeAOT-compatible (`IsAotCompatible=true`) GML 3.1/3.2/3.3 coordinate parser, bounded `gml:id` / `xlink:href` reference resolver, SRS metadata helpers, and synthetic CityGML/OWS bindings over `System.Text.Xml`, `System.Text.Xml.Catalogs`, and `System.Text.Xml.Linking` targeting `net10.0` and `net11.0`.

## Requirements & Dependencies

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `System.Text.Xml`, `System.Text.Xml.Catalogs`, `System.Text.Xml.Linking` (zero `System.Xml` or third-party runtime dependencies)

## Usage

```csharp
using System.Text.Xml.Geospatial.Gml;

using var reader = new GmlCoordinateStreamReader(utf8XmlStream);
Span<double> buffer = stackalloc double[1024];
while (reader.MoveNextPosList())
{
    int n;
    while ((n = reader.ReadDoubles(buffer)) > 0)
    {
        // Consume buffer[..n] with zero per-coordinate string allocations
    }
}
```

## Features

- `GmlCoordinateStreamReader` and `GmlPosListChunkDecoder`: zero-string chunked UTF-8 `double` tuple parser using `Utf8Parser.TryParse` with split-token carry-over across chunk boundaries, constant O(1) pooled heap scratch, `srsDimension` divisibility checks, `MaxCoordinateCount` limits, and optional `NaN`/`Infinity` rejection.
- `GmlIdIndex` and `GmlReferenceResolver`: bounded `#gml:id` and `xlink:href` traversal with true cycle detection, memoized diamond-DAG guards, and offline OASIS catalog resolution only (zero ambient network or `schemaLocation` fetches).
- `GmlSrsMetadata` (`srsName`, `srsDimension`, `axisLabels`, `uomLabels`, `count`).
- Synthetic CityGML 2.0/3.0 (`CityGmlModelReader`) and OWS 1.1/2.0 (`OwsBindings`) helpers.

## Documentation

- [OGC GML Standard](https://www.ogc.org/standards/gml/)
- [Repository](https://github.com/ChaseDRedmon/System.Text.Xml)
