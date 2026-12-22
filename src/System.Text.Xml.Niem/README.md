# System.Text.Xml.Niem

Offline, NativeAOT-compatible (`IsAotCompatible=true`) NIEM 5.2 and 6.0 (NDR 6.0) IEPD reader (`NiemIepdReader`) and Conformance Target Attribute Specification (`CTAS`) validator (`NiemConformanceTargetValidator`) built on `System.Text.Xml.Packaging.Zip`, `System.Text.Xml.Catalogs`, and `System.Text.Xml.Schema`.

## Requirements & Boundaries

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `System.Text.Xml`, `System.Text.Xml.Packaging.Zip`, `System.Text.Xml.Catalogs`, and `System.Text.Xml.Schema` (zero network I/O, zero third-party runtime dependencies).
- **Containment Guards:** Refuses dangling symlinks, reparse points, `..` traversal, absolute/UNC paths, control characters, sibling prefix confusion, duplicate entries, and ZIP decompression bombs.

## Usage

```csharp
using System.Text.Xml.Niem;

NiemIepdPackage iepd = NiemIepdReader.ReadFromZip(zipStream);
NiemValidationResult conformance = iepd.ValidateAllSchemas();
```

## Documentation

- [Feature Map & Guide](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/FEATURES.md)
- [Getting Started](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/GETTING-STARTED.md)
- [Repository](https://github.com/ChaseDRedmon/System.Text.Xml)
