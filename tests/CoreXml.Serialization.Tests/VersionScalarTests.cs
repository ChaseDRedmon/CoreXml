using System.Globalization;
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

public sealed class VersionScalarTests
{
    [TestCase("1.2","1.2")]
    [TestCase("1.2.0","1.2.0")]
    [TestCase("1.2.0.0","1.2.0.0")]
    [TestCase("2147483647.2147483647.2147483647.2147483647","2147483647.2147483647.2147483647.2147483647")]
    [TestCase(" \t+01 . 002 . +03 \r\n","1.2.3")]
    [TestCase("-0.0","0.0")]
    public void Platform_grammar_preserves_component_count_not_lexical_spelling(string input, string output)
    {
        var value = Serializer.Deserialize<Version>("<Version>" + input + "</Version>")!;
        Serializer.Serialize(value).ShouldBe("<Version>" + output + "</Version>");
        value.ToString().Split('.').Length.ShouldBe(output.Split('.').Length);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Reflection_and_generated_members_share_scalar_element_attribute_and_text_contracts(bool generated)
    {
        var context = new VersionModelsContext();
        var options = generated ? context.Options : new XmlSerializerOptions();
        const string xml = "<envelope a=\"1.2\"><e>3.4.5</e></envelope>";
        var value = new VersionEnvelope { Attribute = new(1, 2), Element = new(3, 4, 5) };
        Serializer.Serialize(value, options).ShouldBe(xml);
        var read = Serializer.Deserialize<VersionEnvelope>(xml, options)!;
        read.Attribute.ShouldBe(new Version(1, 2));
        read.Element.ShouldBe(new Version(3, 4, 5));
        Serializer.Serialize(new VersionTextModel { Value = new(1, 2, 0, 0) }, options).ShouldBe("<text>1.2.0.0</text>");
        Serializer.Deserialize<VersionTextModel>("<text>1.2.0.0</text>", options)!.Value.ShouldBe(new Version(1, 2, 0, 0));
        var nulls = XElement.Parse(Serializer.Serialize(new VersionEnvelope(), options));
        nulls.Attribute("a").ShouldBeNull();
        ((string?)nulls.Element("e")!.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance"))).ShouldBe("true");
        var absent = Serializer.Deserialize<VersionEnvelope>("<envelope/>", options)!;
        absent.Attribute.ShouldBeNull();
        absent.Element.ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(new VersionTextModel(), options));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Serializer.Deserialize<VersionTextModel>("<text/>", options));
        // Scalar members no longer cause nested ordinary-object metadata registration.
        context.GetTypeInfo(typeof(Version)).ShouldBeNull();
    }

