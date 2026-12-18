# System.Text.Xml.Analyzers

Roslyn `DiagnosticAnalyzer` and `CodeFixProvider` suite (`PackageId`: `System.Text.Xml.Analyzers`, `netstandard2.0`, `DevelopmentDependency=true`, zero runtime dependencies) providing **106** `STX*` diagnostics (`STX1001`–`STX7016`) and **69** automated code fixes (covering `STX*` rules plus `STXG001`–`STXG011` source-generator diagnostics) across all **13** target packages (`System.Text.Xml` and the 12 companion packages: `System.Text.Xml.SourceGeneration`, `System.Net.Http.Xml`, `System.Text.Xml.AspNetCore`, `System.Text.Xml.Json`, `System.Text.Xml.Json.AspNetCore`, `System.Text.Xml.Compression`, `System.Text.Xml.CoreWCF`, `System.Text.Xml.CoreWCF.Security`, `System.Text.Xml.Cryptography`, `System.Text.Xml.XPath`, `System.Text.Xml.Schema`, and `System.Text.Xml.Schematron` — **14** packable packages total including this standalone package).

## Packaging

- **`System.Text.Xml`** automatically bundles `System.Text.Xml.Analyzers.dll` and `System.Text.Xml.CodeFixes.dll` under `analyzers/dotnet/cs/`. Installing `System.Text.Xml` or any companion runtime package enables the analyzers with no additional package reference.
- **`System.Text.Xml.Analyzers`** (this standalone `DevelopmentDependency` package built from `src/System.Text.Xml.CodeFixes`) can also be installed directly into legacy `System.Xml`, `System.Security.Cryptography.Xml`, or CoreWCF projects to audit migration candidates before adding runtime dependencies.

## Diagnostic Categories

Configure severities in `.editorconfig` by rule ID or category:

```ini
# Elevate all System.Xml -> System.Text.Xml migration diagnostics to warnings:
dotnet_analyzer_diagnostic.category-System.Text.Xml.Migration.severity = warning
```

- `System.Text.Xml.Usage` (`STX1xxx`, `STX4xxx`–`STX7xxx`) — correctness, options invariants, lifetimes
- `System.Text.Xml.Security` — DTD/XXE, decompression bounds, XML signature wrapping, WS-Security ordering
- `System.Text.Xml.Performance` (`STX2xxx`, `STX4xxx`–`STX7xxx`) — UTF-8/pipe fast paths, option/schema/transcoder caching
- `System.Text.Xml.AOT` — `XmlSerializerContext` and trim/NativeAOT-safe overloads
- `System.Text.Xml.Migration` (`STX3xxx`, companion migration rules) — guided & automated migration from `System.Xml.*`

## Full Rule Reference

See the complete [106-rule index, `.editorconfig` presets, and per-rule documentation](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/analyzers/README.md).
