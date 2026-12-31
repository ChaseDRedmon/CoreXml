# CoreXml.Analyzers

> **Package Tier:** **Core Tier** (pre-1.0) — primary general-purpose package prioritized for API stability, performance, and cross-stack parity. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

Roslyn `DiagnosticAnalyzer` and `CodeFixProvider` suite (`PackageId`: `CoreXml.Analyzers`, `netstandard2.0`, `DevelopmentDependency=true`, zero runtime dependencies, strong-name signed `PublicKeyToken=cb1b1974a756f606`) providing **147** `CXML*` diagnostics (`CXML1001`–`CXML8203`, `CXML9001`–`CXML9009`, including security quota and buffer-zeroing rules `CXML1013`–`CXML1015` and `CXML6010`) and **87** automated code fixes (`82` `CXML*` rules + `5` for `CXMLG001`–`CXMLG011` source-generator diagnostics) across all **51** packable packages (`CoreXml`, `CoreXml.SourceGeneration`, the 48 companion runtime packages, and this standalone package).

## Packaging

- **`CoreXml`** automatically bundles `CoreXml.Analyzers.dll` and `CoreXml.CodeFixes.dll` under `analyzers/dotnet/cs/`. Installing `CoreXml` or any companion runtime package enables the analyzers with no additional package reference.
- **`CoreXml.Analyzers`** (this standalone `DevelopmentDependency` package built from `src/CoreXml.CodeFixes`) can also be installed directly into legacy `System.Xml`, `System.Security.Cryptography.Xml`, or CoreWCF projects to audit migration candidates before adding runtime dependencies.

## Diagnostic Categories

Configure severities in `.editorconfig` by rule ID or category:

```ini
# Elevate all System.Xml -> CoreXml migration diagnostics to warnings:
dotnet_analyzer_diagnostic.category-CoreXml.Migration.severity = warning
```

- `CoreXml.Usage` (`CXML1xxx`, `CXML4xxx`–`CXML8xxx`) — correctness, options invariants, lifetimes, and validation result checks
- `CoreXml.Security` (`CXML1xxx`, `CXML4xxx`–`CXML9xxx`) — DTD/XXE, decompression bounds, XML signature wrapping, WS-Security ordering, SVG/catalog/vertical opt-ins, and cryptographic lifecycle governance
- `CoreXml.Performance` (`CXML2xxx`, `CXML4xxx`–`CXML8xxx`) — UTF-8/pipe fast paths, option/schema/transcoder caching, and loop hoisting
- `CoreXml.AOT` — `XmlSerializerContext` and trim/NativeAOT-safe overloads
- `CoreXml.Migration` (`CXML3xxx`, `CXML8005`, `CXML8105`, companion migration rules) — guided & automated migration from `System.Xml.*`, `System.IO.Packaging`, and legacy SAML/XAdES code

## Full Rule Reference

See the complete [147-rule index, `.editorconfig` presets, and per-rule documentation](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/analyzers/README.md).
