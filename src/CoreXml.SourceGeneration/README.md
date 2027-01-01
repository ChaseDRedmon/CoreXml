# CoreXml.SourceGeneration

> **Package Tier:** **Core Tier** (pre-1.0) — primary general-purpose package prioritized for API stability, performance, and cross-stack parity. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

Roslyn incremental source generator for `CoreXml` (`DevelopmentDependency=true`, zero runtime dependencies). Generates compile-time `XmlSerializerContext` metadata, direct UTF-8 writers/readers (with per-model `[MethodImpl(NoInlining)]` read frames in multi-model contexts), full Tier-1 fast-path parity for `DataContract`, polymorphism (including C# 15 `closed` hierarchies), C#/F# unions, choices, zero-boxing `struct`/`record struct`/tuple DTOs, inline dictionaries, extended & `.NET 11` scalars, `[Flags]`/wide enums, sets/frozen/immutable collections & nullable items, and NativeAOT-ready contracts without runtime reflection or dynamic code generation for both `net10.0` and `net11.0` consumer targets.

## Usage

Reference `CoreXml.SourceGeneration` as an analyzer alongside `CoreXml` and annotate a `partial` `XmlSerializerContext`:

```csharp
using CoreXml.Serialization;

[XmlSourceGenerationOptions(WriteIndented = false)]
[XmlSerializable(typeof(Order))]
public sealed partial class OrderContext : XmlSerializerContext;
```

Pass the generated context to `XmlSerializer`, `CoreXml.Http`, `CoreXml.AspNetCore`, or `CoreXml.Json`:

```csharp
byte[] utf8 = CoreXml.XmlSerializer.SerializeToUtf8Bytes(order, OrderContext.Default);
Order? copy = CoreXml.XmlSerializer.Deserialize<Order>(utf8, OrderContext.Default);
```

## Diagnostics

The generator reports **12** compile-time diagnostics (`CXMLG001`–`CXMLG012`) for unsupported shapes, duplicate names, invalid XML names, ambiguous unions/choices, configuration conflicts, and opt-in Tier-1 fast-path bailout visibility (`CXMLG012`, disabled by default). Paired code fixes for `CXMLG*` diagnostics are provided by the bundled `CoreXml.CodeFixes` analyzer assembly.

## Host SDK Requirement

This analyzer targets `net10.0` (`Microsoft.CodeAnalysis.CSharp` 5.3.0) with `SuppressDependenciesWhenPacking=true` and requires a `.NET 10+` SDK compiler host (such as the repository's pinned SDK `11.0.101`). Legacy .NET Framework MSBuild hosts cannot load `net10.0` Roslyn analyzers.

## Documentation

- [Getting Started — Source Generation](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/GETTING-STARTED.md#5-source-generation-optional)
- [Feature Map & Guide](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/FEATURES.md)
- [Analyzer & Code Fix Guide](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/analyzers/README.md)
- [Repository](https://github.com/ChaseDRedmon/CoreXml)
