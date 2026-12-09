using System.Collections.Generic;
using System.Text.Xml.Serialization;

namespace SystemTextXml.Tests;

[XmlRoot("record", Namespace = "urn:root")]
public partial class Record
{
    [XmlAttribute("id")] public int Id { get; set; }
    [XmlElement("label", Namespace = "urn:field")] public string? Label { get; set; }
    public int Count { get; set; }
    public int[] Numbers { get; set; } = [];
    public List<Child> Children { get; set; } = [];
    public IDictionary<string, Child> Map { get; set; } = new Dictionary<string, Child>(StringComparer.Ordinal);
    public IDictionary<string, string?> Strings { get; set; } = new Dictionary<string, string?>(StringComparer.Ordinal);
    [XmlIgnore] public string Secret { get; set; } = "hidden";
    public string? @event { get; set; }
    public int? Optional { get; set; }
    public byte[] Bytes { get; set; } = [];
}

public partial class Child
{
    public string Name { get; set; } = "";
    public Child? Next { get; set; }
}

public class InheritedBase
{
    [XmlIgnore] public virtual string Secret { get; set; } = "";
    [XmlElement("renamed", Namespace = "urn:inherited"), XmlRequired]
    public virtual int Value { get; set; }
}

public partial class InheritedRecord : InheritedBase
{
    public override string Secret { get; set; } = "";
    public override int Value { get; set; }
}

public partial class TextRecord { [XmlText] public string? Value { get; set; } }
public partial class NullableTextRecord { [XmlText] public int? Value { get; set; } }
public partial class RequiredRecord { [XmlRequired] public string? Value { get; set; } }

// Registration pulls Child transitively through list and dictionary properties.
[XmlSerializable(typeof(Record))]
[XmlSerializable(typeof(InheritedRecord))]
[XmlSerializable(typeof(TextRecord))]
[XmlSerializable(typeof(NullableTextRecord))]
[XmlSerializable(typeof(RequiredRecord))]
public partial class TestContext : XmlSerializerContext;
