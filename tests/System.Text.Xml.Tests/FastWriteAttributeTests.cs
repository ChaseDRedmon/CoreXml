using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml.Linq;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class PrimitiveAttributes
{
    [XmlAttribute("Enabled")] public bool Enabled { get; set; }
    [XmlAttribute("Octet")] public byte Octet { get; set; }
    [XmlAttribute("Signed")] public sbyte Signed { get; set; }
    [XmlAttribute("Small")] public short Small { get; set; }
    [XmlAttribute("ShortCode")] public ushort ShortCode { get; set; }
    [XmlAttribute("Id")] public int Id { get; set; }
    [XmlAttribute("Code")] public uint Code { get; set; }
    [XmlAttribute("Index")] public long Index { get; set; }
    [XmlAttribute("Limit")] public ulong Limit { get; set; }
    [XmlAttribute("Single")] public float Single { get; set; }
    [XmlAttribute("Double")] public double Double { get; set; }
    [XmlAttribute("Amount")] public decimal Amount { get; set; }
    [XmlAttribute("Identifier")] public Guid Identifier { get; set; }
    [XmlAttribute("Instant")] public DateTime Instant { get; set; }
    [XmlAttribute("Offset")] public DateTimeOffset Offset { get; set; }
    [XmlAttribute("Duration")] public TimeSpan Duration { get; set; }
    [XmlAttribute("Optional")] public decimal? Optional { get; set; }
}

[XmlSerializable(typeof(PrimitiveAttributes))]
public partial class AttributeWriteContext : XmlSerializerContext;

public sealed class FastWriteAttributeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Scalar_attributes_keep_their_wire_lexemes_and_default_policy(bool generated)
    {
        var options = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault };
        if (generated)
            options.TypeInfoResolver = AttributeWriteContext.Default;

        var model = new PrimitiveAttributes
        {
            Enabled = true,
            Octet = 255,
            Signed = -128,
            Small = -32768,
            ShortCode = 65535,
            Id = -12,
            Code = uint.MaxValue,
            Index = long.MinValue,
            Limit = ulong.MaxValue,
            Single = float.NegativeInfinity,
            Double = double.PositiveInfinity,
            Amount = 123.450m,
            Identifier = new Guid("10101010-beef-abcd-baba-444433332222"),
            Instant = new DateTime(2026, 1, 2, 8, 0, 0, DateTimeKind.Utc),
            Offset = new DateTimeOffset(2026, 1, 2, 8, 0, 0, TimeSpan.FromHours(-5)),
            Duration = TimeSpan.FromSeconds(3),
        };
        using var stream = new MemoryStream();
        await XmlSerializer.SerializeAsync(stream, model, options);
        XElement element = XElement.Parse(Encoding.UTF8.GetString(stream.ToArray()));
        Assert.Equal(16, element.Attributes().Count());
        Assert.Equal("true", (string?)element.Attribute("Enabled"));
        Assert.Equal("255", (string?)element.Attribute("Octet"));
        Assert.Equal("-128", (string?)element.Attribute("Signed"));
        Assert.Equal("-32768", (string?)element.Attribute("Small"));
        Assert.Equal("65535", (string?)element.Attribute("ShortCode"));
        Assert.Equal("-12", (string?)element.Attribute("Id"));
        Assert.Equal("4294967295", (string?)element.Attribute("Code"));
        Assert.Equal("-9223372036854775808", (string?)element.Attribute("Index"));
        Assert.Equal("18446744073709551615", (string?)element.Attribute("Limit"));
        Assert.Equal("-INF", (string?)element.Attribute("Single"));
        Assert.Equal("INF", (string?)element.Attribute("Double"));
        Assert.Equal("123.450", (string?)element.Attribute("Amount"));
        Assert.Equal("10101010-beef-abcd-baba-444433332222", (string?)element.Attribute("Identifier"));
        Assert.Equal("2026-01-02T08:00:00Z", (string?)element.Attribute("Instant"));
        Assert.Equal("2026-01-02T08:00:00-05:00", (string?)element.Attribute("Offset"));
        Assert.Equal("PT3S", (string?)element.Attribute("Duration"));

        using var defaults = new MemoryStream();
        await XmlSerializer.SerializeAsync(defaults, new PrimitiveAttributes { Optional = 0m }, options);
        XAttribute optional = Assert.Single(XElement.Parse(Encoding.UTF8.GetString(defaults.ToArray())).Attributes());
        Assert.Equal("Optional", optional.Name.LocalName);
        Assert.Equal("0", optional.Value);
    }

    [Fact]
    public async Task Handwritten_computations_and_multicast_getters_still_run_once()
    {
        int calls = 0;
        Func<object, object?> getter = _ => { calls++; return null; };
        getter += static o => ((PrimitiveAttributes)o).Amount;
        var info = new XmlTypeInfo<PrimitiveAttributes>("manual", static () => new(), [
            new XmlPropertyInfo("computed", typeof(decimal), static o => ((PrimitiveAttributes)o).Amount + 1m,
                null, XmlMemberKind.Attribute),
            new XmlPropertyInfo("raw", typeof(decimal), getter, null, XmlMemberKind.Attribute)
        ]);
        using var stream = new MemoryStream();
        await XmlSerializer.SerializeAsync(stream, new PrimitiveAttributes { Amount = 2m }, new XmlSerializerOptions(), info);
        XElement element = XElement.Parse(Encoding.UTF8.GetString(stream.ToArray()));
        Assert.Equal(1, calls);
        Assert.Equal("3", (string?)element.Attribute("computed"));
        Assert.Equal("2", (string?)element.Attribute("raw"));
    }
}
