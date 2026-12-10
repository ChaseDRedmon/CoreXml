using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Conformance.Tests;

/// <summary>
/// Serializer-level XML 1.0 Fourth Edition and Fifth Edition conformance tests across
/// reflection and source-generated contexts: forbidden control character rejection,
/// special sequence escaping (']]>', '&', '<', '>', quotes), and astral Unicode round-trip.
/// </summary>
public sealed class Xml10SerializerConformanceRoundTripTests
{
    private static readonly Xml10Edition[] BothEditions = [Xml10Edition.Fourth, Xml10Edition.Fifth];

    [Theory]
    [InlineData(0x0000)] // NUL
    [InlineData(0x0001)] // SOH
    [InlineData(0x0008)] // BS
    [InlineData(0x000B)] // VT
    [InlineData(0x000C)] // FF
    [InlineData(0x001F)] // US
    [InlineData(0xD800)] // Unpaired high surrogate
    [InlineData(0xDC00)] // Unpaired low surrogate
    [InlineData(0xDFFF)] // Unpaired low surrogate
    [InlineData(0xFFFE)] // Non-character
    [InlineData(0xFFFF)] // Non-character
    public void Serializer_rejects_illegal_xml_10_characters_on_reflection_and_sourcegen(int illegalCodeUnit)
    {
        string badValue = string.Concat("a", ((char)illegalCodeUnit).ToString(), "b");
        var dto = new ConformanceRecord { Code = "ok", Text = badValue };

        foreach (Xml10Edition edition in BothEditions)
        {
            var reflOptions = new XmlSerializerOptions { XmlEdition = edition };
            Assert.Throws<ArgumentException>(() => Serializer.Serialize(dto, reflOptions));
            Assert.Throws<ArgumentException>(() => Serializer.SerializeToUtf8Bytes(dto, reflOptions));

            var genOptions = new XmlSerializerOptions
            {
                XmlEdition = edition,
                TypeInfoResolver = ConformanceXmlContext.Default,
            };
            Assert.Throws<ArgumentException>(() => Serializer.Serialize(dto, genOptions));
            Assert.Throws<ArgumentException>(() => Serializer.SerializeToUtf8Bytes(dto, genOptions));
        }
    }

    [Fact]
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
            Assert.DoesNotContain("]]>", reflXml, StringComparison.Ordinal);
            Assert.DoesNotContain("]]>", genXml, StringComparison.Ordinal);
            Assert.Equal(reflXml, genXml);

            // Both editions & both modes must deserialize back identically
            var fromRefl = Serializer.Deserialize<ConformanceRecord>(reflXml, reflOptions);
            var fromGen = Serializer.Deserialize<ConformanceRecord>(genXml, genOptions);
            Assert.NotNull(fromRefl);
            Assert.NotNull(fromGen);
            Assert.Equal(dto.Code, fromRefl.Code);
            Assert.Equal(dto.Text, fromRefl.Text);
            Assert.Equal(dto.Code, fromGen.Code);
            Assert.Equal(dto.Text, fromGen.Text);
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
