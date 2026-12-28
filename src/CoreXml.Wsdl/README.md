# CoreXml.Wsdl

> **Package Tier:** **Preview Platform / Protocol Companion** (pre-1.0) — opt-in companion built on Core Tier primitives; APIs may evolve more rapidly before 1.0. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

NativeAOT-compatible (`IsAotCompatible=true`) offline-only WSDL 1.1 and WSDL 2.0 parser and Document/Literal C# DTO + `XmlSerializerContext` client stub generator built on `CoreXml`, `CoreXml.Catalogs`, and `CoreXml.Schema`, targeting `net10.0` and `net11.0`.

## Requirements & Dependencies

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `CoreXml`, `CoreXml.Catalogs`, and `CoreXml.Schema` (zero `System.Xml`, `System.ServiceModel`, or third-party runtime dependencies)

## Usage

```csharp
using CoreXml.Catalogs;
using CoreXml.Wsdl;

XmlCatalog catalog = XmlCatalog.Parse(catalogXml);
var resolver = new CatalogRestrictedResolver(catalog, virtualResources);
Wsdl11Document doc = Wsdl11Document.Parse(wsdlUtf8, new WsdlParseOptions { Resolver = resolver });
WsdlGeneratedSource generated = WsdlCodeGenerator.Generate(doc, new WsdlCodeGenerationOptions { Namespace = "Contoso.Billing" });
```

## Features

- Offline-only WSDL 1.1 (`http://schemas.xmlsoap.org/wsdl/`) and WSDL 2.0 (`http://www.w3.org/ns/wsdl`) parsers resolving imports/includes/schemas strictly via `CatalogRestrictedResolver` (`XmlCatalog`) with zero ambient network or filesystem fetches.
- Rejects DTD/XXE declarations and RPC/Encoded bindings fail-closed by default.
- Compiles inline and catalog-resolved W3C XSD 1.0 schemas via `XmlSchemaSet` + `CatalogSchemaResolver`.
- Emits warning-free, AOT-friendly `XmlSerializerContext`-ready Document/Literal DTOs, enums, and `HttpClient` SOAP 1.1/1.2 client stubs using `Utf8XmlWriter` and `Utf8XmlReader`.
- Strictly sanitizes and collision-resolves generated C# identifiers and escapes all string literals so untrusted WSDL names cannot inject C# code.

## Documentation

- [WSDL 1.1 Note](https://www.w3.org/TR/2001/NOTE-wsdl-20010315)
- [WSDL 2.0 Core](https://www.w3.org/TR/wsdl20/)
- [Repository](https://github.com/ChaseDRedmon/CoreXml)
