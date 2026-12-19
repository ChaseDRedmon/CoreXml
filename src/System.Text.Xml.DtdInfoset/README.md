# System.Text.Xml.DtdInfoset

Opt-in, catalog-jailed, NativeAOT-compatible (`IsAotCompatible=true`) DTD Infoset adapter over `System.Text.Xml` targeting `net10.0` and `net11.0`. The core `System.Text.Xml` package keeps `AllowDtd = false` by default.

## Requirements & Dependencies

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `System.Text.Xml` only (zero `System.Xml` runtime delegations, zero third-party runtime dependencies)

## Features

- **Catalog-jailed external resource resolution (`CatalogJailedDtdResolver`):** Supports an OASIS XML Catalogs 1.1 subset (`public`, `system`, `rewriteSystem`, `delegatePublic`, `delegateSystem`, `nextCatalog`, and `group` with `prefer` / `xml:base`), cycle detection, and bounded `DtdCatalogLimits`. Fails closed against unmapped `PUBLIC`/`SYSTEM` identifiers, network URI schemes (`http:`, `https:`, `ftp:`, `data:`, `file:`), UNC paths, `..` traversal, NUL characters, oversized files, and symlinks resolving outside the canonicalized jail root. Redacts host filesystem paths from exceptions by default (`redactFilePaths = true`). Note that pure-BCL path checks verify every symlink segment before opening the stream and do not substitute for OS-level `openat2`/`O_NOFOLLOW` confinement.
- **Bounded named character entity tables (`DtdNamedEntityTable`):** Pre-compiled `MathMlAndJats` allowlist plus validated `Create(...)` tables using pure numeric character references injected only through the XML prolog while leaving comments, CDATA, PIs, and content untouched. Respects XML 1.0 §2.9 `standalone="yes"` semantics and first-declaration-wins precedence. With `CatalogJailedDtdResolver` and ASCII-compatible/UTF-8/UTF-16/UTF-32 DTDs, entity declarations are appended directly with zero extra resource slots or nesting depth; pairing a non-empty table with an opaque custom `IXmlExternalResourceResolver` (or a non-ASCII custom table with a non-UTF-8 ASCII-compatible external DTD) requires `MaxExternalResources >= 2` and `MaxExternalEntityDepth >= 2`.
- **DTD Infoset adapter (`DtdInfosetReader`, `DtdInfosetDocument`):** Delegates DTD parsing strictly to core `XmlSerializerOptions { AllowDtd = true, ... }.CreateReader(...)`, materializes clean DTD-free UTF-8 XML via pooled `Utf8XmlWriter` bounded by `MaxOutputBytes`, records defaulted and `#FIXED` attributes (`DefaultedAttributes`, bounded by `MaxRecordedDefaultAttributes`), exposes `UnparsedEntities` and `Notations` metadata without fetching external binary graphics, and parses the result into `System.Text.Xml.Dom.XmlDocument`.

## Usage

```csharp
using System.Text.Xml.DtdInfoset;

var resolver = CatalogJailedDtdResolver.FromCatalogFile(
    jailRootDirectory: "/srv/dtds",
    catalogRelativePath: "catalog.xml");

var options = new DtdInfosetOptions
{
    ExternalDtdResolver = resolver,
    NamedEntityTable = DtdNamedEntityTable.MathMlAndJats,
};

using DtdInfosetDocument infoset = DtdInfosetReader.Parse(xmlBytes, options);
```

## Documentation

- [Feature Guide](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/FEATURE-GUIDE.md)
- [Getting Started](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/GETTING-STARTED.md)
- [Repository](https://github.com/ChaseDRedmon/System.Text.Xml)