    [Test]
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
        Serializer.Serialize(new VersionEnvelope { Attribute = new(1, 2), Element = new(3, 4, 5) }, options, info).ShouldBe(wire);
        Serializer.Deserialize<VersionEnvelope>(wire, options, info)!.Element.ShouldBe(new Version(3, 4, 5));
        var text = new XmlTypeInfo<VersionTextModel>("text", () => new(), [
            new XmlPropertyInfo("Value", typeof(Version), o => ((VersionTextModel)o).Value,
                (o,v) => ((VersionTextModel)o).Value = (Version?)v, XmlMemberKind.Text)
        ]);
        Serializer.Deserialize<VersionTextModel>("<text>1.2</text>", options, text)!.Value.ShouldBe(new Version(1, 2));
        var root = new XmlTypeInfo<Version>("v", () => throw new Exception("Scalar factory must not run."), [], "urn:v");
        Serializer.Serialize(new Version(1, 2), options, root).ShouldBe("<v xmlns=\"urn:v\">1.2</v>");
        Serializer.Deserialize<Version>("<v xmlns='urn:v'>1.2</v>", options, root).ShouldBe(new Version(1, 2));
        Serializer.Deserialize("<v xmlns='urn:v'>1.2</v>", options, (XmlTypeInfo)root).ShouldBe(new Version(1, 2));
    }

    [Test]
    public void Explicit_generated_Version_root_metadata_uses_the_scalar_engine()
    {
        var context = new ExplicitVersionContext();
        context.GetTypeInfo(typeof(Version)).ShouldNotBeNull();
        Serializer.Serialize(new Version(1, 2), context.Options, context.Version).ShouldBe("<Version>1.2</Version>");
        Serializer.Deserialize<Version>("<Version>1.2</Version>", context.Options, context.Version).ShouldBe(new Version(1, 2));
    }

    [Test]
    public void Runtime_roots_collections_and_nil_use_the_shared_scalar_contract()
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine() };
        Serializer.Serialize(new Version(1, 2, 3), typeof(Version), options).ShouldBe("<Version>1.2.3</Version>");
        Serializer.Deserialize("<Version>1.2.3</Version>", typeof(Version), options).ShouldBe(new Version(1, 2, 3));
        const string nil = " xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'";
        Serializer.Deserialize<Version>("<Version" + nil + "/>", options).ShouldBeNull();
        Serializer.Serialize<Version?>(null, options).ShouldContain("nil=",Shouldly.Case.Sensitive);
        Serializer.Deserialize<Version?[]>("<Array><Item>1.2</Item><Item" + nil + "/></Array>", options).ShouldBe(new Version?[] { new(1, 2), null });
        Serializer.Deserialize<Dictionary<string, Version>>("<Dictionary><Entry key='k'><Value>1.2</Value></Entry></Dictionary>", options)!["k"].ShouldBe(new Version(1, 2));
        var values = new List<Version?> { new(1, 2, 0), null };
        var list = XElement.Parse(Serializer.Serialize(values, options));
        list.Elements("Item").First().Value.ShouldBe("1.2.0");
        Serializer.Deserialize<List<Version?>>(list.ToString(), options).ShouldBe(values);
    }
    [TestCase("","ArgumentException")]
    [TestCase("1","ArgumentException")]
    [TestCase("1.2.3.4.5","ArgumentException")]
    [TestCase("1..2","FormatException")]
    [TestCase("1.2beta","FormatException")]
    [TestCase("1 2.3","FormatException")]
    [TestCase("١.2","FormatException")]
    [TestCase("-1.2","ArgumentOutOfRangeException")]
    [TestCase("1.2.-1","ArgumentOutOfRangeException")]
    [TestCase("2147483648.0","OverflowException")]
    public void Invalid_versions_retain_platform_exception_categories(string input, string exception)
    {
        var error = TestRecord.Exception(() => Serializer.Deserialize<Version>("<Version>" + input + "</Version>"));
        error.ShouldNotBeNull();
        error.GetType().Name.ShouldBe(exception);
    }

    [Test]
    public void Parsing_and_output_ignore_current_culture()
    {
        var previous = CultureInfo.CurrentCulture;
        var hostile = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        hostile.NumberFormat.PositiveSign = "positive";
        try
        {
            CultureInfo.CurrentCulture = hostile;
            Serializer.Deserialize<Version>("<Version>+01.+02</Version>").ShouldBe(new Version(1, 2));
            Serializer.Serialize(new Version(1, 2)).ShouldBe("<Version>1.2</Version>");
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Test]
    public void Element_converter_precedence_and_builtin_attribute_text_routes_remain_distinct()
    {
        var converter = new VersionConverter();
        var options = new XmlSerializerOptions();
        options.Converters.Add(converter);
        Serializer.Serialize(new Version(1, 2), options).ShouldBe("<Version>custom</Version>");
        Serializer.Deserialize<Version>("<Version>custom</Version>", options).ShouldBe(new Version(9, 8));
        Serializer.Serialize(new VersionEnvelope { Attribute = new(1, 2), Element = new(3, 4) }, options).ShouldBe("<envelope a=\"1.2\"><e>custom</e></envelope>");
        Serializer.Deserialize<VersionEnvelope>("<envelope a='1.2'><e>custom</e></envelope>", options)!.Attribute.ShouldBe(new Version(1, 2));
        Serializer.Serialize(new VersionTextModel { Value = new(1, 2) }, options).ShouldBe("<text>1.2</text>");
        Serializer.Deserialize<VersionTextModel>("<text>1.2</text>", options)!.Value.ShouldBe(new Version(1, 2));
        Serializer.Serialize<Version?>(null, options).ShouldContain("nil=",Shouldly.Case.Sensitive);
        Serializer.Deserialize<Version>("<Version xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>", options).ShouldBeNull();
        converter.Reads.ShouldBe(2);
        converter.Writes.ShouldBe(2);
    }

    [Test]
    public void Legacy_object_wire_and_object_only_policies_are_not_silently_reinterpreted()
    {
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Version>("<Version><Major>1</Major><Minor>2</Minor></Version>"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Version>("<Version q='x'>1.2</Version>",
            new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => new XmlTypeInfo<Version>("v", null, [], "", _ => { }, null, null, null));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => new XmlTypeInfo<Version>("v", null, [], "", null, null, null, null, XmlUnmappedMemberHandling.Disallow));
    }

    private sealed class VersionConverter : XmlConverter<Version>
    {
        internal int Reads, Writes;
        public override Version Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options)
        {
            Reads++;
            reader.ReadElementContentAsString().ShouldBe("custom");
            return new(9, 8);
        }
        public override void Write(global::CoreXml.CoreXmlWriter writer, Version value, XmlSerializerOptions options)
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
