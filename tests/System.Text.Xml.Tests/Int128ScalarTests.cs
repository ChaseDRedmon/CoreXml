using System.Globalization;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class Int128ScalarTests
{
    private const string Minimum = "-170141183460469231731687303715884105728";
    private const string Maximum = "170141183460469231731687303715884105727";
    private const string UnsignedMaximum = "340282366920938463463374607431768211455";
    private const string Wire = "<wide u=\"" + UnsignedMaximum + "\"><value>" + Minimum + "</value></wide>";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reflection_and_generated_members_share_literal_element_attribute_and_text_contracts(bool generated)
    {
        var options = generated ? new XmlSerializerOptions { TypeInfoResolver = new WideIntegerContext() } : new XmlSerializerOptions();
        var value = new WideIntegerModel { Unsigned = UInt128.MaxValue, Signed = Int128.MinValue };
        Assert.Equal(Wire, Serializer.Serialize(value, options));
        var read = Serializer.Deserialize<WideIntegerModel>(Wire, options)!;
        Assert.Equal(Int128.MinValue, read.Signed);
        Assert.Equal(UInt128.MaxValue, read.Unsigned);
        Assert.Equal("<text>" + Maximum + "</text>", Serializer.Serialize(new WideIntegerText { Value = Int128.MaxValue }, options));
        Assert.Equal(Int128.MaxValue, Serializer.Deserialize<WideIntegerText>("<text>" + Maximum + "</text>", options)!.Value);
        Assert.Null(Serializer.Deserialize<WideIntegerText>("<text/>", options)!.Value);
        var nil = Serializer.Serialize(new WideIntegerModel(), options);
        Assert.Null(Serializer.Deserialize<WideIntegerModel>(nil, options)!.Signed);
    }

    [Fact]
    public void Manual_metadata_uses_the_same_scalar_paths_without_resolver_fallback()
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine() };
        var info = new XmlTypeInfo<WideIntegerModel>("wide", () => new(), [
            new XmlPropertyInfo("u", typeof(UInt128), o => ((WideIntegerModel)o).Unsigned,
                (o,v) => ((WideIntegerModel)o).Unsigned = (UInt128)v!, XmlMemberKind.Attribute),
            new XmlPropertyInfo("value", typeof(Int128?), o => ((WideIntegerModel)o).Signed,
                (o,v) => ((WideIntegerModel)o).Signed = (Int128?)v)
        ]);
        Assert.Equal(Wire, Serializer.Serialize(new WideIntegerModel { Unsigned = UInt128.MaxValue, Signed = Int128.MinValue }, options, info));
        Assert.Equal(Int128.MinValue, Serializer.Deserialize<WideIntegerModel>(Wire, options, info)!.Signed);
        var textInfo = new XmlTypeInfo<WideIntegerText>("text", () => new(), [
            new XmlPropertyInfo("Value", typeof(Int128?), o => ((WideIntegerText)o).Value,
                (o,v) => ((WideIntegerText)o).Value = (Int128?)v, XmlMemberKind.Text)
        ]);
        Assert.Equal("<text>" + Maximum + "</text>", Serializer.Serialize(new WideIntegerText { Value = Int128.MaxValue }, options, textInfo));
        Assert.Equal(Int128.MinValue, Serializer.Deserialize<WideIntegerText>("<text>" + Minimum + "</text>", options, textInfo)!.Value);
    }

    [Fact]
    public void Roots_and_collection_items_preserve_values_beyond_64_bits_and_nullable_nil()
    {
        Assert.Equal("<Int128>" + Minimum + "</Int128>", Serializer.Serialize(Int128.MinValue));
        Assert.Equal(Int128.MaxValue, Serializer.Deserialize<Int128>("<Int128>" + Maximum + "</Int128>"));
        Assert.Equal(UInt128.MaxValue, Serializer.Deserialize("<UInt128>" + UnsignedMaximum + "</UInt128>", typeof(UInt128)));
        Assert.Equal("<UInt128>" + UnsignedMaximum + "</UInt128>", Serializer.Serialize(UInt128.MaxValue, typeof(UInt128)));
        Assert.Equal(new Int128[] { Int128.MinValue, Int128.MaxValue }, Serializer.Deserialize<Int128[]>("<Array><Item>" + Minimum + "</Item><Item>" + Maximum + "</Item></Array>"));
        Assert.Equal(UInt128.MaxValue, Serializer.Deserialize<Dictionary<string, UInt128>>("<Dictionary><Entry key='k'><Value>" + UnsignedMaximum + "</Value></Entry></Dictionary>")!["k"]);
        var values = new List<UInt128?> { UInt128.MaxValue, null };
        Assert.Equal(values, Serializer.Deserialize<List<UInt128?>>(Serializer.Serialize(values)));
        const string nil = " xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'";
        Assert.Null(Serializer.Deserialize<Int128?>("<Int128" + nil + "/>"));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Int128>("<Int128" + nil + "/>"));
    }

    [Theory]
    [InlineData("+00017", "17")]
    [InlineData(" \t\r\n+17 \r\n", "17")]
    [InlineData("-0", "0")]
    public void Integer_lexical_forms_and_output_are_invariant(string text, string canonical)
    {
        var previous = CultureInfo.CurrentCulture;
        var hostile = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        hostile.NumberFormat.NegativeSign = "negative";
        hostile.NumberFormat.PositiveSign = "positive";
        try
        {
            CultureInfo.CurrentCulture = hostile;
            var signed = Serializer.Deserialize<Int128>("<Int128>" + text + "</Int128>");
            var unsigned = Serializer.Deserialize<UInt128>("<UInt128>" + text + "</UInt128>");
            Assert.Equal("<Int128>" + canonical + "</Int128>", Serializer.Serialize(signed));
            Assert.Equal("<UInt128>" + canonical + "</UInt128>", Serializer.Serialize(unsigned));
            Assert.Equal("<Int128>-17</Int128>", Serializer.Serialize((Int128)(-17)));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Theory]
    [InlineData("")] [InlineData(" \t\n")] [InlineData("+")] [InlineData("-")]
    [InlineData("1 2")] [InlineData("1,000")] [InlineData("1.0")] [InlineData("1e2")]
    [InlineData("0x10")] [InlineData("NaN")] [InlineData("١")]
    public void Malformed_integer_lexemes_throw_FormatException(string text)
    {
        Assert.Throws<FormatException>(() => Serializer.Deserialize<Int128>("<Int128>" + text + "</Int128>"));
        Assert.Throws<FormatException>(() => Serializer.Deserialize<UInt128>("<UInt128>" + text + "</UInt128>"));
    }

    [Theory]
    [InlineData("170141183460469231731687303715884105728")]
    [InlineData("-170141183460469231731687303715884105729")]
    public void Signed_out_of_range_integer_lexemes_throw_OverflowException(string text) =>
        Assert.Throws<OverflowException>(() => Serializer.Deserialize<Int128>("<Int128>" + text + "</Int128>"));

    [Theory]
    [InlineData("340282366920938463463374607431768211456")]
    [InlineData("-1")]
    public void Unsigned_out_of_range_integer_lexemes_throw_OverflowException(string text) =>
        Assert.Throws<OverflowException>(() => Serializer.Deserialize<UInt128>("<UInt128>" + text + "</UInt128>"));

    [Fact]
    public void Exact_type_element_converter_still_precedes_scalar_and_nil_bypasses_it()
    {
        var converter = new NullableIntegerConverter();
        var options = new XmlSerializerOptions();
        options.Converters.Add(converter);
        Assert.Equal("<Int128>custom</Int128>", Serializer.Serialize<Int128?>(17, options));
        Assert.Equal((Int128)42, Serializer.Deserialize<Int128?>("<Int128>custom</Int128>", options));
        Assert.Equal("<Int128>17</Int128>", Serializer.Serialize((Int128)17, options));
        Assert.Contains("nil=", Serializer.Serialize<Int128?>(null, options));
        Assert.Null(Serializer.Deserialize<Int128?>("<Int128 xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>", options));
        Assert.Equal(1, converter.Reads);
        Assert.Equal(1, converter.Writes);
        Assert.Equal("<text>17</text>", Serializer.Serialize(new WideIntegerText { Value = 17 }, options));
    }

    private sealed class NullableIntegerConverter : XmlConverter<Int128?>
    {
        internal int Reads, Writes;
        public override Int128? Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options)
        {
            Reads++;
            Assert.Equal("custom", reader.ReadElementContentAsString());
            return 42;
        }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, Int128? value, XmlSerializerOptions options)
        {
            Writes++;
            writer.WriteString("custom");
        }
    }
}

[XmlRoot("wide")]
public sealed class WideIntegerModel
{
    [XmlAttribute("u")] public UInt128 Unsigned { get; set; }
    [XmlElement("value")] public Int128? Signed { get; set; }
}

[XmlRoot("text")]
public sealed class WideIntegerText
{
    [XmlText] public Int128? Value { get; set; }
}

[XmlSerializable(typeof(WideIntegerModel))]
[XmlSerializable(typeof(WideIntegerText))]
public partial class WideIntegerContext : XmlSerializerContext;
