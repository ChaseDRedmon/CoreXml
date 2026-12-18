using System.Globalization;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class HalfScalarTests
{
    [Theory]
    [InlineData(0x0000, "0")]
    [InlineData(0x8000, "-0")]
    [InlineData(0x2e66, "0.1")]
    [InlineData(0x3e00, "1.5")]
    [InlineData(0x3555, "0.3333")]
    [InlineData(0x0001, "6E-08")]
    [InlineData(0x0400, "6.104E-05")]
    [InlineData(0x7bff, "65500")]
    [InlineData(0xfbff, "-65500")]
    [InlineData(0x7c00, "INF")]
    [InlineData(0xfc00, "-INF")]
    [InlineData(0x7e00, "NaN")]
    public void Output_uses_native_Half_shortest_roundtrip_XML_lexicals(int bits, string text)
    {
        var value = BitConverter.UInt16BitsToHalf((ushort)bits);
        string xml = "<Half>" + text + "</Half>";
        Assert.Equal(xml, Serializer.Serialize(value));
        Assert.Equal(xml, Encoding.UTF8.GetString(Serializer.SerializeToUtf8Bytes(value)));
        var read = Serializer.Deserialize<Half>(xml);
        if (Half.IsNaN(value)) Assert.True(Half.IsNaN(read));
        else Assert.Equal((ushort)bits, BitConverter.HalfToUInt16Bits(read));
    }

    [Theory]
    [InlineData("1.0004882812500000001", 0x3c01)]
    [InlineData("1.0004882812499999999", 0x3c00)]
    [InlineData("1.00048828125", 0x3c00)]
    [InlineData("1.00146484375", 0x3c02)]
    [InlineData("-1.0004882812500000001", 0xbc01)]
    [InlineData("0.0000000298023223876953125001", 0x0001)]
    [InlineData("-0.0000000298023223876953125001", 0x8001)]
    [InlineData("0.0000000298023223876953124999", 0x0000)]
    [InlineData("0.0000000298023223876953125", 0x0000)]
    [InlineData("-0.0000000298023223876953125", 0x8000)]
    [InlineData("65519.999999999999999", 0x7bff)]
    [InlineData("65520", 0x7c00)]
    [InlineData("-65520", 0xfc00)]
    [InlineData("-65519.999999999999999", 0xfbff)]
    [InlineData("1E1000", 0x7c00)]
    [InlineData("-1E1000", 0xfc00)]
    [InlineData("-1E-1000", 0x8000)]
    [InlineData(" \t\r\n+1.5 \r\n", 0x3e00)]
    public void Input_rounds_the_original_decimal_directly_to_binary16(string text, int expectedBits)
    {
        var value = Serializer.Deserialize<Half>("<Half>" + text + "</Half>");
        Assert.Equal((ushort)expectedBits, BitConverter.HalfToUInt16Bits(value));
    }

    [Fact]
    public void All_65536_bit_patterns_roundtrip_except_unpromised_NaN_sign_and_payload()
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine() };
        int nan = 0, exact = 0;
        for (int bits = 0; bits <= ushort.MaxValue; bits++)
        {
            Half value = BitConverter.UInt16BitsToHalf((ushort)bits);
            Half read = Serializer.Deserialize<Half>(Serializer.Serialize(value, options), options);
            if (Half.IsNaN(value)) { Assert.True(Half.IsNaN(read)); nan++; }
            else { Assert.Equal((ushort)bits, BitConverter.HalfToUInt16Bits(read)); exact++; }
        }
        Assert.Equal(2046, nan);
        Assert.Equal(63490, exact);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Reflection_and_generated_nullable_members_share_attribute_element_and_text_codecs(bool generated)
    {
        var options = generated ? new HalfModelsContext().Options : new XmlSerializerOptions();
        const string xml = "<halves a=\"1.5\"><e>-INF</e></halves>";
        var model = new HalfEnvelope { Attribute = (Half)1.5, Element = Half.NegativeInfinity };
        Assert.Equal(xml, Serializer.Serialize(model, options));
        var read = Serializer.Deserialize<HalfEnvelope>(xml, options)!;
        Assert.Equal((Half)1.5, read.Attribute);
        Assert.Equal(Half.NegativeInfinity, read.Element);
        Assert.Equal("<text>-0</text>", Serializer.Serialize(new HalfTextModel { Value = BitConverter.UInt16BitsToHalf(0x8000) }, options));
        Assert.Equal((ushort)0x3c01, BitConverter.HalfToUInt16Bits(Serializer.Deserialize<HalfTextModel>("<text>1.0004882812500000001</text>", options)!.Value!.Value));
        Assert.Null(Serializer.Deserialize<HalfTextModel>("<text/>", options)!.Value);
        Assert.True(XElement.Parse(Serializer.Serialize(new HalfTextModel(), options)).IsEmpty);
        var nulls = XElement.Parse(Serializer.Serialize(new HalfEnvelope(), options));
        Assert.Null(nulls.Attribute("a"));
        Assert.Equal("true", (string?)nulls.Element("e")!.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance")));
        Assert.Null(Serializer.Deserialize<HalfEnvelope>("<halves/>", options)!.Element);
    }

    [Fact]
    public void Manual_metadata_and_runtime_roots_do_not_require_reflection_fallback()
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine() };
        var info = new XmlTypeInfo<HalfEnvelope>("halves", () => new(), [
            new XmlPropertyInfo("a", typeof(Half?), o => ((HalfEnvelope)o).Attribute,
                (o,v) => ((HalfEnvelope)o).Attribute = (Half?)v, XmlMemberKind.Attribute),
            new XmlPropertyInfo("e", typeof(Half?), o => ((HalfEnvelope)o).Element,
                (o,v) => ((HalfEnvelope)o).Element = (Half?)v)
        ]);
        const string wire = "<halves a=\"1.5\"><e>-INF</e></halves>";
        Assert.Equal(wire, Serializer.Serialize(new HalfEnvelope { Attribute = (Half)1.5, Element = Half.NegativeInfinity }, options, info));
        Assert.Equal(Half.NegativeInfinity, Serializer.Deserialize<HalfEnvelope>(wire, options, info)!.Element);
        var text = new XmlTypeInfo<HalfTextModel>("text", () => new(), [
            new XmlPropertyInfo("Value", typeof(Half?), o => ((HalfTextModel)o).Value,
                (o,v) => ((HalfTextModel)o).Value = (Half?)v, XmlMemberKind.Text)
        ]);
        Assert.Equal((Half)1.5, Serializer.Deserialize<HalfTextModel>("<text>1.5</text>", options, text)!.Value);
        var root = new XmlTypeInfo<Half>("h", null, [], "urn:half");
        Assert.Equal("<h xmlns=\"urn:half\">1.5</h>", Serializer.Serialize((Half)1.5, options, root));
        Assert.Equal((Half)1.5, Serializer.Deserialize("<h xmlns='urn:half'>1.5</h>", options, (XmlTypeInfo)root));
        Assert.Equal("<Half>1.5</Half>", Serializer.Serialize((Half)1.5, typeof(Half), options));
        Assert.Equal((Half)1.5, Serializer.Deserialize("<Half>1.5</Half>", typeof(Half), options));
    }

    [Fact]
    public void Collections_and_nil_share_the_scalar_engine()
    {
        const string nil = " xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'";
        var array = Serializer.Deserialize<Half?[]>("<Array><Item>1.0004882812500000001</Item><Item" + nil + "/></Array>")!;
        Assert.Equal((ushort)0x3c01, BitConverter.HalfToUInt16Bits(array[0]!.Value));
        Assert.Null(array[1]);
        var list = new List<Half?> { (Half)1.5, null };
        Assert.Equal(list, Serializer.Deserialize<List<Half?>>(Serializer.Serialize(list)));
        const string dictionary = "<Dictionary><Entry key=\"k\"><Value>-INF</Value></Entry></Dictionary>";
        Assert.Equal(dictionary, Serializer.Serialize(new Dictionary<string, Half>(StringComparer.Ordinal) { ["k"] = Half.NegativeInfinity }));
        Assert.Equal(Half.NegativeInfinity, Serializer.Deserialize<Dictionary<string, Half>>(dictionary)!["k"]);
        Assert.Null(Serializer.Deserialize<Half?>("<Half" + nil + "/>"));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Half>("<Half" + nil + "/>"));
    }

    [Theory]
    [InlineData("")] [InlineData(" \t\n")] [InlineData("1,000")] [InlineData("0x1")]
    [InlineData("1f")] [InlineData("1 2")] [InlineData("1e")] [InlineData("٣.0")]
    public void Malformed_lexicals_throw_FormatException(string text) =>
        Assert.Throws<FormatException>(() => Serializer.Deserialize<Half>("<Half>" + text + "</Half>"));

    [Fact]
    public void Invariant_culture_and_existing_reader_security_policies_remain_in_force()
    {
        var previous = CultureInfo.CurrentCulture;
        var hostile = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        hostile.NumberFormat.NumberDecimalSeparator = ",";
        hostile.NumberFormat.NegativeSign = "minus";
        try
        {
            CultureInfo.CurrentCulture = hostile;
            Assert.Equal((Half)(-1.5), Serializer.Deserialize<Half>("<Half>-1.5</Half>"));
            Assert.Equal("<Half>-1.5</Half>", Serializer.Serialize((Half)(-1.5)));
        }
        finally { CultureInfo.CurrentCulture = previous; }
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Half>("<!DOCTYPE Half [<!ENTITY n '1.5'>]><Half>&n;</Half>"));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Half>("<Half>1.5</Half>", new XmlSerializerOptions { MaxCharactersInDocument = 8 }));
    }

    [Fact]
    public void Exact_nullable_converter_wins_for_elements_only_and_nil_bypasses_it()
    {
        var converter = new NullableHalfConverter();
        var options = new XmlSerializerOptions();
        options.Converters.Add(converter);
        Assert.Equal("<Half>custom</Half>", Serializer.Serialize<Half?>((Half)1.5, options));
        Assert.Equal((Half)0.5, Serializer.Deserialize<Half?>("<Half>custom</Half>", options));
        Assert.Equal("<Half>1.5</Half>", Serializer.Serialize((Half)1.5, options));
        Assert.Equal("<halves a=\"1.5\"><e>custom</e></halves>", Serializer.Serialize(new HalfEnvelope { Attribute = (Half)1.5, Element = (Half)1.5 }, options));
        var read = Serializer.Deserialize<HalfEnvelope>("<halves a='1.5'><e>custom</e></halves>", options)!;
        Assert.Equal((Half)1.5, read.Attribute);
        Assert.Equal((Half)0.5, read.Element);
        Assert.Equal("<text>1.5</text>", Serializer.Serialize(new HalfTextModel { Value = (Half)1.5 }, options));
        Assert.Equal((Half)1.5, Serializer.Deserialize<HalfTextModel>("<text>1.5</text>", options)!.Value);
        Assert.Contains("nil=", Serializer.Serialize<Half?>(null, options));
        Assert.Null(Serializer.Deserialize<Half?>("<Half xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>", options));
        Assert.Equal(2, converter.Reads);
        Assert.Equal(2, converter.Writes);
    }

    private sealed class NullableHalfConverter : XmlConverter<Half?>
    {
        internal int Reads, Writes;
        public override Half? Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options)
        {
            Reads++;
            Assert.Equal("custom", reader.ReadElementContentAsString());
            return (Half)0.5;
        }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, Half? value, XmlSerializerOptions options)
        {
            Writes++;
            writer.WriteString("custom");
        }
    }
}

[XmlRoot("halves")]
public sealed class HalfEnvelope
{
    [XmlAttribute("a")] public Half? Attribute { get; set; }
    [XmlElement("e")] public Half? Element { get; set; }
}

[XmlRoot("text")]
public sealed class HalfTextModel
{
    [XmlText] public Half? Value { get; set; }
}

[XmlSerializable(typeof(HalfEnvelope))]
[XmlSerializable(typeof(HalfTextModel))]
public partial class HalfModelsContext : XmlSerializerContext;
