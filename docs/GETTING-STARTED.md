# Getting started with System.Text.Xml

Use the repository's pinned SDK 11.0.101 to build from source. Applications can
target `net10.0` or `net11.0`. This independent library is in preview. The
[feature guide](FEATURE-GUIDE.md#limits-and-known-gaps) lists the current limits.

## 1. Reference the library

From a source checkout, reference the projects directly:

```xml
<ItemGroup>
  <ProjectReference Include="path/to/checkout/src/System.Text.Xml/System.Text.Xml.csproj" />
  <!-- Optional: compile-time generated metadata (see step 5) -->
  <ProjectReference Include="path/to/checkout/src/System.Text.Xml.SourceGeneration/System.Text.Xml.SourceGeneration.csproj"
                    OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
</ItemGroup>
```

From local packages (private preview artifacts — no public NuGet), add the matching
`System.Text.Xml` and `System.Text.Xml.SourceGeneration` package references at **0.1.0-preview.1**
and keep them in lockstep. Package build and verification details live in [CONTRIBUTING.md](../CONTRIBUTING.md).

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

Element namespaces default to the empty namespace. Set `Namespace` on each
element that belongs to the order namespace. Properties use their CLR names
unless a mapping attribute supplies another name.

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

Add the analyzer reference from step 1 and declare a context in its own file.

```csharp
using System.Text.Xml.Serialization;

[XmlSerializable(typeof(Order))]
public partial class OrderContext : XmlSerializerContext;
```

Pass the generated context to both calls.

```csharp
string xml = Serializer.Serialize(new Order { Id = 42, Product = "Tea & coffee" }, OrderContext.Default);
Order? copy = Serializer.Deserialize<Order>(xml, OrderContext.Default);
```

For options-based calls, set `XmlSerializerOptions.TypeInfoResolver` to
`OrderContext.Default`. The default reflection path can produce trimming and
Native AOT warnings. Verify the exact published application and contracts
you intend to deploy. See the [compiler and deployment checks](ENGINEERING.md).

## 6. Where to go next

- [Feature guide](FEATURE-GUIDE.md) — collections, dictionaries, nil/null semantics, scalars,
  constructors, converters, layout.
- [Feature map](FEATURES.md) — supported contracts and integrations.
- [Conformance](CONFORMANCE.md) & [Performance](PERFORMANCE.md) — XML profiles, test coverage and benchmark results.
