# System.Text.Xml

**Experimental, independent .NET library. Not a Microsoft product, and not a complete
System.Text.Json-for-XML implementation yet.** The requested full parity/conformance goal is
tracked in [GitHub issues](https://github.com/ChaseDRedmon/System.Text.Xml/issues).

Implemented foundation: string/UTF-8/stream serialization, XML scalar values, public-property
contracts, namespace-aware elements/attributes, text-only contracts, arrays/lists/string-key
dictionaries, custom element converters, cached frozen options and generated object metadata.

The parser uses System.Xml. The W3C corpus run exposed XML 1.0 Fifth Edition gaps:
**1,390 passes, 319 mismatches, 867 not-run cases, 9 catalog-path errors** in the raw catalog.
An explicit path overlay makes all nine missing cases runnable: **1,398 passes, 320 mismatches,
867 not-run cases, zero harness errors**. Four malformed cases are fixed; full conformance still fails.
See [conformance](docs/CONFORMANCE.md); this is not a full-spec-conforming release.

## Build and verify

Run from this repository, so global.json selects SDK 10.0.300:

```sh
dotnet test tests/System.Text.Xml.Tests/System.Text.Xml.Tests.csproj -c Release
dotnet build System.Text.Xml.slnx -c Release
dotnet run --project benchmarks/System.Text.Xml.Benchmarks -c Release --no-build -- 100000
```

Runtime and generator have no added NuGet dependencies. Tests use xUnit and the SDK's Roslyn assemblies.
Target: net10.0. Generator currently requires an SDK10-compatible compiler host and source-project references;
NuGet analyzer packaging, cross-TFM compatibility and full NativeAOT validation remain open.
GitHub verification is manual-dispatch only; no hosted workflows or paid services were run.

## Use

Reference src/System.Text.Xml/System.Text.Xml.csproj. To enable generation, also add:

```xml
<ProjectReference Include="path/to/System.Text.Xml.SourceGeneration.csproj"
                  OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
```

```csharp
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Serializer = System.Text.Xml.XmlSerializer;

var options = new XmlSerializerOptions { TypeInfoResolver = new OrderContext() };
string xml = Serializer.Serialize(new Order { Id = 42, Product = "Tea & coffee" }, options);
Order? order = Serializer.Deserialize<Order>(xml, options);

// Without TypeInfoResolver, the default is cached reflection contracts.
byte[] utf8 = Serializer.SerializeToUtf8Bytes(order, options);

[XmlRoot("order", Namespace = "urn:orders")]
public class Order
{
    [XmlAttribute("id")] public int Id { get; set; }
    [XmlElement("product", Namespace = "urn:orders")] public string Product { get; set; } = "";
}

[XmlSerializable(typeof(Order))]
public partial class OrderContext : XmlSerializerContext;
```

Own mapping attributes live in System.Text.Xml.Serialization; they are NOT
System.Xml.Serialization attributes and do not imply compatibility with that serializer's wire format.
Element namespaces default to empty, not to the root namespace.
Lists use an enclosing member element with unqualified Item children. Dictionaries use
unqualified Entry elements with a key attribute and one Value element.

## Reader and native DOM interoperability

```csharp
var options = new XmlSerializerOptions { MaxDepth = 64 };
using var reader = options.CreateReader(inputStream);
var document = System.Xml.Linq.XDocument.Load(reader, System.Xml.Linq.LoadOptions.PreserveWhitespace);
```

Both serializer and public reader share the same depth/character/DTD policy. Readers/writers leave
caller streams open. Options freeze on first use; configure first and reuse across concurrent operations.
DTD processing defaults to prohibited. Opt-in AllowDtd supports internal entities only; external
resolution always throws without I/O. This is not a validating parser or XSD validator.
Read converters consume exactly one element; write converters are trusted and responsible for their own depth.

## Current boundaries

- Generated object contracts use direct getters/setters/construction; collections still use runtime
  reflection. No blanket trimming/AOT guarantee or generated direct-write fast path yet.
- No async/segmented streaming, polymorphism, reference preservation, constructor binding, populate,
  mutable XML-specific node API, schema export, XML1.1 or complete feature parity.
- C# required/init-only model members are rejected until their contracts are implemented.
  XmlRequired currently enforces presence, not non-nullability.
- Object binding is not lossless XML; use the native DOM for mixed content, comments and lexical structure.
- Span deserialization currently copies. Benchmarks are provisional, not a performance guarantee.
- Writer/format/contract errors may use XmlException, ArgumentException, FormatException,
  OverflowException, NotSupportedException or reflected accessor exceptions; uniform paths are pending.
- Failed serialization can leave partial output. Use an application-owned buffer for atomic output.

[Feature map](docs/FEATURES.md) · [Research](docs/RESEARCH.md) · [Verification](docs/VERIFICATION.md) ·
[Performance](docs/PERFORMANCE.md) · [Delivery gates](docs/PLAN.md) ·
[Next design stage: generation, hosting and UTF-8 APIs](docs/NEXT-DESIGN-STAGE.md)
