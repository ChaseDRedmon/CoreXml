# System.Text.Xml.Geospatial.Kml

Hardened, NativeAOT-compatible (`IsAotCompatible=true`) KML 2.2/2.3 (with `gx:` extensions) and KMZ reader/writer over `System.Text.Xml`, `System.Text.Xml.Packaging.Zip`, and `System.Text.Xml.Linking` targeting `net10.0` and `net11.0`.

## Requirements & Dependencies

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `System.Text.Xml`, `System.Text.Xml.Packaging.Zip`, `System.Text.Xml.Linking` (zero `System.Xml` or third-party runtime dependencies)

## Usage

```csharp
using System.Text.Xml.Geospatial.Kml;

using KmzPackageReader kmz = KmzPackageReader.Open(stream);
KmlDocument doc = kmz.ReadMainKml();
```

## Features

- `KmzPackageReader` / `KmzPackageWriter` selecting `doc.kml` over hardened `XmlZipPackageReader` / `XmlZipPackageWriter` (ZIP-slip, duplicate entry, case collision, symlink, nested archive, and compression-ratio bomb protection).
- Streaming `KmlReader` / `KmlWriter` supporting KML 2.2/2.3 features (`Document`, `Folder`, `Placemark`, `Point`, `LineString`, `LinearRing`, `Polygon`, `MultiGeometry`, `NetworkLink`, `ExtendedData`) and `gx:` extensions (`gx:Track`, `gx:coord`, `gx:altitudeMode`).
- Deny-by-default `KmlLinkPolicy` blocking `<NetworkLink>` SSRF unless the caller explicitly configures an allowlisted `IXmlLinkResolver`.

## Documentation

- [OGC KML 2.2 / 2.3](https://www.ogc.org/standards/kml/)
- [Repository](https://github.com/ChaseDRedmon/System.Text.Xml)
