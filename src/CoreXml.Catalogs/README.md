# CoreXml.Catalogs

> **Package Tier:** **Preview Platform / Protocol Companion** (pre-1.0) — opt-in companion built on Core Tier primitives; APIs may evolve more rapidly before 1.0. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

NativeAOT-compatible, fail-closed **OASIS XML Catalogs 1.1** (`urn:oasis:names:tc:entity:xmlns:xml:catalog`) parser, immutable compiled catalog lookup engine, restricted resource resolver, and direct adapters for `CoreXml` and `CoreXml.Schema`.

## Features

- Full OASIS XML Catalogs 1.1 entry support: `public`, `system`, `uri`, `rewriteSystem`, `rewriteURI`, `systemSuffix`, `uriSuffix`, `delegatePublic`, `delegateSystem`, `delegateURI`, `nextCatalog`, and `group` with scoped `prefer` and `xml:base` inheritance.
- Public identifier whitespace normalization (§6.2) and `urn:publicid:` unwrapping (§6.4).
- Immutable compiled representation backed by `FrozenDictionary` and sorted prefix/suffix arrays for steady-state zero-allocation warm exact/suffix/delegated lookups.
- Fail-closed `CatalogRestrictedResolver` supporting either an explicit allowlisted root directory (with per-segment symlink/reparse-point target verification) or a zero-filesystem virtual-container delegate.
- Rejects path traversal (`..`), symlink escapes, UNC paths, network URI schemes (`http://`, `https://`, `ftp://`, `data:`, etc.), DTDs inside catalog files, and cyclic `nextCatalog` / `delegate*` chains.
- Optional privacy-safe diagnostics mode that omits internal absolute filesystem paths from exception messages.
- Built-in adapters:
  - `CatalogSchemaResolver` (`IXmlSchemaResolver` for `CoreXml.Schema`)
  - `CatalogExternalResourceResolver` (`IXmlExternalResourceResolver` for opt-in bounded external DTD/entity resolution)
  - `CatalogIncludeResolver` (`IXmlIncludeResolver` for `CoreXml.XInclude`)
