using System.Globalization;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class VersionScalarTests
{
    [Theory]
    [InlineData("1.2", "1.2")]
    [InlineData("1.2.0", "1.2.0")]
    [InlineData("1.2.0.0", "1.2.0.0")]
    [InlineData("2147483647.2147483647.2147483647.2147483647", "2147483647.2147483647.2147483647.2147483647")]
    [InlineData(" \t+01 . 002 . +03 \r\n", "1.2.3")]
    [InlineData("-0.0", "0.0")]
    public void Platform_grammar_preserves_component_count_not_lexical_spelling(string input, string output)
    {
        var value = Serializer.Deserialize<Version>("<Version>" + input + "</Version>")!;
        Assert.Equal("<Version>" + output + "</Version>", Serializer.Serialize(value));
        Assert.Equal(output.Split('.').Length, value.ToString().Split('.').Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reflection_and_generated_members_share_scalar_element_attribute_and_text_contracts(bool generated)
    {
        var context = new VersionModelsContext();
        var options = generated ? context.Options : new XmlSerializerOptions();
        const string xml = "<envelope a=\"1.2\"><e>3.4.5</e></envelope>";
        var value = new VersionEnvelope { Attribute = new(1, 2), Element = new(3, 4, 5) };
        Assert.Equal(xml, Serializer.Serialize(value, options));
        var read = Serializer.Deserialize<VersionEnvelope>(xml, options)!;
        Assert.Equal(new Version(1, 2), read.Attribute);
        Assert.Equal(new Version(3, 4, 5), read.Element);
        Assert.Equal("<text>1.2.0.0</text>", Serializer.Serialize(new VersionTextModel { Value = new(1, 2, 0, 0) }, options));
        Assert.Equal(new Version(1, 2, 0, 0), Serializer.Deserialize<VersionTextModel>("<text>1.2.0.0</text>", options)!.Value);
        var nulls = XElement.Parse(Serializer.Serialize(new VersionEnvelope(), options));
        Assert.Null(nulls.Attribute("a"));
        Assert.Equal("true", (string?)nulls.Element("e")!.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance")));
        var absent = Serializer.Deserialize<VersionEnvelope>("<envelope/>", options)!;
        Assert.Null(absent.Attribute);
        Assert.Null(absent.Element);
        Assert.Throws<XmlProcessingException>(() => Serializer.Serialize(new VersionTextModel(), options));
        Assert.Throws<ArgumentException>(() => Serializer.Deserialize<VersionTextModel>("<text/>", options));
        // Scalar members no longer cause nested ordinary-object metadata registration.
        Assert.Null(context.GetTypeInfo(typeof(Version)));
    }

    [Fact]
    public void Manual_member_metadata_and_custom_scalar_root_names_do_not_require_reflection()
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine() };
        var info = new XmlTypeInfo<VersionEnvelope>("envelope", () => new(), [
            new XmlPropertyInfo("a", typeof(Version), o => ((VersionEnvelope)o).Attribute,
                (o,v) => ((VersionEnvelope)o).Attribute = (Version?)v, XmlMemberKind.Attribute),
            new XmlPropertyInfo("e", typeof(Version), o => ((VersionEnvelope)o).Element,
                (o,v) => ((VersionEnvelope)o).Element = (Version?)v)
        ]);
        const string wire = "<envelope a=\"1.2\"><e>3.4.5</e></envelope>";
        Assert.Equal(wire, Serializer.Serialize(new VersionEnvelope { Attribute = new(1, 2), Element = new(3, 4, 5) }, options, info));
        Assert.Equal(new Version(3, 4, 5), Serializer.Deserialize<VersionEnvelope>(wire, options, info)!.Element);
        var text = new XmlTypeInfo<VersionTextModel>("text", () => new(), [
            new XmlPropertyInfo("Value", typeof(Version), o => ((VersionTextModel)o).Value,
                (o,v) => ((VersionTextModel)o).Value = (Version?)v, XmlMemberKind.Text)
        ]);
        Assert.Equal(new Version(1, 2), Serializer.Deserialize<VersionTextModel>("<text>1.2</text>", options, text)!.Value);
        var root = new XmlTypeInfo<Version>("v", () => throw new Exception("Scalar factory must not run."), [], "urn:v");
        Assert.Equal("<v xmlns=\"urn:v\">1.2</v>", Serializer.Serialize(new Version(1, 2), options, root));
        Assert.Equal(new Version(1, 2), Serializer.Deserialize<Version>("<v xmlns='urn:v'>1.2</v>", options, root));
        Assert.Equal(new Version(1, 2), Serializer.Deserialize("<v xmlns='urn:v'>1.2</v>", options, (XmlTypeInfo)root));
    }

    [Fact]
    public void Explicit_generated_Version_root_metadata_uses_the_scalar_engine()
    {
        var context = new ExplicitVersionContext();
        Assert.NotNull(context.GetTypeInfo(typeof(Version)));
        Assert.Equal("<Version>1.2</Version>", Serializer.Serialize(new Version(1, 2), context.Options, context.Version));
        Assert.Equal(new Version(1, 2), Serializer.Deserialize<Version>("<Version>1.2</Version>", context.Options, context.Version));
    }

    [Fact]
    public void Runtime_roots_collections_and_nil_use_the_shared_scalar_contract()
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine() };
        Assert.Equal("<Version>1.2.3</Version>", Serializer.Serialize(new Version(1, 2, 3), typeof(Version), options));
        Assert.Equal(new Version(1, 2, 3), Serializer.Deserialize("<Version>1.2.3</Version>", typeof(Version), options));
        const string nil = " xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'";
        Assert.Null(Serializer.Deserialize<Version>("<Version" + nil + "/>", options));
        Assert.Contains("nil=", Serializer.Serialize<Version?>(null, options));
        Assert.Equal(new Version?[] { new(1, 2), null }, Serializer.Deserialize<Version?[]>("<Array><Item>1.2</Item><Item" + nil + "/></Array>", options));
        Assert.Equal(new Version(1, 2), Serializer.Deserialize<Dictionary<string, Version>>("<Dictionary><Entry key='k'><Value>1.2</Value></Entry></Dictionary>", options)!["k"]);
        var values = new List<Version?> { new(1, 2, 0), null };
        var list = XElement.Parse(Serializer.Serialize(values, options));
        Assert.Equal("1.2.0", list.Elements("Item").First().Value);
        Assert.Equal(values, Serializer.Deserialize<List<Version?>>(list.ToString(), options));
    }

    [Theory]
    [InlineData("", "ArgumentException")]
    [InlineData("1", "ArgumentException")]
    [InlineData("1.2.3.4.5", "ArgumentException")]
    [InlineData("1..2", "FormatException")]
    [InlineData("1.2beta", "FormatException")]
    [InlineData("1 2.3", "FormatException")]
    [InlineData("١.2", "FormatException")]
    [InlineData("-1.2", "ArgumentOutOfRangeException")]
    [InlineData("1.2.-1", "ArgumentOutOfRangeException")]
    [InlineData("2147483648.0", "OverflowException")]
    public void Invalid_versions_retain_platform_exception_categories(string input, string exception)
    {
        var error = Xunit.Record.Exception(() => Serializer.Deserialize<Version>("<Version>" + input + "</Version>"));
        Assert.NotNull(error);
        Assert.Equal(exception, error.GetType().Name);
    }

    [Fact]
    public void Parsing_and_output_ignore_current_culture()
    {
        var previous = CultureInfo.CurrentCulture;
        var hostile = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        hostile.NumberFormat.PositiveSign = "positive";
        try
        {
            CultureInfo.CurrentCulture = hostile;
            Assert.Equal(new Version(1, 2), Serializer.Deserialize<Version>("<Version>+01.+02</Version>"));
            Assert.Equal("<Version>1.2</Version>", Serializer.Serialize(new Version(1, 2)));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void Element_converter_precedence_and_builtin_attribute_text_routes_remain_distinct()
    {
        var converter = new VersionConverter();
        var options = new XmlSerializerOptions();
        options.Converters.Add(converter);
        Assert.Equal("<Version>custom</Version>", Serializer.Serialize(new Version(1, 2), options));
        Assert.Equal(new Version(9, 8), Serializer.Deserialize<Version>("<Version>custom</Version>", options));
        Assert.Equal("<envelope a=\"1.2\"><e>custom</e></envelope>", Serializer.Serialize(new VersionEnvelope { Attribute = new(1, 2), Element = new(3, 4) }, options));
        Assert.Equal(new Version(1, 2), Serializer.Deserialize<VersionEnvelope>("<envelope a='1.2'><e>custom</e></envelope>", options)!.Attribute);
        Assert.Equal("<text>1.2</text>", Serializer.Serialize(new VersionTextModel { Value = new(1, 2) }, options));
        Assert.Equal(new Version(1, 2), Serializer.Deserialize<VersionTextModel>("<text>1.2</text>", options)!.Value);
        Assert.Contains("nil=", Serializer.Serialize<Version?>(null, options));
        Assert.Null(Serializer.Deserialize<Version>("<Version xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>", options));
        Assert.Equal(2, converter.Reads);
        Assert.Equal(2, converter.Writes);
    }

    [Fact]
    public void Legacy_object_wire_and_object_only_policies_are_not_silently_reinterpreted()
    {
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Version>("<Version><Major>1</Major><Minor>2</Minor></Version>"));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Version>("<Version q='x'>1.2</Version>",
            new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        Assert.Throws<NotSupportedException>(() => new XmlTypeInfo<Version>("v", null, [], "", _ => { }, null, null, null));
        Assert.Throws<NotSupportedException>(() => new XmlTypeInfo<Version>("v", null, [], "", null, null, null, null, XmlUnmappedMemberHandling.Disallow));
    }

    private sealed class VersionConverter : XmlConverter<Version>
    {
        internal int Reads, Writes;
        public override Version Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options)
        {
            Reads++;
            Assert.Equal("custom", reader.ReadElementContentAsString());
            return new(9, 8);
        }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, Version value, XmlSerializerOptions options)
        {
            Writes++;
            writer.WriteString("custom");
        }
    }
}

[XmlRoot("envelope")]
public sealed class VersionEnvelope
{
    [XmlAttribute("a")] public Version? Attribute { get; set; }
    [XmlElement("e")] public Version? Element { get; set; }
}

[XmlRoot("text")]
public sealed class VersionTextModel
{
    [XmlText] public Version? Value { get; set; }
}

[XmlSerializable(typeof(VersionEnvelope))]
[XmlSerializable(typeof(VersionTextModel))]
public partial class VersionModelsContext : XmlSerializerContext;

[XmlSerializable(typeof(Version))]
public partial class ExplicitVersionContext : XmlSerializerContext;
