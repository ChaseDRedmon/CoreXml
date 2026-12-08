# Getting started with System.Text.Xml

This guide is for application developers who want to serialize XML in .NET with familiar
System.Text.Json ergonomics. It assumes a current .NET SDK (10.0.300 or compatible) and a project
targeting `net10.0`.

> **Status**: experimental, independent library. Not a Microsoft product, not published on NuGet,
> and not feature-complete against System.Text.Json-for-XML. Everything here is implemented and
> test-verified within its documented bounds; anything outside those bounds is listed in the
> [feature guide](FEATURE-GUIDE.md#limits-and-known-gaps).

## 1. Reference the library

From a source checkout, reference the projects directly:

```xml
<ItemGroup>
  <ProjectReference Include="path/to/System.Text.Xml/System.Text.Xml.csproj" />
  <!-- Optional: compile-time generated metadata (see step 5) -->
  <ProjectReference Include="path/to/System.Text.Xml.SourceGeneration/System.Text.Xml.SourceGeneration.csproj"
                    OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
</ItemGroup>
```

From local packages (private preview artifacts — no public NuGet), add the matching
`System.Text.Xml` and `System.Text.Xml.SourceGeneration` package references at **0.1.0-preview.1**
and keep them in lockstep. Package consumption details are in the repository README's
*Local packages* section and [CONTRACTS.md](../CONTRACTS.md#local-package-verification).

The runtime and generator add **no NuGet dependencies**.

## 2. Your first contract

Mapping attributes live in `System.Text.Xml.Serialization`. They are deliberately similar to
`System.Xml.Serialization` attributes but are a separate API, and they do not imply wire-format
compatibility with the BCL serializer:

```csharp
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Serializer = System.Text.Xml.XmlSerializer;

[XmlRoot("order", Namespace = "urn:orders")]
public class Order
{
    [XmlAttribute("id")] public int Id { get; set; }
    [XmlElement("product", Namespace = "urn:orders")] public string Product { get; set; } = "";
}
```

Rules that differ from intuition:

- Element namespaces default to **empty**, not to the root namespace. Put `Namespace = ...` on
  every element you want namespaced (as above).
- Properties are mapped by their CLR names unless a attribute renames them.

## 3. Serialize and deserialize

```csharp
string xml = Serializer.Serialize(new Order { Id = 42, Product = "Tea & coffee" });
Order? order = Serializer.Deserialize<Order>(xml);
```

`Serialize` returns a string; for transport-ready bytes use:

```csharp
byte[] utf8 = Serializer.SerializeToUtf8Bytes(order);
```

Streams work too (`Serializer.Serialize(stream, value)`, `Serializer.SerializeAsync(stream, value)`
for the bounded async profile). Deserialization overloads accept strings, spans and streams per the
[feature guide](FEATURE-GUIDE.md#reading-and-writing).

## 4. Options

Options are ordinary objects until an operation freezes them (frozen options are immutable and
cached):

```csharp
var options = new XmlSerializerOptions
{
    WriteIndented = true,
    IndentCharacter = ' ',
    IndentSize = 2,
};
string xml = Serializer.Serialize(order, options);
Order? back = Serializer.Deserialize<Order>(xml, options);
```

Actual operation options are authoritative and freeze on preparation. See the
[feature guide](FEATURE-GUIDE.md#layout-and-formatting) for the full option surface.

## 5. Source generation (optional)

For trimmed/AOT-friendly scenarios and faster startup, generate metadata at compile time instead of
using reflection discovery. Add the SourceGeneration project reference as an analyzer (step 1), then
declare a context:

```csharp
[XmlSerializable(typeof(Order))]
public partial class OrderContext : XmlSerializerContext;
```

and bind it through options:

```csharp
var options = new XmlSerializerOptions { TypeInfoResolver = new OrderContext() };
string xml = Serializer.Serialize(order, options);
Order? back = Serializer.Deserialize<Order>(xml, options);
```

Without a resolver, the default is cached **reflection** contracts. Reflection-capable paths retain
trimming/AOT warnings; finite execution evidence is not general AOT support (see
[limits](FEATURE-GUIDE.md#limits-and-known-gaps)). The generator requires a compatible compiler
host — SDK 10.0.300's Roslyn is verified; older compilers have been observed rejecting the analyzer.

## 6. Where to go next

- [Feature guide](FEATURE-GUIDE.md) — collections, dictionaries, nil/null semantics, scalars,
  constructors, converters, layout.
- [Feature map](FEATURES.md) — per-area parity status with evidence links.
- [Contracts (historical README)](../CONTRACTS.md) — complete engineering contracts and bounded
  branch scopes.
- [Verification](VERIFICATION.md) — what has actually been tested, and how.