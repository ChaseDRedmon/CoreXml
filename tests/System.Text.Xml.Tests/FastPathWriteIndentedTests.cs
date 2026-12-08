using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Serialize_IsByteIdenticalToReflection(bool writeIndented)
    {
        var options = new XmlSerializerOptions { WriteIndented = writeIndented };
        var order = CreateOrder();
        byte[] fast = S.SerializeToUtf8Bytes(order, new FastPathIndentedContext(options));
        byte[] reflection = S.SerializeToUtf8Bytes(order, new XmlSerializerOptions { WriteIndented = writeIndented });
        Assert.Equal(Encoding.UTF8.GetString(reflection), Encoding.UTF8.GetString(fast));
    }

    [Fact]
    public void Serialize_Indented_MatchesReflection()
    {
        var options = new XmlSerializerOptions { WriteIndented = true };
        var order = CreateOrder();
        byte[] fast = S.SerializeToUtf8Bytes(order, new FastPathIndentedContext(options));
        byte[] reflection = S.SerializeToUtf8Bytes(order, new XmlSerializerOptions { WriteIndented = true });
        Assert.Equal(reflection, fast);
        // The indented form must actually contain indentation.
        Assert.Contains("\n", Encoding.UTF8.GetString(fast));
    }

    [Fact]
    public void Serialize_DefaultContext_Indented()
    {
        // The default context options are WriteIndented = true; the fast path must honor them.
        var order = CreateOrder();
        byte[] fast = S.SerializeToUtf8Bytes(order, new FastPathIndentedContext());
        byte[] reflection = S.SerializeToUtf8Bytes(order, new XmlSerializerOptions());
        Assert.Equal(reflection, fast);
    }

    [Fact]
    public void FastPath_RemainsActive_WhenWriteIndented()
    {
        var options = new XmlSerializerOptions { WriteIndented = true };
        var context = new FastPathIndentedContext(options);
        var order = CreateOrder();
        // If the fast path is active, TrySerialize returns true (no reflection fallback).
        Assert.True(context.TrySerialize(typeof(FastPathIndentedOrder), order, out byte[]? bytes));
        Assert.NotNull(bytes);
    }

    [Fact]
    public void RoundTrip_IndentedPreservesValues()
    {
        var options = new XmlSerializerOptions { WriteIndented = true };
        var order = CreateOrder();
        var back = S.Deserialize<FastPathIndentedOrder>(S.SerializeToUtf8Bytes(order, new FastPathIndentedContext(options)), new FastPathIndentedContext(new XmlSerializerOptions { WriteIndented = true }))!;
        Assert.Equal(order.Name, back.Name);
        Assert.Equal(order.Id, back.Id);
        Assert.Equal(order.Address.City, back.Address.City);
        Assert.True(back.Arr.SequenceEqual(order.Arr));
        Assert.Equal(order.Items.Count, back.Items.Count);
        Assert.Equal(order.Items[0].Amount, back.Items[0].Amount);
    }
}
