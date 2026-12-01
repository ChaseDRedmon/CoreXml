using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public class NsScalarModel
{
    [XmlElement("Value", Namespace = "http://example.com")] public string Value { get; set; } = "";
    [XmlElement("Other", Namespace = "http://example.com")] public string Other { get; set; } = "";
    [XmlElement("Plain")] public string Plain { get; set; } = "";
}

public class NsAddress
{
    [XmlElement("Street")] public string Street { get; set; } = "";
}

public class NsNestedModel
{
    [XmlElement("Name", Namespace = "http://example.com")] public string Name { get; set; } = "";
    [XmlElement("Address", Namespace = "http://example.com")] public NsAddress? Address { get; set; }
}

public class NsCollectionModel
{
    [XmlElement("Items", Namespace = "http://example.com")] public string[] Items { get; set; } = Array.Empty<string>();
    [XmlElement("Models", Namespace = "http://example.com")] public NsAddress[] Models { get; set; } = Array.Empty<NsAddress>();
}

public class NsAttrInner
{
    [XmlAttribute("A")] public string A { get; set; } = "";
    [XmlElement("B")] public string B { get; set; } = "";
}

public class NsAttrModel
{
    [XmlAttribute("RootAttr")] public string RootAttr { get; set; } = "";
    [XmlElement("Inner", Namespace = "http://example.com")] public NsAttrInner? Inner { get; set; }
}

[XmlSerializable(typeof(NsScalarModel))]
[XmlSerializable(typeof(NsNestedModel))]
[XmlSerializable(typeof(NsCollectionModel))]
[XmlSerializable(typeof(NsAttrModel))]
public partial class NsContext : XmlSerializerContext;

public sealed class FastPathNamespaceTests
{
    private static readonly XmlSerializerOptions Options = new();
    private static readonly NsContext Context = new();

    [Fact]
    public void Scalar_Serialize_IsByteIdenticalToReflection()
    {
        var m = new NsScalarModel { Value = "hello & <tag>", Other = "world", Plain = "plain" };
        Assert.Equal(S.SerializeToUtf8Bytes(m, Options), S.SerializeToUtf8Bytes(m, Context));
    }

    [Fact]
    public void Nested_Serialize_IsByteIdenticalToReflection()
    {
        var m = new NsNestedModel { Name = "n", Address = new NsAddress { Street = "s" } };
        Assert.Equal(S.SerializeToUtf8Bytes(m, Options), S.SerializeToUtf8Bytes(m, Context));
    }

    [Fact]
    public void Collection_Serialize_IsByteIdenticalToReflection()
    {
        var m = new NsCollectionModel
        {
            Items = new[] { "a", "b" },
            Models = new[] { new NsAddress { Street = "x" }, new NsAddress { Street = "y" } },
        };
        Assert.Equal(S.SerializeToUtf8Bytes(m, Options), S.SerializeToUtf8Bytes(m, Context));
    }

    [Fact]
    public void Attributes_Serialize_IsByteIdenticalToReflection()
    {
        var m = new NsAttrModel { RootAttr = "r", Inner = new NsAttrInner { A = "a", B = "b" } };
        Assert.Equal(S.SerializeToUtf8Bytes(m, Options), S.SerializeToUtf8Bytes(m, Context));
    }

    [Fact]
    public void Scalar_Deserialize_MatchesReflection()
    {
        var m = new NsScalarModel { Value = "v1", Other = "o1", Plain = "p1" };
        var xml = S.SerializeToUtf8Bytes(m, Context);
        var fast = S.Deserialize<NsScalarModel>(xml, Context)!;
        var reflection = S.Deserialize<NsScalarModel>(new MemoryStream(xml), Options)!;
        Assert.Equal(reflection.Value, fast.Value);
        Assert.Equal(reflection.Other, fast.Other);
        Assert.Equal(reflection.Plain, fast.Plain);
    }

    [Fact]
    public void Nested_Deserialize_MatchesReflection()
    {
        var m = new NsNestedModel { Name = "n", Address = new NsAddress { Street = "s" } };
        var xml = S.SerializeToUtf8Bytes(m, Context);
        var fast = S.Deserialize<NsNestedModel>(xml, Context)!;
        var reflection = S.Deserialize<NsNestedModel>(new MemoryStream(xml), Options)!;
        Assert.Equal(reflection.Name, fast.Name);
        Assert.Equal(reflection.Address?.Street, fast.Address?.Street);
    }

    [Fact]
    public void Collection_Deserialize_MatchesReflection()
    {
        var m = new NsCollectionModel
        {
            Items = new[] { "a", "b" },
            Models = new[] { new NsAddress { Street = "x" }, new NsAddress { Street = "y" } },
        };
        var xml = S.SerializeToUtf8Bytes(m, Context);
        var fast = S.Deserialize<NsCollectionModel>(xml, Context)!;
        var reflection = S.Deserialize<NsCollectionModel>(new MemoryStream(xml), Options)!;
        Assert.Equal(reflection.Items, fast.Items);
        Assert.Equal(reflection.Models.Length, fast.Models.Length);
        for (int i = 0; i < reflection.Models.Length; i++)
            Assert.Equal(reflection.Models[i].Street, fast.Models[i].Street);
    }

    [Fact]
    public void Attributes_Deserialize_MatchesReflection()
    {
        var m = new NsAttrModel { RootAttr = "r", Inner = new NsAttrInner { A = "a", B = "b" } };
        var xml = S.SerializeToUtf8Bytes(m, Context);
        var fast = S.Deserialize<NsAttrModel>(xml, Context)!;
        var reflection = S.Deserialize<NsAttrModel>(new MemoryStream(xml), Options)!;
        Assert.Equal(reflection.RootAttr, fast.RootAttr);
        Assert.Equal(reflection.Inner?.A, fast.Inner?.A);
        Assert.Equal(reflection.Inner?.B, fast.Inner?.B);
    }

    [Fact]
    public void RoundTrip_PreservesValues()
    {
        var m = new NsCollectionModel
        {
            Items = new[] { "a", "b" },
            Models = new[] { new NsAddress { Street = "x" }, new NsAddress { Street = "y" } },
        };
        var back = S.Deserialize<NsCollectionModel>(S.SerializeToUtf8Bytes(m, Context), Context)!;
        Assert.Equal(m.Items, back.Items);
        Assert.Equal(m.Models[0].Street, back.Models[0].Street);
        Assert.Equal(m.Models[1].Street, back.Models[1].Street);
    }
}
