using System.Text;
using CoreXml;
using CoreXml.Serialization;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public class FastPathIndentedAddress
{
    public string City { get; set; } = string.Empty;
    public string Street { get; set; } = string.Empty;
}

public class FastPathIndentedItem
{
    public string Code { get; set; } = string.Empty;
    public double Amount { get; set; }
}

public class FastPathIndentedOrder
{
    public string Name { get; set; } = string.Empty;
    public int Id { get; set; }
    public FastPathIndentedAddress Address { get; set; } = new();
    public string[] Arr { get; set; } = Array.Empty<string>();
    public List<FastPathIndentedItem> Items { get; set; } = new();
}

[XmlSerializable(typeof(FastPathIndentedOrder))]
public partial class FastPathIndentedContext : XmlSerializerContext;

// The one-pass fast path honors WriteIndented: for every option combination the generated output is
// byte-identical to the reflection path, and the fast path stays active (no reflection fallback).
public sealed class FastPathWriteIndentedTests
{
    private static FastPathIndentedOrder CreateOrder() => new FastPathIndentedOrder
    {
        Name = "Order & Co",
        Id = 42,
        Address = new FastPathIndentedAddress { City = "Springfield", Street = "Main St" },
        Arr = new[] { "a", "b" },
        Items = new() { new FastPathIndentedItem { Code = "A", Amount = 1.5 } },
    };
    [TestCase(true)]
    [TestCase(false)]
    public void Serialize_IsByteIdenticalToReflection(bool writeIndented)
    {
        var options = new XmlSerializerOptions { WriteIndented = writeIndented };
        var order = CreateOrder();
        byte[] fast = S.SerializeToUtf8Bytes(order, new FastPathIndentedContext(options));
        byte[] reflection = S.SerializeToUtf8Bytes(order, new XmlSerializerOptions { WriteIndented = writeIndented });
        Encoding.UTF8.GetString(fast).ShouldBe(Encoding.UTF8.GetString(reflection));
    }

    [Test]
    public void Serialize_Indented_MatchesReflection()
    {
        var options = new XmlSerializerOptions { WriteIndented = true };
        var order = CreateOrder();
        byte[] fast = S.SerializeToUtf8Bytes(order, new FastPathIndentedContext(options));
        byte[] reflection = S.SerializeToUtf8Bytes(order, new XmlSerializerOptions { WriteIndented = true });
        fast.ShouldBe(reflection);
        // The indented form must actually contain indentation.
        Encoding.UTF8.GetString(fast).ShouldContain("\n",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Serialize_DefaultContext_Indented()
    {
        // Default options are compact (WriteIndented = false); both paths must still match.
        var order = CreateOrder();
        byte[] fast = S.SerializeToUtf8Bytes(order, new FastPathIndentedContext());
        byte[] reflection = S.SerializeToUtf8Bytes(order, new XmlSerializerOptions());
        fast.ShouldBe(reflection);
    }

    [Test]
    public void FastPath_RemainsActive_WhenWriteIndented()
    {
        var options = new XmlSerializerOptions { WriteIndented = true };
        var context = new FastPathIndentedContext(options);
        var order = CreateOrder();
        // If the fast path is active, TrySerialize returns true (no reflection fallback).
        context.TrySerialize(typeof(FastPathIndentedOrder), order, out byte[]? bytes).ShouldBeTrue();
        bytes.ShouldNotBeNull();
    }

    [Test]
    public void RoundTrip_IndentedPreservesValues()
    {
        var options = new XmlSerializerOptions { WriteIndented = true };
        var order = CreateOrder();
        var back = S.Deserialize<FastPathIndentedOrder>(S.SerializeToUtf8Bytes(order, new FastPathIndentedContext(options)), new FastPathIndentedContext(new XmlSerializerOptions { WriteIndented = true }))!;
        back.Name.ShouldBe(order.Name);
        back.Id.ShouldBe(order.Id);
        back.Address.City.ShouldBe(order.Address.City);
        back.Arr.SequenceEqual(order.Arr).ShouldBeTrue();
        back.Items.Count.ShouldBe(order.Items.Count);
        back.Items[0].Amount.ShouldBe(order.Items[0].Amount);
    }
}
