# System.Text.Xml

`System.Text.Xml` is a high-performance, secure-by-default XML stack for `.NET 10` and `.NET 11` (`IsAotCompatible=true`). It provides reflection and Roslyn source-generated serialization (`XmlSerializerContext`), SIMD-accelerated UTF-8 token APIs (`Utf8XmlReader` / `Utf8XmlWriter`), streaming `PipeReader` / `PipeWriter` I/O, zero-copy read-only `System.Text.Xml.Dom.XmlDocument`, editable `System.Text.Xml.Nodes.XmlElementNode`, `DataContract` contracts, MTOM/XOP, XML 1.0/1.1, and opt-in XInclude.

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

## Security Defaults

- `AllowDtd = false` by default (`DtdProcessing.Prohibit` on token readers).
- Bounded `MaxDepth`, `MaxCharactersInDocument`, `MaxCharactersFromEntities`, and name/attribute quotas.
- Strict XML 1.0 Fourth/Fifth Edition and XML 1.1 character/name validation with no silent fallback.

## Documentation & Companion Packages

- [Getting Started](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/GETTING-STARTED.md)
- [Feature Guide](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/FEATURE-GUIDE.md)
- [UTF-8 Token APIs](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/UTF8-TOKENS.md)
- [Conformance](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/CONFORMANCE.md)
- [Performance & Benchmarks](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/PERFORMANCE.md)
- [Security Policy](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/SECURITY.md)
- [Repository & Companion Packages](https://github.com/ChaseDRedmon/System.Text.Xml)
