<div align="center">

# System.Text.Xml

**The familiar feel of System.Text.Json, with the semantics of XML.**

`C#` · `.NET 10` · `Experimental preview`

[Quick start](#quick-start) · [Getting started](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/GETTING-STARTED.md) · [Features](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/USER-FEATURES.md) · [Roadmap](https://github.com/ChaseDRedmon/System.Text.Xml/milestones)

</div>

System.Text.Xml is an independent .NET library for strongly typed XML serialization and deserialization, inspired by the API design of `System.Text.Json`.

It treats XML as XML: elements, attributes, namespaces, text and explicit nulls are first-class concepts.

## Quick start

**Requirements:** .NET 10. The library is currently available from source or verified local preview packages; it is not published on NuGet.org.

Reference the runtime project in your application (see the [getting started guide](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/GETTING-STARTED.md) for setup and local packages).

```csharp
using System.Text.Xml;
using System.Text.Xml.Serialization;

var order = new Order { Id = 42, Product = "Tea & coffee" };
var options = new XmlSerializerOptions { WriteIndented = true };

string xml = XmlSerializer.Serialize(order, options);
Order? copy = XmlSerializer.Deserialize<Order>(xml, options);

Console.WriteLine(xml);

[XmlRoot("order", Namespace = "urn:orders")]
public class Order
{
    [XmlAttribute("id")]
    public int Id { get; set; }

    [XmlElement("product", Namespace = "urn:orders")]
    public string Product { get; set; } = "";
}
```

The XML contains:

```xml
<order id="42" xmlns="urn:orders">
  <product>Tea &amp; coffee</product>
</order>
```

## Features

| Capability | What you can do |
| --- | --- |
| Typed serialization | Read and write supported C# objects, scalars and collections. |
| XML mappings | Configure elements, attributes, namespaces, text and null values. |
| Flexible I/O | Work with strings, UTF-8 bytes and streams. |
| Source generation | Generate XML contract metadata at compile time, or use cached reflection on JIT. |
| Customization | Use serializer options, converters and formatting controls. |
| Streaming | Use bounded UTF-8 token readers/writers and selected asynchronous operations. |
| Secure defaults | DTD processing disabled by default, external resolution denied and finite read limits. |

See the [feature guide](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/USER-FEATURES.md) for supported cases and limitations.

## Documentation

- [Getting started](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/GETTING-STARTED.md) — project references, local packages, source generation and I/O examples.
- [Feature guide](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/USER-FEATURES.md) — capabilities and important compatibility boundaries.
- [UTF-8 token API guide](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/UTF8-TOKENS.md) — reader/writer usage and ownership rules.
- [Engineering and verification](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/ENGINEERING.md) — contributing, tests and development workflow.
- [Detailed contracts and historical notes](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/CONTRACTS.md) — implementation details and earlier technical evidence.

## XML processing in P3

The default synchronous reader uses the library’s production parser for strict UTF-8 and UTF-16 byte input. Set `XmlSerializerOptions.UseNativeReader = true` to opt into the platform `System.Xml` reader. Framework reader and writer types remain part of the API. See the [feature guide](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/USER-FEATURES.md) for writer selection, internal DTD validation and deployment scope.

P3 merged on November 29, 2026 (UTC). Its conformance and deployment results apply to the exercised profiles. This independent project is an experimental preview. [P3 verification receipt](https://github.com/ChaseDRedmon/System.Text.Xml/issues/148#issuecomment-7250345340)

[Report an issue](https://github.com/ChaseDRedmon/System.Text.Xml/issues) · [Track development](https://github.com/ChaseDRedmon/System.Text.Xml/milestones)
