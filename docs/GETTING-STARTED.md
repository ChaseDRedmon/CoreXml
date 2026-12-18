# Getting started with System.Text.Xml

Use the repository's pinned SDK `11.0.101` (`latestPatch` roll-forward) to build from source. The repository contains 15 `src/*` projects producing **14 packable NuGet packages** targeting `net10.0` and `net11.0` (13 packages apply on `net10.0`; all 14 including `net11.0`-only `System.Text.Xml.Compression` apply on `net11.0`). `System.Text.Xml` also bundles `System.Text.Xml.Analyzers` (`106` `STX*` diagnostics + `69` code fixes alongside `11` `STXG*` source-generator diagnostics). This independent library is in preview (`0.1.0-preview.1`). The [feature guide](FEATURE-GUIDE.md#limits-and-known-gaps) and [backlog assessment](BACKLOG-AND-NEXT-STEPS.md) list current limits and open items.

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

Mapping attributes live in `System.Text.Xml.Serialization` as the primary API. For migration
convenience, `System.Text.Xml` also honors BCL `System.Xml.Serialization` member attributes
(`[XmlArray]`, `[XmlArrayItem]`, `[XmlChoiceIdentifier]`, `[XmlEnum]`, `[XmlText]`, and
`[XmlNamespaceDeclarations]`) as well as `System.Runtime.Serialization` `[DataContract]` /
`[DataMember]` contracts (via `DataContractXmlTypeInfoResolver`). These adapters do not imply full
wire-format compatibility with the legacy BCL serializer — see
[BCL-PARITY-TRIAGE.md](BCL-PARITY-TRIAGE.md) for intentional security and specification divergences:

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

Buffers, streams, pipes, async sequences, and MTOM packages are supported too:
`Serializer.Serialize<T>(IBufferWriter<byte>, value)` writes directly into pooled buffers (including `XmlPooledBufferWriter` with `MaxBytes` and `TryReadFrom*` helpers);
`Serialize` / `SerializeAsync` and `Deserialize` / `DeserializeAsync` work over `Stream` (including `XmlPrefixedReadStream`),
`PipeWriter`, and `PipeReader`; `SerializeAsyncEnumerable` / `DeserializeAsyncEnumerable` stream
both scalar and complex items (in wrapped documents or `0x1E` `XmlAsyncSequenceMode.FramedDocuments`);
`Utf8XmlReader` (`Utf8XmlStartTag`, `FragmentMode`) and `Utf8XmlWriter` (`FragmentMode`, `AddInheritedNamespace*`) provide low-level UTF-8 token I/O;
and `XmlMtomSerializer` / `XmlMultipartReader` stream MIME `multipart/related` (`application/xop+xml`) packages.
`System.Text.Xml.Dom.XmlDocument` enforces bounded quotas with typed `XmlProcessingException` (`XmlProcessingFailureKind`) errors, and `XmlWhitespace.{CharSearchValues,Utf8SearchValues,IsAllXmlWhitespace}` / `XmlEncoding.CountUtf16Chars` expose SIMD-accelerated helpers. See the
[feature guide](FEATURE-GUIDE.md#reading-and-writing) and [UTF-8 token guide](UTF8-TOKENS.md) for the full I/O surface.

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

- [Documentation hub](README.md) — full index of guides, specifications, and verification evidence.
- [Feature guide](FEATURE-GUIDE.md) — collections, dictionaries, nil/null semantics, scalars,
  constructors, converters, layout, nodes, and async streaming.
- [Feature map](FEATURES.md) — supported contracts, platform capabilities, and companion packages.
- [XML Cryptography & Message Security](CRYPTOGRAPHY.md) — C14N 1.0/1.1, XMLDSig 1.1, XPath Filter 2.0,
  XML Encryption 1.1, and CoreWCF SOAP security middleware.
- [Fuzzing & Security Audit](FUZZING-AND-SECURITY-AUDIT.md) — default quotas, fuzzing targets, and
  regression runbook.
- [BCL Parity Triage](BCL-PARITY-TRIAGE.md) — `System.Private.Xml` parity ledger and intentional
  divergences.
- [Conformance](CONFORMANCE.md) & [Performance](PERFORMANCE.md) — XML profiles, test coverage and benchmark results.
- [Roslyn Analyzers, Code Fixes & Migration](analyzers/README.md) — `106 STX*` + `11 STXG*` diagnostics and `69` code fixes.
- [Backlog & Next Steps](BACKLOG-AND-NEXT-STEPS.md) — remaining open issues (`#660`, `#537`, `#536`), workflow parity, and pre-`1.0` readiness.
- Companion packages: [XPath](../src/System.Text.Xml.XPath/README.md),
  [Schema](../src/System.Text.Xml.Schema/README.md) (W3C XSD 1.0 only),
  [Schematron](../src/System.Text.Xml.Schematron/README.md),
  [CoreWCF](../src/System.Text.Xml.CoreWCF/README.md) (& [CoreWCF.Security](../src/System.Text.Xml.CoreWCF.Security/README.md)),
  [Compression](../src/System.Text.Xml.Compression/README.md) (`net11.0`), and
  [Json](../src/System.Text.Xml.Json/README.md) (& [Json.AspNetCore](../src/System.Text.Xml.Json.AspNetCore/README.md)).
