using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml.Serialization;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlByteReaderAttributeHotPathTests
{
    [XmlRoot("item")]
    public sealed class AttrHeavyModel
    {
        [XmlAttribute("keep")]
        public string? Keep { get; set; }

        [XmlAttribute("num")]
        public int Num { get; set; }

        [XmlText]
        public string? Text { get; set; }
    }

    [Fact]
    public void Lazy_attribute_values_materialize_identically_across_all_accessors()
    {
        string xml = "<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>" +
                     "<r xmlns:p=\"urn:p\" empty=\"\" ascii=\"plain\" utf=\"café\" ent=\"a&amp;b&#x0A;c\" ws=\"x\r\n\ty\" p:q=\"nsv\"/>";
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        using var reader = new XmlByteReader(bytes);

        Assert.True(reader.Read());
        Assert.Equal(CoreXmlNodeType.XmlDeclaration, reader.NodeType);
        Assert.Equal("1.0", reader.GetAttribute("version"));
        Assert.Equal("utf-8", reader.GetAttribute("encoding"));
        Assert.Equal("yes", reader.GetAttribute("standalone"));

        Assert.True(reader.Read());
        Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
        Assert.Equal(string.Empty, reader.GetAttribute("empty"));
        Assert.Equal("plain", reader.GetAttribute("ascii"));
        Assert.Equal("café", reader.GetAttribute("utf"));
        Assert.Equal("a&b\nc", reader.GetAttribute("ent"));
        Assert.Equal("x  y", reader.GetAttribute("ws"));
        Assert.Equal("nsv", reader.GetAttribute("q", "urn:p"));
        Assert.Equal("plain", reader.GetAttribute(2));

        Assert.True(reader.MoveToAttribute("ent"));
        Assert.Equal("a&b\nc", reader.Value);
        Assert.True(reader.ReadAttributeValue());
        Assert.Equal("a&b\nc", reader.Value);

        Assert.True(reader.MoveToAttribute("utf"));
        char[] buf = new char[16];
        int read = reader.ReadValueChunk(buf, 0, buf.Length);
        Assert.Equal("café", new string(buf, 0, read));
    }

    [Theory]
    [InlineData("<r unread=\"bad\x01val\"/>")]
    [InlineData("<r unread=\"bad\x0Bval\"/>")]
    [InlineData("<r unread=\"bad\x00val\"/>")]
    [InlineData("<r unread=\"bad\uFFFEval\"/>")]
    [InlineData("<r unread=\"bad\uFFFFval\"/>")]
    public void Invalid_xml_chars_in_unread_attributes_fail_immediately_on_read(string xml)
    {
        using var reader = new XmlByteReader(Encoding.UTF8.GetBytes(xml));
        Assert.Throws<XmlByteReaderFallbackException>(() => reader.Read());
    }

    [Fact]
    public void Namespace_and_xml_scoping_and_space_fallback_work()
    {
        byte[] bytes = "<r xmlns=\"urn:d\" xmlns:p=\"urn:p\" xml:lang=\"en-US\" xml:space=\"default\" p:a=\"1\"/>"u8.ToArray();
        using var reader = new XmlByteReader(bytes);
        Assert.True(reader.Read());
        Assert.Equal("urn:d", reader.NamespaceURI);
        Assert.Equal("en-US", reader.XmlLang);
        Assert.Equal(CoreXmlSpace.Default, reader.XmlSpace);
        Assert.Equal("1", reader.GetAttribute("a", "urn:p"));

        using var preserveReader = new XmlByteReader("<r xml:space=\"preserve\"/>"u8.ToArray());
        Assert.Throws<XmlByteReaderFallbackException>(() => preserveReader.Read());
    }

    [Fact]
    public void Duplicate_lexical_bloom_collisions_overflow_and_expanded_duplicates_throw()
    {
        byte[] dupInline = "<r ax1yb=\"1\" az1wb=\"2\" ax1yb=\"3\"/>"u8.ToArray();
        using (var r = new XmlByteReader(dupInline))
            Assert.Throws<ParserFailure>(() => r.Read());

        var sb = new StringBuilder("<r");
        for (int i = 0; i < 26; i++)
            sb.Append(CultureInfo.InvariantCulture, $" attr_{i:D2}=\"{i}\"");
        sb.Append(" ax1yb=\"1\" az1wb=\"2\"/>");
        using (var ok = new XmlByteReader(Encoding.UTF8.GetBytes(sb.ToString())))
        {
            Assert.True(ok.Read());
            Assert.Equal(28, ok.AttributeCount);
            Assert.Equal("2", ok.GetAttribute("az1wb"));
        }

        using (var dupOv = new XmlByteReader(Encoding.UTF8.GetBytes(sb.ToString().Replace("/>", " ax1yb=\"dup\"/>", StringComparison.Ordinal))))
            Assert.Throws<ParserFailure>(() => dupOv.Read());

        byte[] dupExpanded = "<r xmlns:a=\"urn:x\" xmlns:b=\"urn:x\" a:k=\"1\" b:k=\"2\"/>"u8.ToArray();
        using (var r = new XmlByteReader(dupExpanded))
            Assert.Throws<ParserFailure>(() => r.Read());
    }

    [Theory]
    [InlineData("<r :a=\"1\"/>", "Invalid XML name character.")]
    [InlineData("<r a:=\"1\"/>", "Invalid XML name character.")]
    [InlineData("<r a:b:c=\"1\"/>", "Expected '='.")]
    [InlineData("<r a:1=\"1\"/>", "Invalid XML name character.")]
    [InlineData("<r 1a=\"1\"/>", "Invalid XML name character.")]
    public void Invalid_qnames_preserve_exact_fallback_message(string xml, string expectedMessage)
    {
        using var reader = new XmlByteReader(Encoding.UTF8.GetBytes(xml));
        var ex = Assert.Throws<XmlByteReaderFallbackException>(() => reader.Read());
        Assert.Equal(expectedMessage, ex.Message);
    }

    [Fact]
    public void Non_ascii_and_prefixed_attributes_and_undeclared_prefix_behave_identically()
    {
        byte[] valid = Encoding.UTF8.GetBytes("<r xmlns:p=\"urn:p\" café=\"1\" p:café=\"2\"/>");
        using (var reader = new XmlByteReader(valid))
        {
            Assert.True(reader.Read());
            Assert.Equal("1", reader.GetAttribute("café"));
            Assert.Equal("2", reader.GetAttribute("café", "urn:p"));
        }

        using var undeclared = new XmlByteReader("<r p:a=\"1\"/>"u8.ToArray());
        Assert.Throws<ParserFailure>(() => undeclared.Read());
    }

    [Fact]
    public void Reflection_XmlSerializer_deserializes_attribute_heavy_model_with_ignored_and_bound_attributes()
    {
        byte[] xml = Encoding.UTF8.GetBytes(
            "<item u0=\"zero\" u1=\"one\" u2=\"two\" keep=\"ok\" u3=\"three\" u4=\"café\" num=\"42\" u5=\"a&amp;b\">hello</item>");
        using var ms = new MemoryStream(xml);
        var model = Assert.IsType<AttrHeavyModel>(XmlSerializer.Deserialize<AttrHeavyModel>(ms));
        Assert.Equal("ok", model.Keep);
        Assert.Equal(42, model.Num);
        Assert.Equal("hello", model.Text);
    }
}
