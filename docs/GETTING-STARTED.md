# Getting started with CoreXml

Use the repository's pinned SDK `11.0.101` (`latestPatch` roll-forward) to build from source. The repository contains **52 `src/*` projects** producing **51 packable NuGet packages** targeting `net10.0` and `net11.0` (50 packages apply on `net10.0`; all 51 including `net11.0`-only `CoreXml.Compression` apply on `net11.0`). `CoreXml` auto-bundles `CoreXml.Analyzers` (**147 `CXML*` diagnostics**, **11 `CXMLG*` generator diagnostics**, and **87 automated code fixes**). All shipped assemblies are strong-name signed (`PublicKeyToken=cb1b1974a756f606`). This independent library is currently at `0.4.0` (pre-1.0). See the [feature map](FEATURES.md#limits-and-known-gaps) for current bounds and [GitHub issues](https://github.com/ChaseDRedmon/CoreXml/issues) for open items.

## Which package should I install?

Start with **Core Tier** packages (10 packages prioritized for stability, performance, and cross-stack parity):

| If you are building... | Install |
| --- | --- |
| General XML serialization, `Utf8XmlReader`/`Utf8XmlWriter`, DOM, `Nodes`, `DataContract`, or MTOM | `CoreXml` (auto-bundles `CoreXml.Analyzers`) |
| NativeAOT or trimmed apps / fastest compile-time contracts | `CoreXml` + `CoreXml.SourceGeneration` |
| Legacy `System.Xml` migration audit only (zero runtime dependency) | `CoreXml.Analyzers` (`PrivateAssets="all"`) |
| ASP.NET Core MVC XML endpoints / `HttpClient` | `CoreXml.AspNetCore` / `CoreXml.Http` |
| CoreWCF SOAP 1.1/1.2 services | `CoreXml.CoreWCF` |
| XMLDSig 1.1, Exc-C14N, C14N 1.0/1.1, or XML Encryption 1.1 | `CoreXml.Cryptography` |
| Streaming XML↔JSON / FHIR R4 directory transcoding | `CoreXml.Json` |
| Streaming W3C XSD 1.0 or XPath 2.0 | `CoreXml.Schema` / `CoreXml.XPath2` |

