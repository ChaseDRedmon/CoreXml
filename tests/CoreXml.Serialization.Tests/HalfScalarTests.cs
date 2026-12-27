using System.Globalization;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class HalfScalarTests
{
    [TestCase(0x0000,"0")]
    [TestCase(0x8000,"-0")]
    [TestCase(0x2e66,"0.1")]
    [TestCase(0x3e00,"1.5")]
    [TestCase(0x3555,"0.3333")]
    [TestCase(0x0001,"6E-08")]
    [TestCase(0x0400,"6.104E-05")]
    [TestCase(0x7bff,"65500")]
    [TestCase(0xfbff,"-65500")]
    [TestCase(0x7c00,"INF")]
    [TestCase(0xfc00,"-INF")]
    [TestCase(0x7e00,"NaN")]
    public void Output_uses_native_Half_shortest_roundtrip_XML_lexicals(int bits, string text)
    {
        var value = BitConverter.UInt16BitsToHalf((ushort)bits);
        string xml = "<Half>" + text + "</Half>";
        Serializer.Serialize(value).ShouldBe(xml);
        Encoding.UTF8.GetString(Serializer.SerializeToUtf8Bytes(value)).ShouldBe(xml);
        var read = Serializer.Deserialize<Half>(xml);
        if (Half.IsNaN(value)) Half.IsNaN(read).ShouldBeTrue();
        else BitConverter.HalfToUInt16Bits(read).ShouldBe((ushort)bits);
    }
    [TestCase("1.0004882812500000001",0x3c01)]
    [TestCase("1.0004882812499999999",0x3c00)]
    [TestCase("1.00048828125",0x3c00)]
    [TestCase("1.00146484375",0x3c02)]
    [TestCase("-1.0004882812500000001",0xbc01)]
    [TestCase("0.0000000298023223876953125001",0x0001)]
    [TestCase("-0.0000000298023223876953125001",0x8001)]
    [TestCase("0.0000000298023223876953124999",0x0000)]
    [TestCase("0.0000000298023223876953125",0x0000)]
    [TestCase("-0.0000000298023223876953125",0x8000)]
    [TestCase("65519.999999999999999",0x7bff)]
    [TestCase("65520",0x7c00)]
    [TestCase("-65520",0xfc00)]
    [TestCase("-65519.999999999999999",0xfbff)]
    [TestCase("1E1000",0x7c00)]
    [TestCase("-1E1000",0xfc00)]
    [TestCase("-1E-1000",0x8000)]
    [TestCase(" \t\r\n+1.5 \r\n",0x3e00)]
    public void Input_rounds_the_original_decimal_directly_to_binary16(string text, int expectedBits)
    {
        var value = Serializer.Deserialize<Half>("<Half>" + text + "</Half>");
        BitConverter.HalfToUInt16Bits(value).ShouldBe((ushort)expectedBits);
    }

    [Test]
    public void All_65536_bit_patterns_roundtrip_except_unpromised_NaN_sign_and_payload()
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine() };
        int nan = 0, exact = 0;
        for (int bits = 0; bits <= ushort.MaxValue; bits++)
        {
            Half value = BitConverter.UInt16BitsToHalf((ushort)bits);
            Half read = Serializer.Deserialize<Half>(Serializer.Serialize(value, options), options);
            if (Half.IsNaN(value)) { Half.IsNaN(read).ShouldBeTrue(); nan++; }
            else { BitConverter.HalfToUInt16Bits(read).ShouldBe((ushort)bits); exact++; }
        }
        nan.ShouldBe(2046);
        exact.ShouldBe(63490);
    }
    [TestCase(false)] [TestCase(true)]
    public void Reflection_and_generated_nullable_members_share_attribute_element_and_text_codecs(bool generated)
    {
        var options = generated ? new HalfModelsContext().Options : new XmlSerializerOptions();
        const string xml = "<halves a=\"1.5\"><e>-INF</e></halves>";
        var model = new HalfEnvelope { Attribute = (Half)1.5, Element = Half.NegativeInfinity };
        Serializer.Serialize(model, options).ShouldBe(xml);
        var read = Serializer.Deserialize<HalfEnvelope>(xml, options)!;
        read.Attribute.ShouldBe((Half)1.5);
        read.Element.ShouldBe(Half.NegativeInfinity);
        Serializer.Serialize(new HalfTextModel { Value = BitConverter.UInt16BitsToHalf(0x8000) }, options).ShouldBe("<text>-0</text>");
        BitConverter.HalfToUInt16Bits(Serializer.Deserialize<HalfTextModel>("<text>1.0004882812500000001</text>", options)!.Value!.Value).ShouldBe((ushort)0x3c01);
        Serializer.Deserialize<HalfTextModel>("<text/>", options)!.Value.ShouldBeNull();
        XElement.Parse(Serializer.Serialize(new HalfTextModel(), options)).IsEmpty.ShouldBeTrue();
        var nulls = XElement.Parse(Serializer.Serialize(new HalfEnvelope(), options));
        nulls.Attribute("a").ShouldBeNull();
        ((string?)nulls.Element("e")!.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance"))).ShouldBe("true");
        Serializer.Deserialize<HalfEnvelope>("<halves/>", options)!.Element.ShouldBeNull();
    }

    [Test]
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
        Serializer.Serialize(new HalfEnvelope { Attribute = (Half)1.5, Element = Half.NegativeInfinity }, options, info).ShouldBe(wire);
        Serializer.Deserialize<HalfEnvelope>(wire, options, info)!.Element.ShouldBe(Half.NegativeInfinity);
        var text = new XmlTypeInfo<HalfTextModel>("text", () => new(), [
            new XmlPropertyInfo("Value", typeof(Half?), o => ((HalfTextModel)o).Value,
                (o,v) => ((HalfTextModel)o).Value = (Half?)v, XmlMemberKind.Text)
        ]);
        Serializer.Deserialize<HalfTextModel>("<text>1.5</text>", options, text)!.Value.ShouldBe((Half)1.5);
        var root = new XmlTypeInfo<Half>("h", null, [], "urn:half");
        Serializer.Serialize((Half)1.5, options, root).ShouldBe("<h xmlns=\"urn:half\">1.5</h>");
        Serializer.Deserialize("<h xmlns='urn:half'>1.5</h>", options, (XmlTypeInfo)root).ShouldBe((Half)1.5);
        Serializer.Serialize((Half)1.5, typeof(Half), options).ShouldBe("<Half>1.5</Half>");
        Serializer.Deserialize("<Half>1.5</Half>", typeof(Half), options).ShouldBe((Half)1.5);
    }

    [Test]
    public void Collections_and_nil_share_the_scalar_engine()
    {
        const string nil = " xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'";
        var array = Serializer.Deserialize<Half?[]>("<Array><Item>1.0004882812500000001</Item><Item" + nil + "/></Array>")!;
        BitConverter.HalfToUInt16Bits(array[0]!.Value).ShouldBe((ushort)0x3c01);
        array[1].ShouldBeNull();
        var list = new List<Half?> { (Half)1.5, null };
        Serializer.Deserialize<List<Half?>>(Serializer.Serialize(list)).ShouldBe(list);
        const string dictionary = "<Dictionary><Entry key=\"k\"><Value>-INF</Value></Entry></Dictionary>";
        Serializer.Serialize(new Dictionary<string, Half>(StringComparer.Ordinal) { ["k"] = Half.NegativeInfinity }).ShouldBe(dictionary);
        Serializer.Deserialize<Dictionary<string, Half>>(dictionary)!["k"].ShouldBe(Half.NegativeInfinity);
        Serializer.Deserialize<Half?>("<Half" + nil + "/>").ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Half>("<Half" + nil + "/>"));
    }
    [TestCase("")] [TestCase(" \t\n")] [TestCase("1,000")] [TestCase("0x1")]
    [TestCase("1f")] [TestCase("1 2")] [TestCase("1e")] [TestCase("٣.0")]
    public void Malformed_lexicals_throw_FormatException(string text) =>
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<Half>("<Half>" + text + "</Half>"));

    [Test]
    public void Invariant_culture_and_existing_reader_security_policies_remain_in_force()
    {
        var previous = CultureInfo.CurrentCulture;
        var hostile = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        hostile.NumberFormat.NumberDecimalSeparator = ",";
        hostile.NumberFormat.NegativeSign = "minus";
        try
        {
            CultureInfo.CurrentCulture = hostile;
            Serializer.Deserialize<Half>("<Half>-1.5</Half>").ShouldBe((Half)(-1.5));
            Serializer.Serialize((Half)(-1.5)).ShouldBe("<Half>-1.5</Half>");
        }
        finally { CultureInfo.CurrentCulture = previous; }
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Half>("<!DOCTYPE Half [<!ENTITY n '1.5'>]><Half>&n;</Half>"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Half>("<Half>1.5</Half>", new XmlSerializerOptions { MaxCharactersInDocument = 8 }));
    }

    [Test]
    public void Exact_nullable_converter_wins_for_elements_only_and_nil_bypasses_it()
    {
        var converter = new NullableHalfConverter();
        var options = new XmlSerializerOptions();
        options.Converters.Add(converter);
        Serializer.Serialize<Half?>((Half)1.5, options).ShouldBe("<Half>custom</Half>");
        Serializer.Deserialize<Half?>("<Half>custom</Half>", options).ShouldBe((Half)0.5);
        Serializer.Serialize((Half)1.5, options).ShouldBe("<Half>1.5</Half>");
        Serializer.Serialize(new HalfEnvelope { Attribute = (Half)1.5, Element = (Half)1.5 }, options).ShouldBe("<halves a=\"1.5\"><e>custom</e></halves>");
        var read = Serializer.Deserialize<HalfEnvelope>("<halves a='1.5'><e>custom</e></halves>", options)!;
        read.Attribute.ShouldBe((Half)1.5);
        read.Element.ShouldBe((Half)0.5);
        Serializer.Serialize(new HalfTextModel { Value = (Half)1.5 }, options).ShouldBe("<text>1.5</text>");
        Serializer.Deserialize<HalfTextModel>("<text>1.5</text>", options)!.Value.ShouldBe((Half)1.5);
        Serializer.Serialize<Half?>(null, options).ShouldContain("nil=",Shouldly.Case.Sensitive);
        Serializer.Deserialize<Half?>("<Half xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>", options).ShouldBeNull();
        converter.Reads.ShouldBe(2);
        converter.Writes.ShouldBe(2);
    }

    private sealed class NullableHalfConverter : XmlConverter<Half?>
    {
        internal int Reads, Writes;
        public override Half? Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options)
        {
            Reads++;
            reader.ReadElementContentAsString().ShouldBe("custom");
            return (Half)0.5;
        }
        public override void Write(global::CoreXml.CoreXmlWriter writer, Half? value, XmlSerializerOptions options)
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
