# System.Text.Xml.Analyzers

Roslyn `DiagnosticAnalyzer` and `CodeFixProvider` suite (`PackageId`: `System.Text.Xml.Analyzers`, `netstandard2.0`, `DevelopmentDependency=true`, zero runtime dependencies) providing **143** `STX*` diagnostics (`STX1001`–`STX8203`, `STX9001`–`STX9009`) and **86** automated code fixes (`81` `STX*` rules + `5` for `STXG001`–`STXG011` source-generator diagnostics) across all **51** packable packages (`System.Text.Xml`, `System.Text.Xml.SourceGeneration`, the 48 companion runtime packages, and this standalone package).

## Packaging

- **`System.Text.Xml`** automatically bundles `System.Text.Xml.Analyzers.dll` and `System.Text.Xml.CodeFixes.dll` under `analyzers/dotnet/cs/`. Installing `System.Text.Xml` or any companion runtime package enables the analyzers with no additional package reference.
- **`System.Text.Xml.Analyzers`** (this standalone `DevelopmentDependency` package built from `src/System.Text.Xml.CodeFixes`) can also be installed directly into legacy `System.Xml`, `System.Security.Cryptography.Xml`, or CoreWCF projects to audit migration candidates before adding runtime dependencies.

## Diagnostic Categories

Configure severities in `.editorconfig` by rule ID or category:

```ini
# Elevate all System.Xml -> System.Text.Xml migration diagnostics to warnings:
dotnet_analyzer_diagnostic.category-System.Text.Xml.Migration.severity = warning
```

- `System.Text.Xml.Usage` (`STX1xxx`, `STX4xxx`–`STX8xxx`) — correctness, options invariants, lifetimes, and validation result checks
- `System.Text.Xml.Security` (`STX1xxx`, `STX4xxx`–`STX9xxx`) — DTD/XXE, decompression bounds, XML signature wrapping, WS-Security ordering, SVG/catalog/vertical opt-ins, and cryptographic lifecycle governance
- `System.Text.Xml.Performance` (`STX2xxx`, `STX4xxx`–`STX8xxx`) — UTF-8/pipe fast paths, option/schema/transcoder caching, and loop hoisting
- `System.Text.Xml.AOT` — `XmlSerializerContext` and trim/NativeAOT-safe overloads
- `System.Text.Xml.Migration` (`STX3xxx`, `STX8005`, `STX8105`, companion migration rules) — guided & automated migration from `System.Xml.*`, `System.IO.Packaging`, and legacy SAML/XAdES code

## Full Rule Reference

See the complete [143-rule index, `.editorconfig` presets, and per-rule documentation](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/analyzers/README.md).
