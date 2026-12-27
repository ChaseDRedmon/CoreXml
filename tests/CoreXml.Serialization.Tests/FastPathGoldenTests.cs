using System.Text;
using CoreXml;
using CoreXml.Serialization;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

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

    [Test]
    public void Serialize_MatchesGoldenOutput()
    {
        byte[] fast = S.SerializeToUtf8Bytes(CreateOrder(), Context);
        Encoding.UTF8.GetString(fast).ShouldBe(Expected);
    }

    [Test]
    public void Serialize_IsByteIdenticalToReflection()
    {
        var order = CreateOrder();
        byte[] fast = S.SerializeToUtf8Bytes(order, Context);
        byte[] reflection = S.SerializeToUtf8Bytes(order, Options);
        fast.ShouldBe(reflection);
    }

    [Test]
    public void Deserialize_MatchesReflection()
    {
        var order = CreateOrder();
        byte[] xml = S.SerializeToUtf8Bytes(order, Context);
        var fast = S.Deserialize<FastGoldenOrder>(xml, Context)!;
        var reflection = S.Deserialize<FastGoldenOrder>(new MemoryStream(xml), Options)!;
        fast.Id.ShouldBe(reflection.Id);
        fast.Name.ShouldBe(reflection.Name);
        fast.Total.ShouldBe(reflection.Total);
        fast.NullableInt.ShouldBe(reflection.NullableInt);
        fast.NullableStr.ShouldBe(reflection.NullableStr);
        fast.NullableDec.ShouldBe(reflection.NullableDec);
        (fast.NullList == null).ShouldBe(reflection.NullList == null);
        reflection.Arr.SequenceEqual(fast.Arr).ShouldBeTrue();
        reflection.EnumStrings.SequenceEqual(fast.EnumStrings, StringComparer.Ordinal).ShouldBeTrue();
        reflection.ListInts.SequenceEqual(fast.ListInts).ShouldBeTrue();
        (fast.NullAddress == null).ShouldBe(reflection.NullAddress == null);
        fast.Address.City.ShouldBe(reflection.Address.City);
        fast.Items.Count.ShouldBe(reflection.Items.Count);
    }

    [Test]
    public void RoundTrip_PreservesValues()
    {
        var order = CreateOrder();
        var back = S.Deserialize<FastGoldenOrder>(S.SerializeToUtf8Bytes(order, Context), Context)!;
        back.Id.ShouldBe(order.Id);
        back.Name.ShouldBe(order.Name);
        back.Total.ShouldBe(order.Total);
        back.NullableInt.ShouldBe(order.NullableInt);
        back.NullableStr.ShouldBe(order.NullableStr);
        back.NullableDec.ShouldBe(order.NullableDec);
        back.NullList.ShouldBeNull();
        back.Arr.SequenceEqual(order.Arr).ShouldBeTrue();
        back.EnumStrings.SequenceEqual(order.EnumStrings, StringComparer.Ordinal).ShouldBeTrue();
        back.ListInts.SequenceEqual(order.ListInts).ShouldBeTrue();
        back.NullAddress.ShouldBeNull();
        back.Address.City.ShouldBe(order.Address.City);
        back.Items.Count.ShouldBe(order.Items.Count);
        back.Items[0].Price.ShouldBe(order.Items[0].Price);
    }
}
