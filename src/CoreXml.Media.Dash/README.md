# CoreXml.Media.Dash

> **Package Tier:** **Preview Domain Vertical Companion** (pre-1.0) — bounded industry-format companion tested against synthetic in-repo fixtures; external conformance suites are unbundled. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

AOT-compatible (`IsAotCompatible=true`) UTF-8 MPEG-DASH MPD reader/writer, exact rational `Int128` ISO 8601 duration (`DashDuration`) with sub-100ns precision, bounded `SegmentTimelineExpander`, `DashMpdPatcher`, and deny-by-default `DashXLinkPolicy` built on `CoreXml` and `CoreXml.Linking` targeting `net10.0` and `net11.0`.

## Requirements & Dependencies

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `CoreXml` and `CoreXml.Linking` only (zero `System.Xml` APIs and zero external runtime NuGet packages)

## Features

- `DashDuration`: exact `Int128` rational ISO 8601 duration avoiding `TimeSpan` 100ns rounding and overflow.
- `DashMpdReader` and `DashMpdWriter`: streaming `Utf8XmlReader` / `Utf8XmlWriter` serialization enforcing `DashLimits`.
- `SegmentTimelineExpander`: caps huge `r` repeat counts, enforces strict rejection of `r < -1`, bounds `r == -1` to explicit period duration and configured segment caps.
- `DashMpdPatcher`: applies bounded DASH MPD Patch (`add`/`replace`/`remove`) operations for low-latency live manifest updates.
- `DashXLinkPolicy`: deny-by-default `IXmlLinkResolver` blocking `xlink:href` SSRF and cyclic remote `Period` resolution.

## Standards Note

No copyrighted ISO/IEC 23009-1 specifications or XSDs are vendored in this repository. Hand-authored synthetic fixtures only.

## Documentation

- [Repository](https://github.com/ChaseDRedmon/CoreXml)
