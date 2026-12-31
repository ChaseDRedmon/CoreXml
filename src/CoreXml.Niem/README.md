# CoreXml.Niem

> **Package Tier:** **Preview Domain Vertical Companion** (pre-1.0) — bounded industry-format companion tested against synthetic in-repo fixtures; external conformance suites are unbundled. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

Offline, NativeAOT-compatible (`IsAotCompatible=true`) NIEM 5.2 and 6.0 (NDR 6.0) IEPD reader (`NiemIepdReader`) and Conformance Target Attribute Specification (`CTAS`) validator (`NiemConformanceTargetValidator`) built on `CoreXml.Packaging.Zip`, `CoreXml.Catalogs`, and `CoreXml.Schema`.

## Requirements & Boundaries

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `CoreXml`, `CoreXml.Packaging.Zip`, `CoreXml.Catalogs`, and `CoreXml.Schema` (zero network I/O, zero third-party runtime dependencies).
- **Containment Guards:** Refuses dangling symlinks, reparse points, `..` traversal, absolute/UNC paths, control characters, sibling prefix confusion, duplicate entries, and ZIP decompression bombs.

## Usage

```csharp
using CoreXml.Niem;

NiemIepdPackage iepd = NiemIepdReader.ReadFromZip(zipStream);
NiemValidationResult conformance = iepd.ValidateAllSchemas();
```

## Documentation

- [Feature Map & Guide](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/FEATURES.md)
- [Getting Started](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/GETTING-STARTED.md)
- [Repository](https://github.com/ChaseDRedmon/CoreXml)
