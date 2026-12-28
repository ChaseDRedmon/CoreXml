# CoreXml.Geospatial.Kml

> **Package Tier:** **Preview Domain Vertical Companion** (pre-1.0) — bounded industry-format companion tested against synthetic in-repo fixtures; external conformance suites are unbundled. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

Hardened, NativeAOT-compatible (`IsAotCompatible=true`) KML 2.2/2.3 (with `gx:` extensions) and KMZ reader/writer over `CoreXml`, `CoreXml.Packaging.Zip`, and `CoreXml.Linking` targeting `net10.0` and `net11.0`.

## Requirements & Dependencies

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `CoreXml`, `CoreXml.Packaging.Zip`, `CoreXml.Linking` (zero `System.Xml` or third-party runtime dependencies)

## Usage

```csharp
using CoreXml.Geospatial.Kml;

using KmzPackageReader kmz = KmzPackageReader.Open(stream);
KmlDocument doc = kmz.ReadMainKml();
```

## Features

- `KmzPackageReader` / `KmzPackageWriter` selecting `doc.kml` over hardened `XmlZipPackageReader` / `XmlZipPackageWriter` (ZIP-slip, duplicate entry, case collision, symlink, nested archive, and compression-ratio bomb protection).
- Streaming `KmlReader` / `KmlWriter` supporting KML 2.2/2.3 features (`Document`, `Folder`, `Placemark`, `Point`, `LineString`, `LinearRing`, `Polygon`, `MultiGeometry`, `NetworkLink`, `ExtendedData`) and `gx:` extensions (`gx:Track`, `gx:coord`, `gx:altitudeMode`).
- Deny-by-default `KmlLinkPolicy` blocking `<NetworkLink>` SSRF unless the caller explicitly configures an allowlisted `IXmlLinkResolver`.

## Documentation

- [OGC KML 2.2 / 2.3](https://www.ogc.org/standards/kml/)
- [Repository](https://github.com/ChaseDRedmon/CoreXml)