Opt-in **Preview Platform & Protocol Companions** (19 packages) and **Preview Domain Vertical Companions** (22 packages) are listed with support expectations in [PACKAGES.md](PACKAGES.md#package-tiers).

## 1. Reference the library

From a source checkout, reference the projects directly:

```xml
<ItemGroup>
  <ProjectReference Include="path/to/checkout/src/CoreXml/CoreXml.csproj" />
  <!-- Optional: compile-time generated metadata (see step 5) -->
  <ProjectReference Include="path/to/checkout/src/CoreXml.SourceGeneration/CoreXml.SourceGeneration.csproj"
                    OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
</ItemGroup>
```

From packages, add the matching `CoreXml` and `CoreXml.SourceGeneration` package references at **`0.4.0`** and keep them in lockstep. Package build and verification details live in [CONTRIBUTING.md](../CONTRIBUTING.md).

The runtime and generator add **no NuGet dependencies**.

## 2. Your first contract

Mapping attributes live in `CoreXml.Serialization` as the primary API. For migration convenience, `CoreXml` also honors BCL `System.Xml.Serialization` member attributes (`[XmlArray]`, `[XmlArrayItem]`, `[XmlChoiceIdentifier]`, `[XmlEnum]`, `[XmlText]`, and `[XmlNamespaceDeclarations]`) as well as `System.Runtime.Serialization` `[DataContract]` / `[DataMember]` contracts (via `DataContractXmlTypeInfoResolver`). These adapters do not imply full wire-format compatibility with the legacy BCL serializer — see [CONFORMANCE.md](CONFORMANCE.md#bcl-systemxml-parity-and-intentional-divergences) for intentional security and specification divergences:

```csharp
using CoreXml;
using CoreXml.Serialization;
using Serializer = CoreXml.XmlSerializer;

[XmlRoot("order", Namespace = "urn:orders")]
public class Order
{
    [XmlAttribute("id")] public int Id { get; set; }
    [XmlElement("product", Namespace = "urn:orders")] public string Product { get; set; } = "";
}
```

Element namespaces default to the empty namespace. Set `Namespace` on each element that belongs to the order namespace. Properties use their CLR names unless a mapping attribute supplies another name.

## 3. Serialize and deserialize

```csharp
string xml = Serializer.Serialize(new Order { Id = 42, Product = "Tea & coffee" });
Order? order = Serializer.Deserialize<Order>(xml);
```

`Serialize` returns a string; for transport-ready bytes use:

```csharp
byte[] utf8 = Serializer.SerializeToUtf8Bytes(order);
```

Buffers, streams, pipes, async sequences, and MTOM packages are supported too: `Serializer.Serialize<T>(IBufferWriter<byte>, value)` writes directly into pooled buffers (including `XmlPooledBufferWriter` with `MaxBytes` and `TryReadFrom*` helpers); `Serialize` / `SerializeAsync` and `Deserialize` / `DeserializeAsync` work over `Stream` (including `XmlPrefixedReadStream`), `PipeWriter`, and `PipeReader`; `SerializeAsyncEnumerable` / `DeserializeAsyncEnumerable` stream both scalar and complex items (in wrapped documents or `0x1E` `XmlAsyncSequenceMode.FramedDocuments`); `Utf8XmlReader` (`Utf8XmlStartTag`, `FragmentMode`) and `Utf8XmlWriter` (`FragmentMode`, `AddInheritedNamespace*`) provide low-level UTF-8 token I/O; and `XmlMtomSerializer` / `XmlMultipartReader` stream MIME `multipart/related` (`application/xop+xml`) packages. `CoreXml.Dom.XmlDocument` enforces bounded quotas with typed `XmlProcessingException` (`XmlProcessingFailureKind`) errors, and `XmlWhitespace.{CharSearchValues,Utf8SearchValues,IsAllXmlWhitespace}` / `XmlEncoding.CountUtf16Chars` expose SIMD-accelerated helpers. See [FEATURES.md](FEATURES.md#reading-and-writing) and [UTF-8 Token & Buffer APIs](FEATURES.md#utf-8-token-and-buffer-apis).

## 4. Options

Options are ordinary objects until an operation freezes them (frozen options are immutable and cached):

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

Actual operation options are authoritative and freeze on preparation. See [Layout & Formatting](FEATURES.md#layout-and-formatting) for the full option surface.

## 5. Source generation (optional)

Add the analyzer reference from step 1 and declare a context in its own file.

```csharp
using CoreXml.Serialization;

[XmlSerializable(typeof(Order))]
public partial class OrderContext : XmlSerializerContext;
```

Pass the generated context to both calls.

```csharp
string xml = Serializer.Serialize(new Order { Id = 42, Product = "Tea & coffee" }, OrderContext.Default);
Order? copy = Serializer.Deserialize<Order>(xml, OrderContext.Default);
```

For options-based calls, set `XmlSerializerOptions.TypeInfoResolver` to `OrderContext.Default`. The default reflection path can produce trimming and Native AOT warnings. Verify the exact published application and contracts you intend to deploy. See [Engineering Workflow](ENGINEERING.md).

## 6. Where to go next

- [Documentation hub](README.md) — full index of guides, specifications, and package documentation.
- [Runnable Samples](../samples/README.md) — ASP.NET Core, CoreWCF + WS-Security, NativeAOT, streaming pipes, XMLDSig/SAML 2.0, FHIR R4, and ISO 20022.
- [Migration Guide](MIGRATION.md) — side-by-side Before/After guides for `System.Xml.Serialization.XmlSerializer`, `DataContractSerializer`, `XDocument`/`XmlDocument`, and `SignedXml`.
- [Package Catalog & Tiers](PACKAGES.md) — all 51 packable NuGet packages grouped into Core Tier, Preview Companions, and Domain Companions.
- [Feature Map & Guide](FEATURES.md) — contracts, collections, dictionaries, nil/null semantics, scalars, constructors, converters, layout, editable nodes, UTF-8 tokens, and async streaming.
- [XML Cryptography & Message Security](CRYPTOGRAPHY.md) — C14N 1.0/1.1, XMLDSig 1.1, XPath Filter 2.0, XML Encryption 1.1, post-quantum ML-DSA/ML-KEM, legacy opt-in, and CoreWCF SOAP security middleware.
- [Conformance & BCL Parity](CONFORMANCE.md) — XML 1.0/1.1 profiles, W3C 20130923 setup, test coverage, and intentional `System.Xml` divergences (`DIV-01`–`DIV-10`).
- [Benchmarks Overview](BENCHMARKS.md) — cross-language PubMed, E2E HTTP/MVC/CoreWCF, companion, cryptography, and SIMD highlights.
- [Engineering Workflow](ENGINEERING.md) — SDK/TFM policy, PublicApiAnalyzers, fuzzing runbook, and signed release provenance.
- [Roslyn Analyzers, Code Fixes & Migration](analyzers/README.md) — `147 CXML*` + `11 CXMLG*` diagnostics and `87` code fixes.
