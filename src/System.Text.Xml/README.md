# System.Text.Xml

`System.Text.Xml` is a high-performance, secure-by-default XML stack for `.NET 10` (`net10.0`) and `.NET 11` (`net11.0`, `IsAotCompatible=true`, `runtime-async=on` on `net11.0`) with **zero external runtime dependencies**. It provides reflection and Roslyn source-generated serialization (`XmlSerializerContext`), SIMD-accelerated UTF-8 token APIs (`Utf8XmlReader` / `Utf8XmlWriter` / `Utf8XmlStreamWriter`), streaming `PipeReader` / `PipeWriter` I/O, zero-copy read-only `System.Text.Xml.Dom.XmlDocument`, editable `System.Text.Xml.Nodes.XmlElementNode`, `DataContract` contracts, MTOM/XOP (`XmlMultipartReader` / `XmlMtomSerializer`), XML 1.0 (4e/5e) and XML 1.1 / Namespaces 1.1 (`XmlVersion.Xml11`), and opt-in XInclude.

## Quick Start

```csharp
using System.Text.Xml.Serialization;
using Serializer = System.Text.Xml.XmlSerializer;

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

For NativeAOT and maximum throughput, pair with `System.Text.Xml.SourceGeneration` and declare an `[XmlSerializable]` context:

```csharp
[XmlSerializable(typeof(Order))]
public sealed partial class OrderContext : XmlSerializerContext;

string xml = Serializer.Serialize(order, OrderContext.Default);
Order? copy = Serializer.Deserialize<Order>(xml, OrderContext.Default);
```

## Key Primitives & Features

- **Low-allocation UTF-8 Token & Buffer Primitives:** `Utf8XmlReader` (with `LocalNameByteLength`/`NameByteLength`/`PrefixByteLength`, `TryCopyLocalNameTo`/`TryCopyNameTo`/`TryCopyPrefixTo`/`TryCopyValueTo`, and `Utf8XmlReaderOptions.FragmentMode`), `Utf8XmlStartTag` for reusable start-tag/attribute inspection, `Utf8XmlWriter` / `Utf8XmlStreamWriter` (`XmlWriterOptions.FragmentMode`, `MaxNamespaceDeclarations`, and `AddInheritedNamespace`/`AddInheritedNamespaceUtf8`), `XmlPooledBufferWriter` (`MaxBytes`, `TryReadFrom`/`TryReadFromAsync`), `XmlPrefixedReadStream`, `XmlWhitespace` (`CharSearchValues`, `Utf8SearchValues`, `IsAllXmlWhitespace`), and SIMD `XmlEncoding.CountUtf16Chars` (`24.6×–25.9×` vs. `Encoding.UTF8.GetCharCount` in microbenchmarks).
- **Consolidated .NET 10/11 BCL Foundations:** Targets `net10.0;net11.0` with zero `#if NET*` blocks in `src/` (using `.net10.cs`/`.net11.cs` suffix routing) and zero runtime delegation to `System.Xml` or `SignedXml`.
- **Bundled Roslyn Analyzers:** Automatically bundles `System.Text.Xml.Analyzers.dll` and `System.Text.Xml.CodeFixes.dll` (`143` `STX*` diagnostics and `86` automated code fixes — `81` `STX*`, `5` `STXG*` — covering correctness, security, performance, NativeAOT, and `System.Xml` migration).

## Security Defaults

- `AllowDtd = false` by default (`DtdProcessing.Prohibit` on token readers).
- Bounded `MaxDepth`, `MaxCharactersInDocument`, `MaxCharactersFromEntities`, `XmlWriterOptions.MaxNamespaceDeclarations`, and typed quota exceptions on `Dom.XmlDocument`.
- Strict XML 1.0 Fourth/Fifth Edition and opt-in XML 1.1 / Namespaces 1.1 (`XmlVersion.Xml11`) character and name validation with no silent fallback.

## Documentation & Companion Packages

- [Getting Started](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/GETTING-STARTED.md)
- [Feature Map & Guide](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/FEATURES.md)
- [UTF-8 Token APIs](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/FEATURES.md#utf-8-token-and-buffer-apis)
- [Analyzers & Migration Guide](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/analyzers/README.md)
- [Conformance](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/CONFORMANCE.md)
- [Benchmarks Overview](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/BENCHMARKS.md)
- [Security Policy](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/SECURITY.md)
- [Repository & Companion Packages](https://github.com/ChaseDRedmon/System.Text.Xml)
