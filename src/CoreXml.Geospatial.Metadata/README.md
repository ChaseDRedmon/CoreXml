# CoreXml.Geospatial.Metadata

> **Package Tier:** **Preview Domain Vertical Companion** (pre-1.0) — bounded industry-format companion tested against synthetic in-repo fixtures; external conformance suites are unbundled. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

NativeAOT-compatible (`IsAotCompatible=true`) ISO 19115-3 and ISO 19139 (`gmd`) metadata reader and validator over `CoreXml`, `CoreXml.Catalogs`, `CoreXml.Schema`, `CoreXml.Schematron`, and `CoreXml.XPath2` targeting `net10.0` and `net11.0`.

## Requirements & Dependencies

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `CoreXml`, `CoreXml.Catalogs`, `CoreXml.Schema`, `CoreXml.Schematron`, `CoreXml.XPath2` (zero `System.Xml` or third-party runtime dependencies)

## Usage

```csharp
using CoreXml.Geospatial.Metadata;

Iso19115MetadataRecord record = Iso19115MetadataReader.Read(utf8Xml);
Iso19115ValidationResult result = Iso19115MetadataValidator.Validate(utf8Xml);
```

## Features

- Supports ISO 19115-3 2023 (`https://schemas.isotc211.org/19115/-3/...`), legacy ISO 19115-3 (`http://standards.iso.org/iso/19115/-3/...`), and legacy ISO 19139 (`http://www.isotc211.org/2005/gmd`).
- Offline-only XSD 1.0 schema validation via `CatalogSchemaResolver` and `XmlCatalog` (zero ambient network fetches).
- In-process INSPIRE-aligned Schematron `xpath2` validation via `.UseXPath2()` using bounded XPath 2.0 execution.
- Note: External `ISO-TC211/XML` schema archive licensing remains external; this package does not vendor ISO PDFs or external schema distributions.

## Documentation

- [ISO/TC 211 XML Schemas](https://schemas.isotc211.org/)
- [Repository](https://github.com/ChaseDRedmon/CoreXml)
