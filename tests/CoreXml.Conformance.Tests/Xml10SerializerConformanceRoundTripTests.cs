using CoreXml;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;
using static CoreXml.TestSupport.ShouldlyTestExtensions;
using Serializer = CoreXml.XmlSerializer;

namespace CoreXml.Conformance.Tests;

/// <summary>
/// Serializer-level XML 1.0 Fourth Edition and Fifth Edition conformance tests across
/// reflection and source-generated contexts: forbidden control character rejection,
/// special sequence escaping (']]>', '&', '<', '>', quotes), and astral Unicode round-trip.
/// </summary>
public sealed class Xml10SerializerConformanceRoundTripTests
{
    private static readonly Xml10Edition[] BothEditions = [Xml10Edition.Fourth, Xml10Edition.Fifth];

    [TestCase(0x0000)] // NUL
    [TestCase(0x0001)] // SOH
    [TestCase(0x0008)] // BS
    [TestCase(0x000B)] // VT
    [TestCase(0x000C)] // FF
    [TestCase(0x001F)] // US
    [TestCase(0xD800)] // Unpaired high surrogate
    [TestCase(0xDC00)] // Unpaired low surrogate
    [TestCase(0xDFFF)] // Unpaired low surrogate
    [TestCase(0xFFFE)] // Non-character
    [TestCase(0xFFFF)] // Non-character
    public void Serializer_rejects_illegal_xml_10_characters_on_reflection_and_sourcegen(int illegalCodeUnit)
    {
        string badValue = string.Concat("a", ((char)illegalCodeUnit).ToString(), "b");
        var dto = new ConformanceRecord { Code = "ok", Text = badValue };

        foreach (Xml10Edition edition in BothEditions)
        {
            var reflOptions = new XmlSerializerOptions { XmlEdition = edition };
            ShouldThrowExact<ArgumentException>(() => Serializer.Serialize(dto, reflOptions));
            ShouldThrowExact<ArgumentException>(() => Serializer.SerializeToUtf8Bytes(dto, reflOptions));

            var genOptions = new XmlSerializerOptions
            {
                XmlEdition = edition,
                TypeInfoResolver = ConformanceXmlContext.Default,
            };
            ShouldThrowExact<ArgumentException>(() => Serializer.Serialize(dto, genOptions));
            ShouldThrowExact<ArgumentException>(() => Serializer.SerializeToUtf8Bytes(dto, genOptions));
        }
    }

    [Test]
    public void Serializer_escapes_cdata_terminator_entities_and_unicode_conformantly_in_both_editions()
    {
        var dto = new ConformanceRecord
        {
            Code = "A&B<C>\"'D",
            Text = "Escapes: <tag> & ]]> \"quotes\" 'apos' \t\n Café 日本語 🚀",
        };

        foreach (Xml10Edition edition in BothEditions)
        {
            var reflOptions = new XmlSerializerOptions { XmlEdition = edition };
            var genOptions = new XmlSerializerOptions
            {
                XmlEdition = edition,
                TypeInfoResolver = ConformanceXmlContext.Default,
            };

            string reflXml = Serializer.Serialize(dto, reflOptions);
            string genXml = Serializer.Serialize(dto, genOptions);

            // Must NOT emit literal ']]>' in element text content (XML 1.0 §2.4)
            reflXml.ShouldNotContain("]]>", Case.Sensitive);
            genXml.ShouldNotContain("]]>", Case.Sensitive);
            genXml.ShouldBe(reflXml);

            // Both editions & both modes must deserialize back identically
            var fromRefl = Serializer.Deserialize<ConformanceRecord>(reflXml, reflOptions);
            var fromGen = Serializer.Deserialize<ConformanceRecord>(genXml, genOptions);
            fromRefl.ShouldNotBeNull();
            fromGen.ShouldNotBeNull();
            fromRefl.Code.ShouldBe(dto.Code);
            fromRefl.Text.ShouldBe(dto.Text);
            fromGen.Code.ShouldBe(dto.Code);
            fromGen.Text.ShouldBe(dto.Text);
        }
    }
}

[XmlRoot("ConformanceRecord", Namespace = "urn:stx:conformance")]
public sealed class ConformanceRecord
{
    [XmlAttribute("code")]
    public string Code { get; set; } = string.Empty;

    [XmlElement("Text", Namespace = "urn:stx:conformance")]
    public string Text { get; set; } = string.Empty;
}

[XmlSerializable(typeof(ConformanceRecord))]
public sealed partial class ConformanceXmlContext : XmlSerializerContext;
