# System.Text.Xml

**Experimental, independent .NET library. Not a Microsoft product.** A serializer for XML that keeps
the mental model of `System.Text.Json`: same option shapes, same converter and metadata concepts,
XML defining the wire — elements, attributes, expanded names, ordered content and document
boundaries. It is **not** a complete System.Text.Json-for-XML implementation yet; the parity goal is
tracked in [GitHub issues](https://github.com/ChaseDRedmon/System.Text.Xml/issues).

New here? Start with [Getting started](docs/GETTING-STARTED.md). Looking for what's supported? See
the [feature guide](docs/FEATURE-GUIDE.md) or the detailed [feature map](docs/FEATURES.md).

## Quick start

Reference the project (or a local package — see [local packages](#local-packages)):

```xml
<ProjectReference Include="path/to/System.Text.Xml/System.Text.Xml.csproj" />
<!-- Optional source generation: -->
<ProjectReference Include="path/to/System.Text.Xml.SourceGeneration/System.Text.Xml.SourceGeneration.csproj"
                  OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
```

Define a contract with the library's own mapping attributes (in `System.Text.Xml.Serialization` —
**not** `System.Xml.Serialization`, and no wire-format compatibility with that serializer is implied):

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

Serialize and read back:

```csharp
string xml = Serializer.Serialize(new Order { Id = 42, Product = "Tea & coffee" });
Order? order = Serializer.Deserialize<Order>(xml);
byte[] utf8 = Serializer.SerializeToUtf8Bytes(order);   // UTF-8 bytes for transport
```

Without a resolver you get cached reflection contracts. For trimmed/AOT-friendly or generated
metadata, register a context:

```csharp
var options = new XmlSerializerOptions { TypeInfoResolver = new OrderContext() };
string xml = Serializer.Serialize(new Order { Id = 42, Product = "Tea & coffee" }, options);
Order? order = Serializer.Deserialize<Order>(xml, options);

[XmlSerializable(typeof(Order))]
public partial class OrderContext : XmlSerializerContext;
```

Element namespaces default to empty, not to the root namespace. Layout is available through frozen
options (`WriteIndented`, `IndentCharacter`, `IndentSize`, `NewLine`); see the
[feature guide](docs/FEATURE-GUIDE.md#layout-and-formatting).

## Capabilities at a glance

| Area | State |
|---|---|
| Strings, UTF-8 and stream serialization; scalars incl. `Int128`/`UInt128`, `Half`, `Version`, `DateOnly`/`TimeOnly`, `Memory<byte>` Base64 | Implemented |
| Public-property contracts; namespace-aware elements/attributes; text-only contracts | Implemented |
| Arrays, lists, linked lists, sets, queues, stacks, concurrent collections, string-key dictionaries | Implemented (documented collection shapes) |
| Custom element converters; frozen options; generated object metadata and source generation | Implemented |
| Bounded async streaming (scalar reads, scalar-list enumeration, flat writes) | Implemented, bounded profile |
| Bounded constructor/initializer subsets (C0 family), C# `required` support within those profiles | Implemented, bounded |
| Owned reader/writer engines (no Microsoft `System.Xml` dependency); XML 1.0 Fourth/Fifth Edition selection | Implemented; external XML resources unsupported |
| Bounded UTF-8 token APIs ([docs/UTF8-TOKENS.md](docs/UTF8-TOKENS.md)) | Implemented, separate surface |
| ASP.NET Core / CoreWCF SOAP adapters | [CoreWCF adapter](src/System.Text.Xml.CoreWCF/README.md) merged (preview); ASP.NET Core formatters planned (#247) |
| Polymorphism, reference preservation/population, general async object reads, XML 1.1, schema export, mixed-content DOM, general trim/AOT, public NuGet publication | **Not yet** — tracked in issues |

Object binding is not lossless XML: for mixed content, comments or lexical structure, use an
independent XML DOM application. Failed serialization can leave partial output; use an
application-owned buffer when you need atomic output.

## Documentation

- [Getting started](docs/GETTING-STARTED.md) — install, first contract, options, generators
- [Feature guide](docs/FEATURE-GUIDE.md) — user-facing contracts, collections, nil/null, layout, scalars
- [Feature map](docs/FEATURES.md) — STJ-area parity status with evidence links
- [Contracts (historical README)](CONTRACTS.md) — the complete former root README, preserved with anchors
- [Conformance](docs/CONFORMANCE.md) · [Verification](docs/VERIFICATION.md) · [Performance](docs/PERFORMANCE.md)
- [Delivery gates / plan](docs/PLAN.md) · [Next design stage](docs/NEXT-DESIGN-STAGE.md) · [Research](docs/RESEARCH.md)

## Build and verify

Run from this repository, so `global.json` selects SDK 10.0.300:

```sh
dotnet test tests/System.Text.Xml.Tests/System.Text.Xml.Tests.csproj -c Release
dotnet build System.Text.Xml.slnx -c Release
dotnet run --project benchmarks/System.Text.Xml.Benchmarks -c Release --no-build -- 100000
```

Runtime and generator have no added NuGet dependencies. Tests use xUnit and the SDK's Roslyn
assemblies. Target: net10.0. The generator requires a compatible compiler host, not merely a .NET 10
SDK (see the [retained local-package compiler probe](https://github.com/ChaseDRedmon/System.Text.Xml/issues/3#issuecomment-6963828635)).

## Local packages

The [P0 milestone](https://github.com/ChaseDRedmon/System.Text.Xml/milestone/2) delivers matching
local packages `System.Text.Xml` and `System.Text.Xml.SourceGeneration` at **0.1.0-preview.1** —
private, unsigned release-candidate artifacts only. There is **no public NuGet publication**. Use
only matching artifacts with actual package and external-consumer acceptance evidence in
[#113](https://github.com/ChaseDRedmon/System.Text.Xml/issues/113). Package-local verification
workflow details live in [CONTRACTS.md](CONTRACTS.md#local-package-verification).

GitHub verification is manual-dispatch only; no hosted workflows or paid services were run.