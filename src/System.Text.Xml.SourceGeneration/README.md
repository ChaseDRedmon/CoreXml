# System.Text.Xml.SourceGeneration

Roslyn incremental source generator for `System.Text.Xml` (`DevelopmentDependency=true`). Generates compile-time `XmlSerializerContext` metadata, direct UTF-8 writers/readers, `DataContract` support, polymorphism, unions, and NativeAOT-ready contracts without runtime reflection or dynamic code generation.

## Usage

Reference `System.Text.Xml.SourceGeneration` as an analyzer alongside `System.Text.Xml` and annotate a `partial` `XmlSerializerContext`:

```csharp
using System.Text.Xml.Serialization;

[XmlSourceGenerationOptions(WriteIndented = false)]
[XmlSerializable(typeof(Order))]
public sealed partial class OrderContext : XmlSerializerContext;
```

Pass the generated context to `XmlSerializer`, `System.Net.Http.Xml`, `System.Text.Xml.AspNetCore`, or `System.Text.Xml.Json`:

```csharp
byte[] utf8 = System.Text.Xml.XmlSerializer.SerializeToUtf8Bytes(order, OrderContext.Default);
Order? copy = System.Text.Xml.XmlSerializer.Deserialize<Order>(utf8, OrderContext.Default);
```

## Diagnostics

The generator reports compile-time diagnostics `STXG001`–`STXG011` for unsupported shapes, duplicate names, invalid XML names, and configuration conflicts.

## Host SDK Requirement

This analyzer targets `net10.0` (Roslyn 5.x) and requires a `.NET 10+` SDK compiler host (`dotnet build` / `.NET 10+` MSBuild). Legacy .NET Framework MSBuild hosts cannot load `net10.0` Roslyn analyzers.

## Documentation

- [Getting Started — Source Generation](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/GETTING-STARTED.md#5-source-generation-optional)
- [Feature Guide](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/FEATURE-GUIDE.md)
- [Repository](https://github.com/ChaseDRedmon/System.Text.Xml)
