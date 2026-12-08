using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public class AttrItem
{
    [XmlAttribute("Id")] public string Id { get; set; } = string.Empty;
    [XmlAttribute("Count")] public int Count { get; set; }
    public string Name { get; set; } = string.Empty;
}

public class AttrOrder
{
    [XmlAttribute("Code")] public string Code { get; set; } = string.Empty;
    [XmlAttribute("OptionalCode")] public string? OptionalCode { get; set; }
    public int Quantity { get; set; }
    public AttrItem? Item { get; set; }
    public List<AttrItem> Items { get; set; } = new();
}

[XmlSerializable(typeof(AttrOrder))]
public partial class AttrContext : XmlSerializerContext;

public sealed class FastPathAttributeTests
{
    private static readonly XmlSerializerOptions Options = new();
    private static readonly AttrContext Context = new();

    private static AttrOrder CreateOrder() => new AttrOrder
    {
        Code = "ORD & 1",
        OptionalCode = null,
        Quantity = 5,
        Item = new AttrItem { Id = "a<b", Count = 3, Name = "W & D" },
        Items =
        {
            new AttrItem { Id = "i1", Count = 1, Name = "A" },
            new AttrItem { Id = "i2", Count = 2, Name = "B" },
        },
    };

    [Fact]
    public void Serialize_IsByteIdenticalToReflection()
    {
        var order = CreateOrder();
        byte[] fast = S.SerializeToUtf8Bytes(order, Context);
        byte[] reflection = S.SerializeToUtf8Bytes(order, Options);
        Assert.Equal(reflection, fast);
    }

    [Fact]
    public void Deserialize_MatchesReflection()
    {
        var order = CreateOrder();
        byte[] xml = S.SerializeToUtf8Bytes(order, Context);
        var fast = S.Deserialize<AttrOrder>(xml, Context)!;
        var reflection = S.Deserialize<AttrOrder>(new MemoryStream(xml), Options)!;
        Assert.Equal(reflection.Code, fast.Code);
        Assert.Equal(reflection.OptionalCode, fast.OptionalCode);
        Assert.Equal(reflection.Quantity, fast.Quantity);
        Assert.Equal(reflection.Item?.Id, fast.Item?.Id);
        Assert.Equal(reflection.Item?.Count, fast.Item?.Count);
        Assert.Equal(reflection.Item?.Name, fast.Item?.Name);
        Assert.Equal(reflection.Items.Count, fast.Items.Count);
        for (int i = 0; i < reflection.Items.Count; i++)
        {
            Assert.Equal(reflection.Items[i].Id, fast.Items[i].Id);
            Assert.Equal(reflection.Items[i].Count, fast.Items[i].Count);
            Assert.Equal(reflection.Items[i].Name, fast.Items[i].Name);
        }
    }

    [Fact]
    public void RoundTrip_PreservesValues()
    {
        var order = CreateOrder();
        var back = S.Deserialize<AttrOrder>(S.SerializeToUtf8Bytes(order, Context), Context)!;
        Assert.Equal(order.Code, back.Code);
        Assert.Null(back.OptionalCode);
        Assert.Equal(order.Quantity, back.Quantity);
        Assert.Equal(order.Item!.Id, back.Item!.Id);
        Assert.Equal(order.Item.Count, back.Item!.Count);
        Assert.Equal(order.Item.Name, back.Item!.Name);
        Assert.Equal(order.Items.Count, back.Items.Count);
        for (int i = 0; i < order.Items.Count; i++)
        {
            Assert.Equal(order.Items[i].Id, back.Items[i].Id);
            Assert.Equal(order.Items[i].Count, back.Items[i].Count);
            Assert.Equal(order.Items[i].Name, back.Items[i].Name);
        }
    }

    [Fact]
    public void DispatchAssertions_SupportedModelsUseFastPath()
    {
        var item = new AttrItem { Id = "i", Count = 1, Name = "n" };
        Assert.True(Context.TrySerialize(typeof(AttrItem), item, out var sb));
        Assert.True(Context.TryDeserialize(typeof(AttrItem), sb!, out var v));
        var back = (AttrItem)v!;
        Assert.Equal(item.Id, back.Id);
        Assert.Equal(item.Count, back.Count);
        Assert.Equal(item.Name, back.Name);
    }
}
