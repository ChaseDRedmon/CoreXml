# CoreXml

> **Package Tier:** **Core Tier** (pre-1.0) — primary general-purpose package prioritized for API stability, performance, and cross-stack parity. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

`CoreXml` is a high-performance XML stack for `.NET 10` (`net10.0`) and `.NET 11` (`net11.0`, `IsAotCompatible=true`, `runtime-async=on` on `net11.0`) with a security-focused posture and **zero external runtime dependencies**. It provides reflection and Roslyn source-generated serialization (`XmlSerializerContext`), SIMD-accelerated UTF-8 token APIs (`Utf8XmlReader` / `Utf8XmlWriter` / `Utf8XmlStreamWriter`), streaming `PipeReader` / `PipeWriter` I/O, zero-copy read-only `CoreXml.Dom.XmlDocument`, editable `CoreXml.Nodes.XmlElementNode`, `DataContract` contracts, MTOM/XOP (`XmlMultipartReader` / `XmlMtomSerializer`), XML 1.0 (4e/5e) and XML 1.1 / Namespaces 1.1 (`XmlVersion.Xml11`), and opt-in XInclude.

## Quick Start

```csharp
using CoreXml.Serialization;
using Serializer = CoreXml.XmlSerializer;

var order = new Order { Id = 42, Product = "Tea & coffee" };
string xml = Serializer.Serialize(order);
Order? copy = Serializer.Deserialize<Order>(xml);
byte[] utf8 = Serializer.SerializeToUtf8Bytes(order);

[XmlRoot("order", Namespace = "urn:orders")]
public sealed class Order
{
    [XmlAttribute("id")]
    public int Id { get; set; }

    [XmlElement("product", Namespace = "urn:orders")]
    public string Product { get; set; } = string.Empty;
}
```

For NativeAOT and maximum throughput, pair with `CoreXml.SourceGeneration` and declare an `[XmlSerializable]` context:

```csharp
[XmlSerializable(typeof(Order))]
public sealed partial class OrderContext : XmlSerializerContext;

string xml = Serializer.Serialize(order, OrderContext.Default);
Order? copy = Serializer.Deserialize<Order>(xml, OrderContext.Default);
```

## Key Primitives & Features

- **Tier-1 Direct UTF-8 Fast Paths (`0.3.0`):** O(1) `XmlInputRouteClassifier` and precomputed `XmlSerializerOptions` fast-path flags route XML 1.0 declaration prologs, zero-boxing `struct`/`record struct`/tuple DTOs, polymorphic & C# 15 `closed` hierarchies, choices, C#/F# unions, inline dictionaries, `FrozenSet<T>`/`FrozenDictionary<string, T>`/`ReadOnlyCollection<T>`, modern BCL scalars (`BigInteger`, `Rune`, `IPAddress`/`IPNetwork`/`IPEndPoint`, `TimeZoneInfo`, `CultureInfo`, `Complex`, `ArraySegment<byte>`, `.NET 11` `BFloat16`/`Decimal32`/`Decimal64`/`Decimal128`), `WriteIndented` `IBufferWriter<byte>`/`CoreXmlWriter`, and bounded non-`MemoryStream` writes directly onto fast UTF-8 paths.
- **Low-allocation UTF-8 Token & Buffer Primitives:** `Utf8XmlReader` (with `LocalNameByteLength`/`NameByteLength`/`PrefixByteLength`, `TryCopyLocalNameTo`/`TryCopyNameTo`/`TryCopyPrefixTo`/`TryCopyValueTo`, and `Utf8XmlReaderOptions.FragmentMode`), `Utf8XmlStartTag` for reusable start-tag/attribute inspection, `Utf8XmlWriter` / `Utf8XmlStreamWriter` (`XmlWriterOptions.FragmentMode`, `MaxNamespaceDeclarations`, and `AddInheritedNamespace`/`AddInheritedNamespaceUtf8`), `XmlPooledBufferWriter` (`MaxBytes`, `TryReadFrom`/`TryReadFromAsync`), `XmlPrefixedReadStream`, `XmlScalar.TryParseXsdDateTime` (UTF-8 & UTF-16 strict XSD date/time parser), `XmlWhitespace` (`CharSearchValues`, `Utf8SearchValues`, `IsAllXmlWhitespace`), and SIMD `XmlEncoding.CountUtf16Chars` (`24.6×–25.9×` vs. `Encoding.UTF8.GetCharCount` in microbenchmarks).
- **Consolidated .NET 10/11 BCL Foundations:** Strong-name signed (`PublicKeyToken=cb1b1974a756f606`), targeting `net10.0;net11.0` with `<AllowUnsafeBlocks>false</AllowUnsafeBlocks>`, C# 12 `[InlineArray]` `StackBufferN<T>` buffers, zero `#if NET*` blocks in `src/` (using `.net10.cs`/`.net11.cs` suffix routing), and zero runtime delegation to `System.Xml` or `SignedXml`.
- **Bundled Roslyn Analyzers:** Automatically bundles `CoreXml.Analyzers.dll` and `CoreXml.CodeFixes.dll` (`147` `CXML*` diagnostics including security rules `CXML1013`–`CXML1015` and `CXML6010`, and `87` automated code fixes — `82` `CXML*`, `5` `CXMLG*` — covering correctness, security, performance, NativeAOT, and `System.Xml` migration).

## Security Defaults

- `AllowDtd = false` by default (`DtdProcessing.Prohibit` on token readers).
- Bounded `MaxDepth`, `MaxCharactersInDocument`, `MaxCharactersFromEntities`, `XmlWriterOptions.MaxNamespaceDeclarations`, and typed quota exceptions on `Dom.XmlDocument`.
- Strict XML 1.0 Fourth/Fifth Edition and opt-in XML 1.1 / Namespaces 1.1 (`XmlVersion.Xml11`) character and name validation with no silent fallback.

## Documentation & Companion Packages

- [Getting Started](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/GETTING-STARTED.md)
- [Feature Map & Guide](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/FEATURES.md)
- [UTF-8 Token APIs](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/FEATURES.md#utf-8-token-and-buffer-apis)
- [Analyzers & Migration Guide](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/analyzers/README.md)
- [Conformance](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CONFORMANCE.md)
- [Benchmarks Overview](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/BENCHMARKS.md)
- [Security Policy](https://github.com/ChaseDRedmon/CoreXml/blob/main/SECURITY.md)
- [Repository & Companion Packages](https://github.com/ChaseDRedmon/CoreXml)
