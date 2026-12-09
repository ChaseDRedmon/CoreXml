using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public class FastGoldenAddress
{
    public string City { get; set; } = string.Empty;
    public string Street { get; set; } = string.Empty;
}

public class FastGoldenItem
{
    public int Sku { get; set; }
    public decimal Price { get; set; }
    public string Code { get; set; } = string.Empty;
}

public class FastGoldenOrder
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public decimal Total { get; set; }
    public int? NullableInt { get; set; }
    public string? NullableStr { get; set; }
    public decimal? NullableDec { get; set; }
    public List<string>? NullList { get; set; }
    public string[] Arr { get; set; } = Array.Empty<string>();
    public IEnumerable<string> EnumStrings { get; set; } = new List<string> { "e1", "e2" };
    public IList<int> ListInts { get; set; } = new List<int> { 3, 4 };
    public FastGoldenAddress? NullAddress { get; set; }
    public FastGoldenAddress Address { get; set; } = new();
    public List<FastGoldenItem> Items { get; set; } = new();
}

[XmlSerializable(typeof(FastGoldenOrder))]
public partial class FastGoldenContext : XmlSerializerContext;

public sealed class FastPathGoldenTests
{
    // Golden output for the fixed Order instance below, locked in so the generated fast path cannot silently drift.
    private const string Expected =
        "<FastGoldenOrder><Id>42</Id><Name>Order &amp; Co</Name><Total>19.99</Total>" +
        "<NullableInt xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />" +
        "<NullableStr xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />" +
        "<NullableDec>1.5</NullableDec>" +
        "<NullList xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />" +
        "<Arr><Item>a</Item><Item>b</Item></Arr>" +
        "<EnumStrings><Item>e1</Item><Item>e2</Item></EnumStrings>" +
        "<ListInts><Item>3</Item><Item>4</Item></ListInts>" +
        "<NullAddress xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />" +
        "<Address><City>Springfield</City><Street>Main St</Street></Address>" +
        "<Items><Item><Sku>1</Sku><Price>9.99</Price><Code>A</Code></Item></Items></FastGoldenOrder>";

    private static readonly XmlSerializerOptions Options = new();
    private static readonly FastGoldenContext Context = new();

    private static FastGoldenOrder CreateOrder() => new FastGoldenOrder
    {
        Id = 42,
        Name = "Order & Co",
        Total = 19.99m,
        NullableInt = null,
        NullableStr = null,
        NullableDec = 1.5m,
        NullList = null,
        Arr = new[] { "a", "b" },
        EnumStrings = new List<string> { "e1", "e2" },
        ListInts = new List<int> { 3, 4 },
        NullAddress = null,
        Address = new FastGoldenAddress { City = "Springfield", Street = "Main St" },
        Items = new() { new FastGoldenItem { Sku = 1, Price = 9.99m, Code = "A" } },
    };

    [Fact]
    public void Serialize_MatchesGoldenOutput()
    {
        byte[] fast = S.SerializeToUtf8Bytes(CreateOrder(), Context);
        Assert.Equal(Expected, Encoding.UTF8.GetString(fast));
    }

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
        var fast = S.Deserialize<FastGoldenOrder>(xml, Context)!;
        var reflection = S.Deserialize<FastGoldenOrder>(new MemoryStream(xml), Options)!;
        Assert.Equal(reflection.Id, fast.Id);
        Assert.Equal(reflection.Name, fast.Name);
        Assert.Equal(reflection.Total, fast.Total);
        Assert.Equal(reflection.NullableInt, fast.NullableInt);
        Assert.Equal(reflection.NullableStr, fast.NullableStr);
        Assert.Equal(reflection.NullableDec, fast.NullableDec);
        Assert.Equal(reflection.NullList == null, fast.NullList == null);
        Assert.True(reflection.Arr.SequenceEqual(fast.Arr));
        Assert.True(reflection.EnumStrings.SequenceEqual(fast.EnumStrings, StringComparer.Ordinal));
        Assert.True(reflection.ListInts.SequenceEqual(fast.ListInts));
        Assert.Equal(reflection.NullAddress == null, fast.NullAddress == null);
        Assert.Equal(reflection.Address.City, fast.Address.City);
        Assert.Equal(reflection.Items.Count, fast.Items.Count);
    }

    [Fact]
    public void RoundTrip_PreservesValues()
    {
        var order = CreateOrder();
        var back = S.Deserialize<FastGoldenOrder>(S.SerializeToUtf8Bytes(order, Context), Context)!;
        Assert.Equal(order.Id, back.Id);
        Assert.Equal(order.Name, back.Name);
        Assert.Equal(order.Total, back.Total);
        Assert.Equal(order.NullableInt, back.NullableInt);
        Assert.Equal(order.NullableStr, back.NullableStr);
        Assert.Equal(order.NullableDec, back.NullableDec);
        Assert.Null(back.NullList);
        Assert.True(back.Arr.SequenceEqual(order.Arr));
        Assert.True(back.EnumStrings.SequenceEqual(order.EnumStrings, StringComparer.Ordinal));
        Assert.True(back.ListInts.SequenceEqual(order.ListInts));
        Assert.Null(back.NullAddress);
        Assert.Equal(order.Address.City, back.Address.City);
        Assert.Equal(order.Items.Count, back.Items.Count);
        Assert.Equal(order.Items[0].Price, back.Items[0].Price);
    }
}
